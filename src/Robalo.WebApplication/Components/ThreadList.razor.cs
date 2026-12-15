using System.Globalization;
using System.Text.Json;

namespace Robalo.WebApplication.Components;

public partial class ThreadList(ControllerClient controller)
{
    private ThreadListItem[]? threads;
    private string? expandedThreadId;
    private bool loadFailed;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            threads = await controller.ListThreads();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            loadFailed = true;
        }
    }

    private void ToggleDetails(string threadId) =>
        expandedThreadId = expandedThreadId == threadId ? null : threadId;

    private static string FormatDate(DateTimeOffset date) =>
        date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
