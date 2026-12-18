using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Robalo.WebApplication.Components;

public partial class DeleteThreadDialog(ControllerClient controller) : IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private ElementReference cancelButton;
    private bool deleting;
    private string? error;

    [Parameter, EditorRequired]
    public EventCallback<ThreadListItem> ThreadMissing { get; set; }

    [Parameter, EditorRequired]
    public required ThreadListItem Thread { get; set; }

    [Parameter, EditorRequired]
    public EventCallback Cancelled { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<string> Deleted { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await cancelButton.FocusAsync();
        }
    }

    private Task HandleKeyDownAsync(KeyboardEventArgs args) =>
        args.Key == "Escape" && !deleting ? Cancelled.InvokeAsync() : Task.CompletedTask;

    private async Task DeleteAsync()
    {
        if (deleting)
        {
            return;
        }

        deleting = true;
        error = null;
        try
        {
            await controller.DeleteThreadAsync(Thread.SelfHref, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            await ThreadMissing.InvokeAsync(Thread);
            return;
        }
        catch (HttpRequestException exception)
        {
            deleting = false;
            error = $"Couldn’t delete this chat. {ControllerClient.FormatError(exception)}";
            return;
        }

        await Deleted.InvokeAsync(Thread.Id);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
