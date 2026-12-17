using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class ThreadList(ControllerClient controller, IJSRuntime jsRuntime, ILogger<ThreadList> logger) : IAsyncDisposable
{
    private const uint ThreadColorCount = 8;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, DateTimeOffset> pendingThreads = new();
    private readonly HashSet<string> liveThreadIds = new();
    private ThreadListItem[]? threads;
    private Uri? createThreadHref;
    private string? expandedThreadId;
    private string? dismissedThreadId;
    private string? loadError;
    private bool initialLoadCompleted;
    private bool startupSplashHidden;
    private ElementReference scrollContainer;
    private DotNetObjectReference<ThreadList>? scrollWatcher;
    private bool scrollWatcherAttached;
    private bool canScrollUp;
    private bool canScrollDown;

    [Parameter]
    public EventCallback<ThreadListItem> ThreadSelected { get; set; }

    [Parameter]
    public string? SelectedThreadId { get; set; }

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

        if (!scrollWatcherAttached)
        {
            scrollWatcherAttached = true;
            scrollWatcher = DotNetObjectReference.Create(this);

            try
            {
                await jsRuntime.InvokeVoidAsync("robaloUi.observeScroll", scrollContainer, scrollWatcher);
            }
            catch (JSException)
            {
                // Scroll hints are non-critical; leave them hidden if observation fails.
            }
        }

        if (await UpdateScrollStateAsync())
        {
            StateHasChanged();
        }
    }

    [JSInvokable]
    public async Task RefreshScrollStateAsync()
    {
        if (await UpdateScrollStateAsync())
        {
            StateHasChanged();
        }
    }

    private Task HandleScrollAsync() => UpdateScrollStateAsync();

    private async Task<bool> UpdateScrollStateAsync()
    {
        ScrollState state;
        try
        {
            state = await jsRuntime.InvokeAsync<ScrollState>("robaloUi.getScrollState", scrollContainer);
        }
        catch (JSException)
        {
            return false;
        }

        if (state.CanScrollUp == canScrollUp && state.CanScrollDown == canScrollDown)
        {
            return false;
        }

        canScrollUp = state.CanScrollUp;
        canScrollDown = state.CanScrollDown;
        return true;
    }

    private async Task ScrollThreadsAsync(int direction)
    {
        try
        {
            await jsRuntime.InvokeVoidAsync("robaloUi.scrollByViewport", scrollContainer, direction);
        }
        catch (JSException)
        {
            // Ignore failed scroll requests.
        }
    }

    public async ValueTask DisposeAsync()
    {
        controller.MessageReceived -= OnMessageReceived;
        await lifetime.CancelAsync();

        if (scrollWatcherAttached)
        {
            try
            {
                await jsRuntime.InvokeVoidAsync("robaloUi.unobserveScroll", scrollContainer);
            }
            catch (Exception exception) when (exception is JSException or ObjectDisposedException)
            {
                // The page may already be unloading.
            }
        }

        scrollWatcher?.Dispose();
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
        if (lifetime.IsCancellationRequested || UpdateThreadActivityIfListed(message.ThreadId, message.CreatedOn))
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

            if (!UpdateThreadActivityIfListed(thread.Id, thread.ModifiedOn))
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

    private bool UpdateThreadActivityIfListed(string threadId, DateTimeOffset lastActivity)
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
        }

        return true;
    }

    private async Task ToggleDetailsAsync(string threadId)
    {
        bool isVisible;
        try
        {
            isVisible = await jsRuntime.InvokeAsync<bool>(
                "robaloUi.isVisible",
                $"thread-details-{threadId}");
        }
        catch (JSException)
        {
            isVisible = expandedThreadId == threadId;
        }

        if (isVisible)
        {
            if (expandedThreadId == threadId)
            {
                expandedThreadId = null;
            }

            dismissedThreadId = threadId;
        }
        else
        {
            dismissedThreadId = null;
            expandedThreadId = threadId;
        }
    }

    private void DismissDetails(string threadId)
    {
        if (expandedThreadId == threadId)
        {
            expandedThreadId = null;
        }

        dismissedThreadId = threadId;
    }

    private void OnThreadMouseEnter(string threadId)
    {
        if (expandedThreadId is not null && expandedThreadId != threadId)
        {
            expandedThreadId = null;
        }

        dismissedThreadId = null;
    }

    private void ClearDismissedOnLeave(string threadId)
    {
        if (dismissedThreadId == threadId)
        {
            dismissedThreadId = null;
        }
    }

    private static (char Letter, uint ColorIndex) GetThreadBadge(string threadId)
    {
        uint hash = 0;
        foreach (var character in threadId)
        {
            hash = unchecked(hash * 31 + character);
        }

        const int alphabetLength = 26;
        // Use the higher bits for the letter so a palette change leaves it stable.
        var letterIndex = (int)((hash >> 8) % alphabetLength);
        return ((char)('A' + letterIndex), hash % ThreadColorCount);
    }

    private static bool IsRelativeTimestamp(DateTimeOffset date) =>
        TimestampFormatter.IsRelative(date, DateTimeOffset.UtcNow);

    private static string FormatTimestamp(DateTimeOffset date) =>
        TimestampFormatter.Format(date, DateTimeOffset.UtcNow);

    private sealed record ScrollState(bool CanScrollUp, bool CanScrollDown);
}
