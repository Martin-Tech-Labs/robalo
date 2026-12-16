using Microsoft.AspNetCore.Components.Web;

namespace Robalo.WebApplication.Layout;

public partial class MainLayout
{
    private const int MinimumSidebarWidth = 224;
    private const int MaximumSidebarWidth = 384;
    private const int KeyboardResizeStep = 16;

    private ThreadListItem? selectedThread;
    private int sidebarWidth = 304;
    private long? resizePointerId;
    private double resizeStartX;
    private int resizeStartWidth;

    private void SelectThread(ThreadListItem thread) => selectedThread = thread;

    private void BeginResize(PointerEventArgs args)
    {
        if (resizePointerId is not null || !args.IsPrimary || args.Button != 0)
        {
            return;
        }

        resizePointerId = args.PointerId;
        resizeStartX = args.ClientX;
        resizeStartWidth = sidebarWidth;
    }

    private void ResizeSidebar(PointerEventArgs args)
    {
        if (resizePointerId == args.PointerId)
        {
            var delta = (int)Math.Round(args.ClientX - resizeStartX);
            sidebarWidth = Math.Clamp(resizeStartWidth + delta, MinimumSidebarWidth, MaximumSidebarWidth);
        }
    }

    private void EndResize(PointerEventArgs args)
    {
        if (resizePointerId == args.PointerId)
        {
            resizePointerId = null;
        }
    }

    private void ResizeWithKeyboard(KeyboardEventArgs args)
    {
        sidebarWidth = args.Key switch
        {
            "ArrowLeft" => Math.Max(MinimumSidebarWidth, sidebarWidth - KeyboardResizeStep),
            "ArrowRight" => Math.Min(MaximumSidebarWidth, sidebarWidth + KeyboardResizeStep),
            _ => sidebarWidth
        };
    }
}
