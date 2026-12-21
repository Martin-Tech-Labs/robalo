using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class ScrollPane(IJSRuntime jsRuntime) : IAsyncDisposable
{
    private ElementReference scrollContainer;
    private DotNetObjectReference<ScrollPane>? scrollWatcher;
    private bool canScrollUp;
    private bool canScrollDown;
    private bool hasUnread;
    private int bottomVisits;

    [Parameter, EditorRequired]
    public required string Label { get; set; }

    [Parameter]
    public bool StartAtBottom { get; set; }

    [Parameter]
    public EventCallback OnNearTop { get; set; }

    [Parameter]
    public EventCallback<bool> UnreadChanged { get; set; }

    [Parameter]
    public bool InitiallyUnread { get; set; }

    [Parameter, EditorRequired]
    public required RenderFragment ChildContent { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        hasUnread = InitiallyUnread;
        scrollWatcher = DotNetObjectReference.Create(this);
        try
        {
            await jsRuntime.InvokeVoidAsync("robaloUi.observeScroll", scrollContainer, scrollWatcher, StartAtBottom, OnNearTop.HasDelegate);
        }
        catch (JSException)
        {
            // Native scrolling still works without the hints.
        }
    }

    internal async Task MarkUnreadAsync(Task<bool> incoming)
    {
        var visits = bottomVisits;
        if (canScrollDown && !hasUnread && await incoming && visits == bottomVisits)
        {
            hasUnread = true;
            await UnreadChanged.InvokeAsync(true);
            StateHasChanged();
        }
    }

    [JSInvokable]
    public async Task RefreshScrollStateAsync(bool up, bool down)
    {
        canScrollUp = up;
        canScrollDown = down;
        if (!down)
        {
            bottomVisits++;
            if (hasUnread)
            {
                hasUnread = false;
                await UnreadChanged.InvokeAsync(false);
            }
        }

        await InvokeAsync(StateHasChanged);
    }

    [JSInvokable]
    public Task ReachedTopAsync() => OnNearTop.InvokeAsync();

    private async Task ScrollAsync(int direction)
    {
        try
        {
            await jsRuntime.InvokeVoidAsync("robaloUi.scrollByViewport", scrollContainer, direction);
        }
        catch (JSException)
        {
            // The pane may already have been removed.
        }
    }

    public async ValueTask DisposeAsync()
    {
        bottomVisits++;
        if (scrollWatcher is null)
        {
            return;
        }

        try
        {
            await jsRuntime.InvokeVoidAsync("robaloUi.unobserveScroll", scrollContainer);
        }
        catch (Exception exception) when (exception is JSException or ObjectDisposedException)
        {
            // The page may already be unloading.
        }
        finally
        {
            scrollWatcher.Dispose();
        }
    }
}
