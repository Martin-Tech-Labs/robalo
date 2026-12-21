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
    private ScrollPane? history;
    private IDisposable? threadSubscription;
    private ChatMessage[]? messages;
    private MessageResponse? checkpoint;
    private Uri? previousMessagesHref;
    private string? expandedThreadId;
    private string? loadError;
    private string? olderLoadError;
    private bool isLoading;
    private bool isLoadingOlder;
    private bool disposed;

    [Parameter, EditorRequired]
    public EventCallback<ThreadListItem> ThreadMissing { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<ThreadListItem> DeleteRequested { get; set; }

    [Parameter, EditorRequired]
    public required ThreadListItem Thread { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<bool> UnreadChanged { get; set; }

    [Parameter]
    public bool InitiallyUnread { get; set; }

    private bool IsTyping => controller.IsTyping(Thread.Id);

    private bool IsCompacting => controller.IsCompacting(Thread.Id);

    protected override Task OnInitializedAsync()
    {
        controller.ActivityChanged += OnActivityChanged;
        controller.ConnectionChanged += OnConnectionChanged;
        if (controller.Cache.Open(Thread.Id) is { } cached)
        {
            messages = OrderMessages(cached.Messages.Select(ToChatMessage));
            previousMessagesHref = cached.PreviousHref;
            checkpoint = cached.Checkpoint;
        }

        return controller.IsOnline ? LoadMessagesAsync() : Task.CompletedTask;
    }

    private void OnConnectionChanged() => _ = InvokeAsync(async () =>
    {
        if (disposed)
        {
            return;
        }

        if (controller.IsOnline)
        {
            await LoadMessagesAsync();
        }

        if (!disposed)
        {
            StateHasChanged();
        }
    });

    private void OnActivityChanged() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        disposed = true;
        controller.ActivityChanged -= OnActivityChanged;
        controller.ConnectionChanged -= OnConnectionChanged;
        threadSubscription?.Dispose();
        threadSubscription = null;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private async Task LoadMessagesAsync()
    {
        if (isLoading || disposed || !controller.IsOnline)
        {
            return;
        }

        isLoading = true;
        loadError = null;
        olderLoadError = null;
        var cancellationToken = lifetime.Token;
        try
        {
            var page = await controller.GetMessagePageAsync(Thread.MessagesHref, cancellationToken);
            if (disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (checkpoint is null)
            {
                messages = OrderMessages(page.Messages.Select(ToChatMessage));
                previousMessagesHref = page.PreviousHref;
                checkpoint = page.Messages.LastOrDefault();
                controller.Cache.SaveInitialPage(Thread.Id, page);
            }
            else
            {
                // A refresh must never extend the history backwards. Keep the saved previous-page link.
                var newer = page.Messages.Where(message => message.MessageNumber > checkpoint.MessageNumber).ToArray();
                if (newer.Length > 0)
                {
                    MergeMessages(newer);
                    foreach (var message in newer)
                    {
                        controller.Cache.Append(Thread.Id, message);
                    }
                }
            }

            // Replay from the last confirmed cursor, even if the gap exceeds the latest page.
            if (threadSubscription is null && checkpoint is not null)
            {
                threadSubscription = controller.SubscribeThreadEvents(checkpoint.Links.Events.Href, OnMessageReceived);
            }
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
            loadError = "Couldn’t refresh this conversation. Please try again.";
        }
        finally
        {
            isLoading = false;
        }
    }

    private Task RetryOlderMessagesAsync()
    {
        olderLoadError = null;
        return LoadOlderMessagesAsync();
    }

    private async Task LoadOlderMessagesAsync()
    {
        if (disposed || !controller.IsOnline || isLoadingOlder || olderLoadError is not null || previousMessagesHref is not { } pageHref)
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

                MergeMessages(page.Messages);
                controller.Cache.SaveOlderPage(Thread.Id, page);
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
                olderLoadError = "Couldn’t load older messages.";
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

    private static ChatMessage ToChatMessage(MessageResponse message) =>
        new(message, RenderMarkdown(message.Content));

    private void MergeMessages(MessageResponse[] page)
    {
        var existing = messages ?? [];
        var ids = existing.Select(entry => entry.Message.MessageId).ToHashSet();
        messages = OrderMessages(existing.Concat(page.Where(message => ids.Add(message.MessageId)).Select(ToChatMessage)));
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

            var response = message.ToResponse();
            controller.Cache.Append(message.ThreadId, response, fromThreadStream: true);
            if (checkpoint is null || response.MessageNumber > checkpoint.MessageNumber)
            {
                checkpoint = response;
            }

            if (messages.Any(existing => existing.Message.MessageId == message.MessageId))
            {
                return;
            }

            messages = OrderMessages([.. messages, new ChatMessage(response, RenderMarkdown(message.Content), IsLive: true)]);
        }

        if (history is not null)
        {
            _ = history.MarkUnreadAsync(controller.IsIncomingAsync(message.MessageId));
        }

        StateHasChanged();
    }

    private static ChatMessage[] OrderMessages(IEnumerable<ChatMessage> messages)
    {
        var ordered = new List<ChatMessage>();
        var segmentStart = 0;
        CopiedGroup? group = null;
        foreach (var entry in messages.OrderBy(entry => entry.Message.MessageNumber))
        {
            // Form copy runs in message-number order, before positioning ordinary replies.
            if (entry.Message.EventType is "UserMessageCopied" or "AssistantMessageCopied" or "SummaryMessageCopied")
            {
                group ??= new CopiedGroup();
                // Older pages can prepend copies to a group that is already expanded.
                group.Expanded |= entry.Group?.Expanded == true;
                group.Entries.Add(entry);
                entry.Group = group;
                ordered.Add(entry);
                continue;
            }

            group = null;
            if (entry.Message.EventType == "BreakMessageAdded")
            {
                ordered.Add(entry);
                segmentStart = ordered.Count;
                continue;
            }

            if (entry.Message.EventType == "AssistantMessageAdded" &&
                entry.Message.RepliedToMessageId is { } targetId)
            {
                var targetIndex = ordered.FindIndex(segmentStart, existing =>
                    existing.Message.EventType == "UserMessageAdded" && existing.Message.MessageId == targetId);
                if (targetIndex >= 0)
                {
                    var insertIndex = targetIndex + 1;
                    while (insertIndex < ordered.Count &&
                           ordered[insertIndex].Message.EventType == "AssistantMessageAdded" &&
                           ordered[insertIndex].Message.RepliedToMessageId == targetId)
                    {
                        insertIndex++;
                    }

                    ordered.Insert(insertIndex, entry);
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

    private sealed record ChatMessage(MessageResponse Message, MarkupString Content, bool IsLive = false)
    {
        public CopiedGroup? Group { get; set; }
        public bool SummaryCollapsed { get; set; } = Message.EventType == "SummaryMessageAdded";
    }

    private sealed class CopiedGroup
    {
        public List<ChatMessage> Entries { get; } = [];
        public bool Expanded { get; set; }
        public IEnumerable<ChatMessage> VisibleEntries => Expanded ? Entries : [];
    }

    private sealed record MessagePresentation(string Label, string Style, bool IsCopied);
}
