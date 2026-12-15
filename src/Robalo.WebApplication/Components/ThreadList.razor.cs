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
            threads = (await controller.ListThreads())
                .OrderByDescending(thread => thread.ModifiedOn)
                .ToArray();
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

    private static string FormatTimestamp(DateTimeOffset date)
    {
        var elapsed = DateTimeOffset.UtcNow - date.ToUniversalTime();
        if (elapsed < TimeSpan.Zero || elapsed >= TimeSpan.FromDays(7))
        {
            return date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        }

        if (elapsed.TotalDays >= 1)
        {
            return FormatAgo((int)elapsed.TotalDays, "day");
        }

        if (elapsed.TotalHours >= 1)
        {
            return FormatAgo((int)elapsed.TotalHours, "hour");
        }

        if (elapsed.TotalMinutes >= 1)
        {
            return FormatAgo((int)elapsed.TotalMinutes, "minute");
        }

        return FormatAgo(Math.Max(1, (int)elapsed.TotalSeconds), "second");
    }

    private static string FormatAgo(int count, string unit) =>
        $"{count} {unit}{(count == 1 ? string.Empty : "s")} ago";
}
