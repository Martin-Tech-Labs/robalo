using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Robalo.WebApplication.Components;

namespace Robalo.WebApplication.Layout;

public partial class MainLayout(IJSRuntime jsRuntime, ControllerClient controller, MessageDrafts drafts, NavigationManager navigation) : IDisposable
{
    private const string NewChatFragment = "#new";
    private const string ThreadPrefix = "#thread=";
    private const int MinimumSidebarWidth = 224;
    private const int KeyboardResizeStep = 16;

    private readonly HashSet<string> unreadThreadIds = new();
    private ThreadList? threadList;
    private ThreadListItem? deletionTarget;
    private ThreadListItem? missingThread;
    private string? previousThreadId;
    private ThreadListItem? selectedThread;
    private Uri? createThreadHref;
    private string? pendingThreadId;
    private bool hasThreads;
    private bool sidebarOpen;
    private TouchPoint? swipeStart;
    private int sidebarWidth = 304;
    private int? maxSidebarWidth;
    private long? resizePointerId;
    private double resizeStartX;
    private int resizeStartWidth;
    private ElementReference pageContainer;
    private ElementReference divider;

    private bool ShowMenuDot => !sidebarOpen && unreadThreadIds.Any(id => id != selectedThread?.Id);

    private void SetUnread(string id, bool unread)
    {
        if (unread)
        {
            unreadThreadIds.Add(id);
        }
        else
        {
            unreadThreadIds.Remove(id);
        }
    }

    protected override void OnInitialized()
    {
        controller.ConnectionChanged += OnConnectionChanged;
        navigation.LocationChanged += OnLocationChanged;
    }

    private void OnConnectionChanged() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        controller.ConnectionChanged -= OnConnectionChanged;
        navigation.LocationChanged -= OnLocationChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        await RefreshMaxSidebarWidthAsync();
        StateHasChanged();
    }

    private void BeginSwipe(TouchEventArgs args)
    {
        swipeStart = args.Touches is [var touch] && (sidebarOpen || touch.ClientX <= 36)
            ? touch
            : null;
    }

    private void CancelSwipe() => swipeStart = null;

    private void EndSwipe(TouchEventArgs args)
    {
        var start = swipeStart;
        swipeStart = null;
        if (start is null || args.ChangedTouches is not [var end] || start.Identifier != end.Identifier)
        {
            return;
        }

        var horizontal = end.ClientX - start.ClientX;
        var vertical = end.ClientY - start.ClientY;
        if (Math.Abs(horizontal) >= 60 && Math.Abs(horizontal) > 2 * Math.Abs(vertical))
        {
            sidebarOpen = horizontal > 0;
        }
    }

    private void HandleKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape")
        {
            sidebarOpen = false;
        }
    }

    private void RequestDeletion(ThreadListItem thread)
    {
        if (controller.IsOnline)
        {
            deletionTarget = thread;
        }
    }

    private async Task OnThreadMissingAsync(ThreadListItem thread)
    {
        await OnThreadDeletedAsync(thread.Id);
        missingThread = thread;
    }

    private async Task OnThreadDeletedAsync(string id)
    {
        controller.Cache.Remove(id);
        drafts.Remove(id);
        unreadThreadIds.Remove(id);
        if (deletionTarget?.Id == id)
        {
            deletionTarget = null;
        }

        if (threadList is not null)
        {
            await threadList.RemoveThreadAsync(id);
            if (selectedThread?.Id == id)
            {
                BackToChat();
            }
        }
    }

    private void OnThreadsLoaded(Uri href)
    {
        createThreadHref = href;
        RestoreChat(navigation.Uri);
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        if (createThreadHref is not null)
        {
            RestoreChat(args.Location);
            StateHasChanged();
        }
    }

    private void RestoreChat(string location)
    {
        var fragment = new Uri(location).Fragment;
        if (fragment == NewChatFragment)
        {
            OpenNewChat(replace: true);
            return;
        }

        var id = fragment.StartsWith(ThreadPrefix, StringComparison.Ordinal)
            ? Uri.UnescapeDataString(fragment[ThreadPrefix.Length..])
            : null;
        OpenOrFallback(id);
    }

    private void SelectThread(ThreadListItem thread) => OpenThread(thread, replace: thread.Id == pendingThreadId);

    private void BackToChat() => OpenOrFallback(previousThreadId);

    private void OpenOrFallback(string? threadId)
    {
        if (threadList?.FindOrLatest(threadId) is { } thread)
        {
            OpenThread(thread, replace: true);
        }
        else
        {
            OpenNewChat(replace: true);
        }
    }

    private void OpenThread(ThreadListItem thread, bool replace)
    {
        if (selectedThread is not null && selectedThread.Id != thread.Id)
        {
            previousThreadId = selectedThread.Id;
        }

        selectedThread = thread;
        SetFragment(ThreadPrefix + Uri.EscapeDataString(thread.Id), replace);
    }

    private void StartNewThread() => OpenNewChat(replace: false);

    private void OpenNewChat(bool replace)
    {
        previousThreadId = selectedThread?.Id ?? previousThreadId;
        selectedThread = null;
        SetFragment(NewChatFragment, replace);
    }

    private void SetFragment(string fragment, bool replace)
    {
        sidebarOpen = false;
        pendingThreadId = null;
        var current = new Uri(navigation.Uri);
        if (current.Fragment != fragment)
        {
            navigation.NavigateTo(current.GetLeftPart(UriPartial.Query) + fragment, replace: replace);
        }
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
