using System.Text.Json;
using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class ChatWindow(ControllerClient controller) : IDisposable
{
    private const int MessageLimit = 25;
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
    private string? loadError;
    private bool disposed;

    [Parameter, EditorRequired]
    public required ThreadListItem Thread { get; set; }

    protected override Task OnInitializedAsync() => LoadMessagesAsync();

    public void Dispose()
    {
        disposed = true;
        threadSubscription?.Dispose();
        threadSubscription = null;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private async Task LoadMessagesAsync()
    {
        loadError = null;
        var cancellationToken = lifetime.Token;
        try
        {
            var history = await controller.GetLatestMessagesAsync(Thread.MessagesHref, MessageLimit, cancellationToken);
            if (disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            messages = history.Select(message => new ChatMessage(message, RenderMarkdown(message.Content))).ToArray();
            threadSubscription?.Dispose();
            threadSubscription = history.Length > 0
                ? controller.SubscribeThreadEvents(history[^1].Links.Events.Href, OnMessageReceived)
                : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            loadError = ControllerClient.FormatError(exception);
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
                message.Links);
            messages = [.. messages, new ChatMessage(response, RenderMarkdown(message.Content))];
        }

        StateHasChanged();
    }

    private static MarkupString RenderMarkdown(string content) =>
        new(MarkdownSanitizer.Sanitize(Markdown.ToHtml(content, MarkdownPipeline)));

    private static MessagePresentation GetMessagePresentation(string eventType) => eventType switch
    {
        "UserMessageAdded" => new("User", "chat-message-user", false),
        "UserMessageCopied" => new("User", "chat-message-user", true),
        "AssistantMessageAdded" => new("Assistant", "chat-message-assistant", false),
        "AssistantMessageCopied" => new("Assistant", "chat-message-assistant", true),
        "SummaryMessageAdded" => new("Summary", "chat-message-summary", false),
        "SummaryMessageCopied" => new("Summary", "chat-message-summary", true),
        _ => new("Message", "chat-message-assistant", false)
    };

    private sealed record ChatMessage(MessageResponse Message, MarkupString Content);

    private sealed record MessagePresentation(string Label, string Style, bool IsCopied);
}
