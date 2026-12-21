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
    private const int SwipeThreshold = 64;
    private ElementReference textBox;
    private TouchPoint? swipeStart;
    private int swipeDistance;

    [Parameter, EditorRequired]
    public required string DraftKey { get; set; }

    [Parameter]
    public EventCallback ThreadMissing { get; set; }

    [Parameter, EditorRequired]
    public required Func<string, CancellationToken, Task<string>> Submit { get; set; }

    [Parameter]
    public EventCallback<string> MessageSent { get; set; }

    private bool HasDraft => !string.IsNullOrWhiteSpace(Draft);

    private bool CanSend => controller.IsOnline && !isSubmitting && HasDraft;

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

    private bool CanSwipeToSend()
    {
        try
        {
            return CanSend && jsRuntime is IJSInProcessRuntime browser &&
                browser.Invoke<bool>("robaloUi.canSwipeToSend", textBox);
        }
        catch (JSException)
        {
            return false;
        }
    }

    private void StartSwipe(TouchEventArgs args)
    {
        ResetSwipe();
        if (args.Touches is [var touch] && CanSwipeToSend())
        {
            swipeStart = touch;
        }
    }

    private int UpwardDistance(TouchPoint touch)
    {
        if (swipeStart is not { } start || touch.Identifier != start.Identifier)
        {
            return 0;
        }

        var up = start.ClientY - touch.ClientY;
        return up > 2 * Math.Abs(touch.ClientX - start.ClientX) ? (int)up : 0;
    }

    private void UpdateSwipe(TouchEventArgs args)
    {
        if (args.Touches is [var touch])
        {
            swipeDistance = Math.Min(SwipeThreshold, UpwardDistance(touch));
        }
        else
        {
            ResetSwipe();
        }
    }

    private Task FinishSwipeAsync(TouchEventArgs args)
    {
        var send = args.Touches.Length == 0 && args.ChangedTouches is [var end] &&
            UpwardDistance(end) >= SwipeThreshold && CanSwipeToSend();
        ResetSwipe();
        return send ? SubmitAsync() : Task.CompletedTask;
    }

    private void ResetSwipe()
    {
        swipeStart = null;
        swipeDistance = 0;
    }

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

            var draftAfterSubmit = Draft;
            if (string.Equals(draftAfterSubmit, content, StringComparison.Ordinal))
            {
                Draft = string.Empty;
            }
            else if (draftAfterSubmit.StartsWith(content, StringComparison.Ordinal))
            {
                Draft = draftAfterSubmit[content.Length..];
            }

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
