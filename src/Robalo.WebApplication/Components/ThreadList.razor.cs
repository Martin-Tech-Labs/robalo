using Microsoft.AspNetCore.Components;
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
    private string? loadError;
    private bool initialLoadCompleted;
    private bool startupSplashHidden;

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
        await lifetime.CancelAsync();

        lifetime.Dispose();
    }

    private async Task LoadThreadsAsync()
    {
        loadError = null;
        var cancellationToken = lifetime.Token;

        try
        {
            var result = await controller.ListThreads(cancellationToken);
            createThreadHref = result.SelfHref;
            threads = (threads ?? [])
                .Concat(result.Threads.OrderByDescending(thread => thread.ModifiedOn))
                .DistinctBy(thread => thread.Id)
                .ToArray();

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
            loadError = ControllerClient.FormatError(exception);
        }
        finally
        {
            initialLoadCompleted = true;
        }
    }

    private void OnMessageReceived(StreamMessage message) => _ = InvokeAsync(() => UpdateThreadFromMessageAsync(message));

    private async Task UpdateThreadFromMessageAsync(StreamMessage message)
    {
        if (lifetime.IsCancellationRequested || await UpdateThreadActivityIfListedAsync(message.ThreadId, message.CreatedOn))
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

                threads = [thread, .. threads ?? []];
                StateHasChanged();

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
            currentThreads[index] = thread with { ModifiedOn = lastActivity };
            StateHasChanged();
            if (threadId == SelectedThreadId)
            {
                await SelectedThreadUpdated.InvokeAsync(currentThreads[index]);
            }
        }

        return true;
    }
}
