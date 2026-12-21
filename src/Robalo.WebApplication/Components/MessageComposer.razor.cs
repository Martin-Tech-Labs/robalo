using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class MessageComposer(ControllerClient controller, MessageDrafts drafts, IJSRuntime jsRuntime) : IDisposable
{
    private readonly bool useCommand = UsesCommandKey(jsRuntime);
    private readonly CancellationTokenSource lifetime = new();
    private string Draft
    {
        get => drafts.Get(DraftKey);
        set => drafts.Set(DraftKey, value);
    }

    private string? error;
    private string? lengthNotice;
    private bool isSubmitting;
    private bool disposed;

    [Parameter, EditorRequired]
    public required string DraftKey { get; set; }

    [Parameter]
    public EventCallback ThreadMissing { get; set; }

    [Parameter, EditorRequired]
    public required Func<string, CancellationToken, Task<string>> Submit { get; set; }

    [Parameter]
    public EventCallback<string> MessageSent { get; set; }

    private bool CanSend => controller.IsOnline && !isSubmitting && !string.IsNullOrWhiteSpace(Draft);

    protected override void OnInitialized() => controller.ConnectionChanged += OnConnectionChanged;

    private void OnConnectionChanged() => _ = InvokeAsync(StateHasChanged);

    // Browsers without field-sizing still grow for explicit line breaks.
    private int DraftRows => Math.Clamp(1 + Draft.AsSpan().Count('\n'), 2, 8);

    public void Dispose()
    {
        disposed = true;
        controller.ConnectionChanged -= OnConnectionChanged;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private static bool UsesCommandKey(IJSRuntime jsRuntime)
    {
        try
        {
            return jsRuntime is IJSInProcessRuntime browser && browser.Invoke<bool>("robaloUi.usesCommandKey");
        }
        catch (JSException)
        {
            return false;
        }
    }

    private Task HandleKeyDownAsync(KeyboardEventArgs args) =>
        args.Key == "Enter" && !args.ShiftKey && !args.AltKey && !args.Repeat && !args.IsComposing &&
        (useCommand ? args.MetaKey && !args.CtrlKey : args.CtrlKey && !args.MetaKey)
            ? SubmitAsync()
            : Task.CompletedTask;

    private async Task SubmitAsync()
    {
        if (!CanSend)
        {
            return;
        }

        isSubmitting = true;
        error = null;
        lengthNotice = null;
        var content = Draft;
        try
        {
            var threadId = await Submit(content, lifetime.Token);
            if (disposed)
            {
                return;
            }

            Draft = string.Empty;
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
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound && ThreadMissing.HasDelegate && !disposed)
        {
            await ThreadMissing.InvokeAsync();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!disposed)
            {
                error = !controller.IsOnline || exception is HttpRequestException { StatusCode: null } or OperationCanceledException
                    ? "The connection was interrupted. Check the chat before sending again. Your draft is still here."
                    : ControllerClient.FormatError(exception);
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
