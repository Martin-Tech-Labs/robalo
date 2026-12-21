using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class ThreadList(ControllerClient controller, IJSRuntime jsRuntime, ILogger<ThreadList> logger) : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, DateTimeOffset> pendingThreads = new();
    private readonly HashSet<string> liveThreadIds = new();
    private ThreadListItem[]? threads;
    private Uri? createThreadHref;
    private string? expandedThreadId;
    private string? actionsThreadId;
    private TouchPoint? swipeStart;
    private string? loadError;
    private bool initialLoadCompleted;
    private bool startupSplashHidden;

    [Parameter, EditorRequired]
    public EventCallback<ThreadListItem> DeleteRequested { get; set; }

    [Parameter]
    public EventCallback<ThreadListItem> ThreadSelected { get; set; }

    [Parameter]
    public string? SelectedThreadId { get; set; }

    [Parameter]
    public EventCallback<ThreadListItem> SelectedThreadUpdated { get; set; }

    [Parameter]
    public EventCallback<Uri> NewThreadRequested { get; set; }

    [Parameter]
    public string? PendingThreadId { get; set; }

    [Parameter]
    public EventCallback<bool> HasThreadsChanged { get; set; }

    [Parameter, EditorRequired]
    public required IReadOnlySet<string> UnreadThreadIds { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<string> ThreadUnread { get; set; }

    internal Task SelectPreviousOrLatestAsync(string? previousThreadId)
    {
        var next = threads?.FirstOrDefault(thread => thread.Id == previousThreadId)
            ?? threads?.MaxBy(thread => thread.ModifiedOn);
        return next is not null ? ThreadSelected.InvokeAsync(next) : Task.CompletedTask;
    }

    internal async Task RemoveThreadAsync(string id, string? previousThreadId)
    {
        if (threads is null || createThreadHref is null)
        {
            return;
        }

        if (!threads.Any(thread => thread.Id == id))
        {
            return;
        }

        threads = [.. threads.Where(thread => thread.Id != id)];
        liveThreadIds.Remove(id);
        if (expandedThreadId == id)
        {
            expandedThreadId = null;
        }

        if (threads.Length == 0)
        {
            await HasThreadsChanged.InvokeAsync(false);
        }

        if (SelectedThreadId == id)
        {
            if (threads.Length == 0)
            {
                await NewThreadRequested.InvokeAsync(createThreadHref);
            }
            else
            {
                await SelectPreviousOrLatestAsync(previousThreadId);
            }
        }

        StateHasChanged();
    }

    private void BeginSwipe(TouchEventArgs args) =>
        swipeStart = args.Touches is [var touch] ? touch : null;

    private async Task EndSwipeAsync(TouchEventArgs args, ThreadListItem thread)
    {
        var start = swipeStart;
        swipeStart = null;
        if (start is null || args.ChangedTouches is not [var end] || start.Identifier != end.Identifier)
        {
            return;
        }

        var distance = start.ClientX - end.ClientX;
        if (Math.Abs(distance) < 48 || Math.Abs(distance) <= 2 * Math.Abs(start.ClientY - end.ClientY))
        {
            return;
        }

        if (distance >= 160 && controller.IsOnline)
        {
            await RequestDeletionAsync(thread);
            return;
        }

        actionsThreadId = distance > 0 ? thread.Id : null;
    }

    private Task RequestDeletionAsync(ThreadListItem thread)
    {
        actionsThreadId = null;
        return DeleteRequested.InvokeAsync(thread);
    }

    protected override Task OnParametersSetAsync()
    {
        if (PendingThreadId is not null && threads?.FirstOrDefault(thread => thread.Id == PendingThreadId) is { } created)
        {
            return ThreadSelected.InvokeAsync(created);
        }

        return Task.CompletedTask;
    }

    protected override Task OnInitializedAsync()
    {
        controller.MessageReceived += OnMessageReceived;
        controller.ConnectionChanged += OnConnectionChanged;
        return LoadThreadsAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (initialLoadCompleted && !startupSplashHidden)
        {
            startupSplashHidden = true;

            try
            {
                await jsRuntime.InvokeVoidAsync("robaloStartup.hide");
            }
            catch (JSException)
            {
                // The splash screen is non-critical; keep the app usable if it cannot be hidden.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        controller.MessageReceived -= OnMessageReceived;
        controller.ConnectionChanged -= OnConnectionChanged;
        await lifetime.CancelAsync();

        lifetime.Dispose();
    }

    private void OnConnectionChanged() => _ = InvokeAsync(async () =>
    {
        if (controller.IsOnline && loadError is not null)
        {
            await LoadThreadsAsync();
        }

        StateHasChanged();
    });

    private async Task LoadThreadsAsync()
    {
        loadError = null;
        var cancellationToken = lifetime.Token;

        try
        {
            var result = await controller.ListThreads(cancellationToken);
            createThreadHref = result.SelfHref;
            threads = (threads ?? [])
                .Concat(result.Threads)
                .OrderByDescending(thread => thread.ModifiedOn)
                .DistinctBy(thread => thread.Id)
                .ToArray();

            await HasThreadsChanged.InvokeAsync(threads.Length > 0);
            if (threads.Length == 0)
            {
                await NewThreadRequested.InvokeAsync(result.SelfHref);
            }
            else if (SelectedThreadId is null)
            {
                await ThreadSelected.InvokeAsync(threads[0]);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not load chats.");
            loadError = "Please try again in a moment.";
        }
        finally
        {
            initialLoadCompleted = true;
        }
    }

    private void OnMessageReceived(StreamMessage message) => _ = InvokeAsync(() => UpdateThreadFromMessageAsync(message));

    private async Task MarkUnreadAsync(StreamMessage message)
    {
        if (await controller.IsIncomingAsync(message.MessageId) && !lifetime.IsCancellationRequested &&
            message.ThreadId != SelectedThreadId && !UnreadThreadIds.Contains(message.ThreadId))
        {
            await ThreadUnread.InvokeAsync(message.ThreadId);
        }
    }

    private async Task UpdateThreadFromMessageAsync(StreamMessage message)
    {
        if (lifetime.IsCancellationRequested)
        {
            return;
        }

        if (message.ThreadId != SelectedThreadId && !UnreadThreadIds.Contains(message.ThreadId))
        {
            _ = MarkUnreadAsync(message);
        }

        if (await UpdateThreadActivityIfListedAsync(message.ThreadId, message.CreatedOn))
        {
            return;
        }

        if (!pendingThreads.TryAdd(message.ThreadId, message.CreatedOn))
        {
            if (message.CreatedOn > pendingThreads[message.ThreadId])
            {
                pendingThreads[message.ThreadId] = message.CreatedOn;
            }

            return;
        }

        var cancellationToken = lifetime.Token;
        try
        {
            var thread = await controller.GetThreadAsync(message.Links.Thread.Href, cancellationToken);
            if (thread is null || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var lastActivity = pendingThreads[message.ThreadId];
            if (lastActivity > thread.ModifiedOn)
            {
                thread = thread with { ModifiedOn = lastActivity };
            }

            if (!await UpdateThreadActivityIfListedAsync(thread.Id, thread.ModifiedOn))
            {
                if (initialLoadCompleted)
                {
                    liveThreadIds.Add(thread.Id);
                }

                threads = (threads ?? []).Prepend(thread).OrderByDescending(item => item.ModifiedOn).ToArray();
                StateHasChanged();

                if (threads.Length == 1)
                {
                    await HasThreadsChanged.InvokeAsync(true);
                }

                if (thread.Id == PendingThreadId)
                {
                    await ThreadSelected.InvokeAsync(thread);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not add thread {ThreadId} from the Controller message stream.", message.ThreadId);
        }
        finally
        {
            pendingThreads.Remove(message.ThreadId);
        }
    }

    private async Task<bool> UpdateThreadActivityIfListedAsync(string threadId, DateTimeOffset lastActivity)
    {
        if (threads is not { } currentThreads)
        {
            return false;
        }

        var index = Array.FindIndex(currentThreads, thread => thread.Id == threadId);
        if (index < 0)
        {
            return false;
        }

        var thread = currentThreads[index];
        if (lastActivity > thread.ModifiedOn)
        {
            var updated = thread with { ModifiedOn = lastActivity };
            currentThreads[index] = updated;
            if (index > 0 && lastActivity > currentThreads[index - 1].ModifiedOn)
            {
                threads = currentThreads.OrderByDescending(item => item.ModifiedOn).ToArray();
            }

            StateHasChanged();
            if (threadId == SelectedThreadId)
            {
                await SelectedThreadUpdated.InvokeAsync(updated);
            }
        }

        return true;
    }
}
