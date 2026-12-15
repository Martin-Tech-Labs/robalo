using System.Globalization;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class ThreadList(ControllerClient controller, IJSRuntime jsRuntime)
{
    private ThreadListItem[]? threads;
    private string? expandedThreadId;
    private string? dismissedThreadId;
    private string? loadError;
    private bool initialLoadCompleted;
    private bool startupSplashHidden;

    protected override Task OnInitializedAsync() => LoadThreadsAsync();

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

    private async Task LoadThreadsAsync()
    {
        loadError = null;
        threads = null;

        try
        {
            threads = await controller.ListThreads();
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

    private static string FormatDate(DateTimeOffset date) =>
        date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
