using System.Text.Json;
using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class MessageComposer(ControllerClient controller) : IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private string draft = string.Empty;
    private string? error;
    private string? lengthNotice;
    private bool isSubmitting;
    private bool disposed;

    [Parameter, EditorRequired]
    public required Uri SubmitHref { get; set; }

    [Parameter]
    public EventCallback<string> MessageSent { get; set; }

    public void Dispose()
    {
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private async Task SubmitAsync()
    {
        if (isSubmitting || string.IsNullOrWhiteSpace(draft))
        {
            return;
        }

        isSubmitting = true;
        error = null;
        lengthNotice = null;
        var content = draft;
        try
        {
            var threadId = await controller.SendMessageAsync(SubmitHref, content, lifetime.Token);
            if (disposed)
            {
                return;
            }

            draft = string.Empty;
            await MessageSent.InvokeAsync(threadId);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (MessageTooLongException tooLong) when (!disposed)
        {
            lengthNotice = $"Wow, your message is so impressive! It has {content.Length} characters! " +
                $"The app accepts only {tooLong.Limit} characters, which is a bummer. " +
                "Would you mind shortening it, or sending as several messages? Sorry for letting you down 😞";
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!disposed)
            {
                error = ControllerClient.FormatError(exception);
            }
        }
        finally
        {
            if (!disposed)
            {
                isSubmitting = false;
            }
        }
    }
}
