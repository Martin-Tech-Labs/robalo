using System.Net;
using System.Text.Json;
using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class ChatWindow(ControllerClient controller) : IDisposable
{
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseSoftlineBreakAsHardlineBreak()
        .Build();
    private static readonly HtmlSanitizer MarkdownSanitizer = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock appendLock = new();
    private IDisposable? threadSubscription;
    private ChatMessage[]? messages;
    private Uri? previousMessagesHref;
    private string? expandedThreadId;
    private string? loadError;
    private string? olderLoadError;
    private bool isLoadingOlder;
    private bool disposed;

    [Parameter, EditorRequired]
    public EventCallback<ThreadListItem> ThreadMissing { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<ThreadListItem> DeleteRequested { get; set; }

    [Parameter, EditorRequired]
    public required ThreadListItem Thread { get; set; }

    private bool IsTyping => controller.IsTyping(Thread.Id);

    private bool IsCompacting => controller.IsCompacting(Thread.Id);

    protected override Task OnInitializedAsync()
    {
        controller.ActivityChanged += OnActivityChanged;
        return LoadMessagesAsync();
    }

    private void OnActivityChanged() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        disposed = true;
        controller.ActivityChanged -= OnActivityChanged;
        threadSubscription?.Dispose();
        threadSubscription = null;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private async Task LoadMessagesAsync()
    {
        loadError = null;
        olderLoadError = null;
        previousMessagesHref = null;
        isLoadingOlder = false;
        var cancellationToken = lifetime.Token;
        try
        {
            var page = await controller.GetMessagePageAsync(Thread.MessagesHref, cancellationToken);
            if (disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            messages = OrderMessages(page.Messages.Select(message => new ChatMessage(message, RenderMarkdown(message.Content))));
            previousMessagesHref = page.PreviousHref;
            threadSubscription?.Dispose();
            threadSubscription = page.Messages.Length > 0
                ? controller.SubscribeThreadEvents(page.Messages[^1].Links.Events.Href, OnMessageReceived)
                : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound && !disposed)
        {
            await ThreadMissing.InvokeAsync(Thread);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            loadError = ControllerClient.FormatError(exception);
        }
    }

    private Task RetryOlderMessagesAsync()
    {
        olderLoadError = null;
        return LoadOlderMessagesAsync();
    }

    private async Task LoadOlderMessagesAsync()
    {
        if (disposed || isLoadingOlder || olderLoadError is not null || previousMessagesHref is not { } pageHref)
        {
            return;
        }

        isLoadingOlder = true;
        var cancellationToken = lifetime.Token;
        try
        {
            var page = await controller.GetMessagePageAsync(pageHref, cancellationToken);
            if (disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            lock (appendLock)
            {
                if (disposed || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                var existing = messages ?? [];
                var existingIds = new HashSet<string>(existing.Select(entry => entry.Message.MessageId));
                var older = page.Messages
                    .Where(message => existingIds.Add(message.MessageId))
                    .Select(message => new ChatMessage(message, RenderMarkdown(message.Content)));
                messages = OrderMessages([.. existing, .. older]);
                previousMessagesHref = page.PreviousHref;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!disposed)
            {
                olderLoadError = ControllerClient.FormatError(exception);
            }
        }
        finally
        {
            if (!disposed)
            {
                isLoadingOlder = false;
            }
        }
    }

    private void OnMessageReceived(StreamMessage message) =>
        _ = InvokeAsync(() => AppendMessage(message));

    private void AppendMessage(StreamMessage message)
    {
        lock (appendLock)
        {
            if (disposed || lifetime.IsCancellationRequested || messages is null || message.ThreadId != Thread.Id)
            {
                return;
            }

            if (messages.Any(existing => existing.Message.MessageId == message.MessageId))
            {
                return;
            }

            var response = new MessageResponse(
                message.MessageId,
                message.MessageNumber,
                message.EventType,
                message.Content,
                message.CreatedOn,
                message.Model,
                message.RepliedToMessageId,
                message.Links);
            messages = OrderMessages([.. messages, new ChatMessage(response, RenderMarkdown(message.Content), IsLive: true)]);
        }

        StateHasChanged();
    }

    private static ChatMessage[] OrderMessages(IEnumerable<ChatMessage> messages)
    {
        var ordered = new List<ChatMessage>();
        foreach (var entry in messages.OrderBy(entry => entry.Message.MessageNumber))
        {
            var repliedToMessageId = entry.Message.RepliedToMessageId;
            if (!string.IsNullOrWhiteSpace(repliedToMessageId))
            {
                var targetIndex = ordered.FindIndex(existing => existing.Message.MessageId == repliedToMessageId);
                if (targetIndex >= 0)
                {
                    var insertIndex = targetIndex;
                    while (insertIndex + 1 < ordered.Count &&
                           ordered[insertIndex + 1].Message.RepliedToMessageId == repliedToMessageId)
                    {
                        insertIndex++;
                    }

                    ordered.Insert(insertIndex + 1, entry);
                    continue;
                }
            }

            ordered.Add(entry);
        }

        return [.. ordered];
    }

    private static MarkupString RenderMarkdown(string content) =>
        new(MarkdownSanitizer.Sanitize(Markdown.ToHtml(content, MarkdownPipeline)));

    private static MessagePresentation GetMessagePresentation(string eventType) => eventType switch
    {
        "UserMessageAdded" => new("You", "chat-message-user", false),
        "UserMessageCopied" => new("You", "chat-message-user", true),
        "AssistantMessageAdded" => new("AI", "chat-message-assistant", false),
        "AssistantMessageCopied" => new("AI", "chat-message-assistant", true),
        "SummaryMessageAdded" => new("Summary", "chat-message-summary", false),
        "SummaryMessageCopied" => new("Summary", "chat-message-summary", true),
        _ => new("Message", "chat-message-assistant", false)
    };

    private sealed record ChatMessage(MessageResponse Message, MarkupString Content, bool IsLive = false);

    private sealed record MessagePresentation(string Label, string Style, bool IsCopied);
}
