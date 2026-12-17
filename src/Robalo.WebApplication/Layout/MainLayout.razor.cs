using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Layout;

public partial class MainLayout(IJSRuntime jsRuntime)
{
    private const int MinimumSidebarWidth = 224;
    private const int KeyboardResizeStep = 16;

    private ThreadListItem? selectedThread;
    private Uri? createThreadHref;
    private string? pendingThreadId;
    private int sidebarWidth = 304;
    private int? maxSidebarWidth;
    private long? resizePointerId;
    private double resizeStartX;
    private int resizeStartWidth;
    private ElementReference pageContainer;
    private ElementReference divider;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        await RefreshMaxSidebarWidthAsync();
        StateHasChanged();
    }

    private void SelectThread(ThreadListItem thread)
    {
        pendingThreadId = null;
        selectedThread = thread;
    }

    private void StartNewThread(Uri href)
    {
        selectedThread = null;
        pendingThreadId = null;
        createThreadHref = href;
    }

    private void ThreadCreated(string threadId) => pendingThreadId = threadId;

    private async Task BeginResizeAsync(PointerEventArgs args)
    {
        if (resizePointerId is not null || !args.IsPrimary || args.Button != 0)
        {
            return;
        }

        resizePointerId = args.PointerId;
        resizeStartX = args.ClientX;
        resizeStartWidth = sidebarWidth;
        await RefreshMaxSidebarWidthAsync();
    }

    private void ResizeSidebar(PointerEventArgs args)
    {
        if (resizePointerId == args.PointerId)
        {
            var delta = (int)Math.Round(args.ClientX - resizeStartX);
            sidebarWidth = ClampSidebarWidth(resizeStartWidth + delta);
        }
    }

    private void EndResize(PointerEventArgs args)
    {
        if (resizePointerId == args.PointerId)
        {
            resizePointerId = null;
        }
    }

    private async Task ResizeWithKeyboardAsync(KeyboardEventArgs args)
    {
        if (args.Key is not ("ArrowLeft" or "ArrowRight"))
        {
            return;
        }

        await RefreshMaxSidebarWidthAsync();
        sidebarWidth = args.Key switch
        {
            "ArrowLeft" => Math.Max(MinimumSidebarWidth, sidebarWidth - KeyboardResizeStep),
            "ArrowRight" => ClampSidebarWidth(sidebarWidth + KeyboardResizeStep),
            _ => sidebarWidth
        };
    }

    private async Task RefreshMaxSidebarWidthAsync()
    {
        try
        {
            var width = await jsRuntime.InvokeAsync<int>("robaloUi.getSidebarMaxWidth", pageContainer, divider);
            maxSidebarWidth = width > 0 ? Math.Max(MinimumSidebarWidth, width) : null;
        }
        catch (JSException)
        {
            // Keep the previous limit if the layout cannot be measured.
        }
    }

    private int ClampSidebarWidth(int width) =>
        Math.Clamp(width, MinimumSidebarWidth, maxSidebarWidth ?? int.MaxValue);
}
