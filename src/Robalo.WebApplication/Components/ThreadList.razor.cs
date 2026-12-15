using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class ThreadList(
    ControllerClient controller,
    IJSRuntime javaScript,
    ILogger<ThreadList> logger)
{
    private ElementReference threadList;
    private ThreadListItem[]? threads;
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

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            try
            {
                await using var module = await javaScript.InvokeAsync<IJSObjectReference>("import", "./js/thread-list.js");
                await module.InvokeVoidAsync("initialize", threadList);
            }
            catch (JSException exception)
            {
                logger.LogWarning(exception, "Could not initialize the thread details preview.");
            }
        }
    }

    private static string FormatDate(DateTimeOffset date) =>
        date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
