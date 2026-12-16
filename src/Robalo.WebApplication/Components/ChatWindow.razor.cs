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
    private ChatMessage[]? messages;
    private string? loadError;

    [Parameter, EditorRequired]
    public required ThreadListItem Thread { get; set; }

    protected override Task OnInitializedAsync() => LoadMessagesAsync();

    public void Dispose()
    {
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
            messages = history.Select(message => new ChatMessage(message, RenderMarkdown(message.Content))).ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            loadError = ControllerClient.FormatError(exception);
        }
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
