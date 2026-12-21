using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class ThreadDetails(IJSRuntime jsRuntime)
{
    private readonly string detailsId = $"thread-details-{Guid.NewGuid():N}";
    private bool hoverEnabled;

    [Parameter, EditorRequired]
    public bool CanDelete { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<ThreadListItem> DeleteRequested { get; set; }

    [Parameter, EditorRequired]
    public required ThreadListItem Thread { get; set; }

    [Parameter, EditorRequired]
    public required RenderFragment ChildContent { get; set; }

    [Parameter]
    public bool Floating { get; set; }

    [Parameter]
    public string? ExpandedThreadId { get; set; }

    [Parameter]
    public EventCallback<string?> ExpandedThreadIdChanged { get; set; }

    private bool IsExpanded => ExpandedThreadId == Thread.Id;

    private async Task ToggleAsync()
    {
        var visible = IsExpanded;
        try
        {
            visible = await jsRuntime.InvokeAsync<bool>("robaloUi.isVisible", detailsId);
        }
        catch (JSException)
        {
            // Fall back to the explicit tap state when hover cannot be checked.
        }

        if (visible)
        {
            await DismissAsync();
            return;
        }

        await ExpandedThreadIdChanged.InvokeAsync(Thread.Id);
    }

    private async Task RequestDeletionAsync()
    {
        await DismissAsync();
        await DeleteRequested.InvokeAsync(Thread);
    }

    private Task DismissAsync()
    {
        hoverEnabled = false;
        return IsExpanded ? ExpandedThreadIdChanged.InvokeAsync(null) : Task.CompletedTask;
    }

    private Task OnBadgeMouseEnterAsync()
    {
        hoverEnabled = true;
        return ExpandedThreadId is not null && !IsExpanded
            ? ExpandedThreadIdChanged.InvokeAsync(null)
            : Task.CompletedTask;
    }

    private static bool IsRelativeTimestamp(DateTimeOffset date) =>
        TimestampFormatter.IsRelative(date, DateTimeOffset.UtcNow);

    private static string FormatTimestamp(DateTimeOffset date) =>
        TimestampFormatter.Format(date, DateTimeOffset.UtcNow);
}
