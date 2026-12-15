using System.Globalization;

namespace Robalo.WebApplication.Components;

public partial class ThreadList(ControllerClient controller)
{
    private ThreadListItem[]? threads;
    private string? expandedThreadId;
    private string? loadError;

    protected override Task OnInitializedAsync() => LoadThreadsAsync();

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
    }

    private void ToggleDetails(string threadId) =>
        expandedThreadId = expandedThreadId == threadId ? null : threadId;

    private static string FormatDate(DateTimeOffset date) =>
        date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
