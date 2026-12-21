using System.Globalization;
using System.Net;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace Robalo.WebApplication;

public sealed class ControllerClient(HttpClient httpClient, ControllerOptions options, ILogger<ControllerClient> logger) : IAsyncDisposable
{
    private readonly CancellationTokenSource subscriptionCancellation = new();
    private readonly Dictionary<string, ThreadActivity> activities = new();
    private readonly HashSet<string> sentMessageIds = new();
    private readonly HashSet<Task> pendingSends = new();
    private Task? subscription;
    private Task? recovery;

    internal ChatMessageCache Cache { get; } = new();
    internal bool IsOnline { get; private set; } = true;
    internal event Action? ConnectionChanged;

    private Task CheckConnectionAsync()
    {
        if (recovery is null || recovery.IsCompleted)
        {
            recovery = WaitForControllerAsync(subscriptionCancellation.Token);
        }

        return recovery;
    }

    private async Task WaitForControllerAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // Bypass SendAsync so a failed probe cannot trigger another probe.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var discovery = await httpClient.GetFromJsonAsync(options.ControllerUrl,
                    ControllerJsonContext.Default.ServiceDiscoveryResponse, timeout.Token);
                if (discovery?.Links is null)
                {
                    throw new JsonException("Missing Controller discovery links.");
                }

                SetOnline(true);
                return;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                logger.LogDebug(exception, "Waiting for the Controller to reconnect.");
                SetOnline(false);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private void SetOnline(bool online)
    {
        if (IsOnline == online)
        {
            return;
        }

        IsOnline = online;
        if (!online)
        {
            ResetActivity();
        }

        ConnectionChanged?.Invoke();
    }

    private async Task WaitForStreamRetryAsync(CancellationToken cancellationToken)
    {
        // A healthy Controller can still close a stream. Throttle retries without disabling the UI.
        var delay = Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        await Task.WhenAll(CheckConnectionAsync().WaitAsync(cancellationToken), delay);
    }

    internal event Action<StreamMessage>? MessageReceived;

    internal event Action? ActivityChanged;

    internal bool IsTyping(string threadId) => activities.GetValueOrDefault(threadId)?.Current == Activity.Answering;

    internal bool IsCompacting(string threadId) => activities.GetValueOrDefault(threadId)?.Current == Activity.Compacting;

    internal void StartMessageSubscription() => subscription ??= Task.WhenAll(
        ReceiveEventsAsync(links => links.Events, ControllerJsonContext.Default.StreamMessage, NotifyMessageReceived, subscriptionCancellation.Token),
        ReceiveEventsAsync(links => links.OperationalEvents, ControllerJsonContext.Default.OperationalEvent, OnOperationalEvent, subscriptionCancellation.Token));

    private enum Activity { None, Answering, Compacting }

    private sealed class ThreadActivity
    {
        private readonly Dictionary<string, long> userMessageNumbers = new();
        private readonly List<string> unmatchedReplies = new();
        private string? answerTarget;
        // A negative balance means breaks arrived before their starts on the other stream.
        private int compactionBalance;

        public Activity Current { get; private set; }

        public void StartAnswer(string target)
        {
            answerTarget = target;
            Current = Activity.Answering;
            CheckReply();
        }

        public void FailAnswer(string target)
        {
            if (answerTarget == target)
            {
                answerTarget = null;
                Current = Activity.None;
            }
        }

        public void StartCompaction()
        {
            answerTarget = null;
            Current = ++compactionBalance > 0 ? Activity.Compacting : Activity.None;
        }

        public void FinishCompaction()
        {
            compactionBalance--;
            if (compactionBalance == 0 && Current == Activity.Compacting)
            {
                Current = Activity.None;
            }
        }

        public void ObserveUserMessage(string id, long number)
        {
            userMessageNumbers[id] = number;
            CheckReply();
        }

        public void ObserveReply(string target)
        {
            unmatchedReplies.Add(target);
            CheckReply();
        }

        private void CheckReply()
        {
            if (answerTarget is null || unmatchedReplies.Count == 0)
            {
                return;
            }

            // Compare the two user messages, never the number of the assistant reply.
            var match = unmatchedReplies.IndexOf(answerTarget);
            if (match < 0 && userMessageNumbers.TryGetValue(answerTarget, out var pending))
            {
                unmatchedReplies.RemoveAll(id => userMessageNumbers.TryGetValue(id, out var number) && number < pending);
                match = unmatchedReplies.FindIndex(id => userMessageNumbers.TryGetValue(id, out var number) && number >= pending);
            }

            if (match < 0)
            {
                return;
            }

            // Replies are ordered within the message stream. Keep later replies for later starts.
            unmatchedReplies.RemoveRange(0, match + 1);
            if (userMessageNumbers.TryGetValue(answerTarget, out var through))
            {
                foreach (var entry in userMessageNumbers)
                {
                    if (entry.Value <= through)
                    {
                        userMessageNumbers.Remove(entry.Key);
                    }
                }
            }

            answerTarget = null;
            Current = Activity.None;
        }
    }

    private ThreadActivity GetActivity(string threadId)
    {
        if (!activities.TryGetValue(threadId, out var activity))
        {
            activity = new ThreadActivity();
            activities.Add(threadId, activity);
        }

        return activity;
    }

    private void OnOperationalEvent(OperationalEvent item)
    {
        var activity = GetActivity(item.Event.ThreadId);
        var previous = activity.Current;
        switch (item.EventType)
        {
            case "AnswerStarted" when item.Event.RepliedToMessageId is { } target:
                activity.StartAnswer(target);
                break;
            case "AnswerFailed" when item.Event.RepliedToMessageId is { } failedTarget:
                activity.FailAnswer(failedTarget);
                break;
            case "CompactionStarted":
                activity.StartCompaction();
                break;
            case "CompactionFailed":
                activity.FinishCompaction();
                break;
        }

        if (previous != activity.Current)
        {
            ActivityChanged?.Invoke();
        }
    }

    private void ResetActivity()
    {
        var changed = activities.Values.Any(activity => activity.Current != Activity.None);
        activities.Clear();
        if (changed)
        {
            ActivityChanged?.Invoke();
        }
    }

    internal IDisposable SubscribeThreadEvents(Uri eventsHref, Action<StreamMessage> onMessage)
    {
        var cancellation = new CancellationTokenSource();
        _ = ReceiveThreadMessagesAsync(eventsHref, onMessage, cancellation);
        return new EventSubscription(cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        await subscriptionCancellation.CancelAsync();
        if (subscription is not null)
        {
            await subscription;
        }

        if (recovery is not null)
        {
            await recovery;
        }

        subscriptionCancellation.Dispose();
    }

    private async Task ReceiveEventsAsync<T>(
        Func<ServiceDiscoveryLinks, ControllerLink?> getLink,
        JsonTypeInfo<T> typeInfo,
        Action<T> onEvent,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var discovery = await GetJsonAsync(options.ControllerUrl, ControllerJsonContext.Default.ServiceDiscoveryResponse, cancellationToken);
                if (discovery.Links is null || getLink(discovery.Links)?.Href is not { } eventsHref)
                {
                    throw new JsonException($"Service discovery did not include a link for {typeof(T).Name}.");
                }

                await foreach (var item in ReadEventsAsync(eventsHref, typeInfo, cancellationToken))
                {
                    onEvent(item);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or OperationCanceledException)
            {
                logger.LogWarning(exception, "The Controller {EventType} stream was interrupted.", typeof(T).Name);
            }

            try
            {
                await WaitForStreamRetryAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task ReceiveThreadMessagesAsync(
        Uri eventsHref,
        Action<StreamMessage> onMessage,
        CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
        var nextEventsHref = eventsHref;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await foreach (var message in ReadEventsAsync(nextEventsHref, ControllerJsonContext.Default.StreamMessage, cancellationToken))
                    {
                        nextEventsHref = message.Links.Events.Href;

                        try
                        {
                            onMessage(message);
                        }
                        catch (Exception exception)
                        {
                            logger.LogWarning(exception, "A Controller thread message subscriber failed.");
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or OperationCanceledException)
                {
                    logger.LogWarning(exception, "The Controller thread message stream was interrupted.");
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                await WaitForStreamRetryAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The Controller thread message subscription failed.");
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private async IAsyncEnumerable<T> ReadEventsAsync<T>(
        Uri eventsHref,
        JsonTypeInfo<T> typeInfo,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, eventsHref);
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.SetBrowserResponseStreamingEnabled(true);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            throw new HttpRequestException("The Controller event stream did not return text/event-stream.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(cancellationToken))
        {
            yield return JsonSerializer.Deserialize(item.Data, typeInfo)
                ?? throw new JsonException("The Controller event stream returned an empty event.");
        }
    }

    private void NotifyMessageReceived(StreamMessage message)
    {
        Cache.Append(message.ThreadId, message.ToResponse());
        var activity = GetActivity(message.ThreadId);
        var previous = activity.Current;
        switch (message.EventType)
        {
            case "UserMessageAdded":
            case "UserMessageCopied":
                activity.ObserveUserMessage(message.MessageId, message.MessageNumber);
                break;
            case "AssistantMessageAdded" when message.RepliedToMessageId is { } target:
                activity.ObserveReply(target);
                break;
            case "BreakMessageAdded":
                activity.FinishCompaction();
                break;
        }

        if (previous != activity.Current)
        {
            ActivityChanged?.Invoke();
        }

        if (MessageReceived is not { } subscribers)
        {
            return;
        }

        foreach (Action<StreamMessage> subscriber in subscribers.GetInvocationList())
        {
            try
            {
                subscriber(message);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "A Controller message subscriber failed.");
            }
        }
    }

    internal async Task<ThreadListResult> ListThreads(CancellationToken cancellationToken)
    {
        var discovery = await GetJsonAsync(options.ControllerUrl, ControllerJsonContext.Default.ServiceDiscoveryResponse, cancellationToken);
        if (discovery.Links?.Threads?.Href is not { } threadsHref)
        {
            throw new JsonException($"The Controller service discovery response from '{options.ControllerUrl}' did not include a threads link.");
        }

        var threadList = await GetJsonAsync(threadsHref, ControllerJsonContext.Default.ThreadListResponse, cancellationToken);
        var items = await Task.WhenAll(threadList.Embedded.Threads.Select(thread => LoadThread(thread, cancellationToken)));
        return new ([.. items.OfType<ThreadListItem>()], threadList.Links.Self.Href);
    }

    internal async Task<ThreadListItem?> GetThreadAsync(Uri href, CancellationToken cancellationToken) =>
        await LoadThread(await GetJsonAsync(href, ControllerJsonContext.Default.ThreadResponse, cancellationToken), cancellationToken);

    internal async Task DeleteThreadAsync(Uri selfHref, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, selfHref);
        using var response = await SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    internal async Task<MessagePageResult> GetMessagePageAsync(Uri pageHref, CancellationToken cancellationToken)
    {
        var page = await GetMessages(pageHref, cancellationToken);
        return new MessagePageResult(
            [.. page.Embedded.Messages.OrderBy(message => message.MessageNumber)],
            page.Links.Prev?.Href);
    }

    internal async Task<bool> IsIncomingAsync(string messageId)
    {
        // Either SSE stream can deliver the message before its POST returns the ID.
        if (pendingSends.Count > 0)
        {
            await Task.WhenAll(pendingSends);
        }

        return !sentMessageIds.Contains(messageId);
    }

    internal async Task<string> CreateThreadAsync(Uri submitHref, string content, CancellationToken cancellationToken)
    {
        var result = await PostMessageAsync(submitHref, content, ControllerJsonContext.Default.CreateThreadResponse, cancellationToken);
        return RequireThreadId(result.ThreadId);
    }

    private static string RequireThreadId(string threadId) =>
        string.IsNullOrWhiteSpace(threadId) ? throw new JsonException("The Controller returned no thread ID.") : threadId;

    internal async Task<string> SendMessageAsync(Uri submitHref, string content, CancellationToken cancellationToken)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingSends.Add(completed.Task);
        try
        {
            var result = await PostMessageAsync(submitHref, content, ControllerJsonContext.Default.SendMessageResponse, cancellationToken);
            var threadId = RequireThreadId(result.ThreadId);
            if (string.IsNullOrWhiteSpace(result.MessageId))
            {
                throw new JsonException("The Controller returned no message ID.");
            }

            sentMessageIds.Add(result.MessageId);
            return threadId;
        }
        finally
        {
            pendingSends.Remove(completed.Task);
            completed.SetResult();
        }
    }

    private async Task<T> PostMessageAsync<T>(Uri submitHref, string content, JsonTypeInfo<T> responseType, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, submitHref)
        {
            Content = JsonContent.Create(new CreateMessageRequest(content), ControllerJsonContext.Default.CreateMessageRequest)
        };

        using var response = await SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadBodyAsync(response.Content, cancellationToken);
            if (response.StatusCode == HttpStatusCode.UnprocessableEntity && GetMessageLimit(body) is int limit)
            {
                throw new MessageTooLongException(limit);
            }

            body = Snippet(body);
            var bodyDetail = string.IsNullOrWhiteSpace(body) ? string.Empty : $" Response: {body}";
            throw new HttpRequestException(
                $"Request to '{submitHref}' failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).{bodyDetail}",
                null,
                response.StatusCode);
        }

        return await response.Content.ReadFromJsonAsync(responseType, cancellationToken)
            ?? throw new JsonException("The Controller returned an empty JSON response.");
    }

    internal static string FormatError(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message) &&
                (messages.Count == 0 || !messages[^1].Contains(current.Message, StringComparison.Ordinal)))
            {
                messages.Add(current.Message);
            }
        }

        return messages.Count > 0
            ? string.Join(" — ", messages)
            : exception.GetType().Name;
    }

    private async Task<ThreadListItem?> LoadThread(ThreadResponse thread, CancellationToken cancellationToken)
    {
        var page = await GetMessages(thread.Links.Messages.Href, cancellationToken);
        if (page.Embedded.Messages.Length == 0)
        {
            return null;
        }

        var activity = GetActivity(thread.ThreadId);
        var previous = activity.Current;
        foreach (var message in page.Embedded.Messages)
        {
            if (message.EventType is "UserMessageAdded" or "UserMessageCopied")
            {
                activity.ObserveUserMessage(message.MessageId, message.MessageNumber);
            }
        }

        if (previous != activity.Current)
        {
            ActivityChanged?.Invoke();
        }

        if (!string.IsNullOrWhiteSpace(thread.Title))
        {
            return new ThreadListItem(thread.ThreadId, thread.Title, thread.CreatedOn, thread.ModifiedOn, thread.Links.Self.Href, thread.Links.Messages.Href);
        }

        if (page.Links.Prev is not null)
        {
            page = await GetMessages(page.Links.First.Href, cancellationToken);
        }

        var content = page.Embedded.Messages.FirstOrDefault()?.Content;
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var title = GetThreadTitle(content);
        return new ThreadListItem(thread.ThreadId, title, thread.CreatedOn, thread.ModifiedOn, thread.Links.Self.Href, thread.Links.Messages.Href);
    }

    private static string GetThreadTitle(string content)
    {
        const int maxLength = 100;
        var characters = StringInfo.GetTextElementEnumerator(content);
        for (var i = 0; i < maxLength; i++)
        {
            if (!characters.MoveNext())
            {
                return content;
            }
        }

        return characters.MoveNext() ? content[..characters.ElementIndex] + "…" : content;
    }

    private Task<MessagePageResponse> GetMessages(Uri href, CancellationToken cancellationToken) =>
        GetJsonAsync(href, ControllerJsonContext.Default.MessagePageResponse, cancellationToken);

    private async Task<T> GetJsonAsync<T>(Uri targetUri, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, targetUri);
        using var response = await SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = Snippet(await ReadBodyAsync(response.Content, cancellationToken));
            var bodyDetail = string.IsNullOrWhiteSpace(body) ? string.Empty : $" Response: {body}";
            throw new HttpRequestException(
                $"Request to '{targetUri}' failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).{bodyDetail}",
                null,
                response.StatusCode);
        }

        try
        {
            return await response.Content.ReadFromJsonAsync(jsonTypeInfo, cancellationToken)
                ?? throw new JsonException($"The Controller returned an empty JSON response from '{targetUri}'.");
        }
        catch (JsonException ex)
        {
            throw new JsonException($"Invalid JSON response from '{targetUri}': {ex.Message}", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            {
                _ = CheckConnectionAsync();
            }

            return response;
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !cancellationToken.IsCancellationRequested)
        {
            var statusCode = (ex as HttpRequestException)?.StatusCode;
            if (statusCode is null && IsOnline)
            {
                _ = CheckConnectionAsync();
            }

            throw new HttpRequestException($"Request to '{request.RequestUri}' failed: {ex.Message}", ex, statusCode);
        }
    }

    private sealed class EventSubscription(CancellationTokenSource cancellation) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The background subscription already completed and disposed its source.
            }
        }
    }

    private static int? GetMessageLimit(string body)
    {
        try
        {
            using var problem = JsonDocument.Parse(body);
            if (problem.RootElement.ValueKind == JsonValueKind.Object &&
                problem.RootElement.TryGetProperty("detail", out var detail) &&
                detail.ValueKind == JsonValueKind.String &&
                detail.GetString()?.Split('_') is ["content", "must", "not", "exceed", var value, "characters"] &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && limit > 0)
            {
                return limit;
            }
        }
        catch (JsonException)
        {
            // Keep the original HTTP error for non-JSON responses.
        }

        return null;
    }

    private static string Snippet(string body) => body.Length <= 500 ? body : body[..500] + "…";

    private static async Task<string> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            return (await content.ReadAsStringAsync(cancellationToken)).Trim();
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or InvalidOperationException) && !cancellationToken.IsCancellationRequested)
        {
            return string.Empty;
        }
    }
}

internal sealed class MessageTooLongException(int limit)
    : HttpRequestException($"Message exceeds {limit} characters.", null, HttpStatusCode.UnprocessableEntity)
{
    public int Limit { get; } = limit;
}

internal sealed record CreateThreadResponse(string ThreadId);
internal sealed record SendMessageResponse(string ThreadId, string MessageId);
internal sealed record CreateMessageRequest(string Content);
internal sealed record ThreadListResult(ThreadListItem[] Threads, Uri SelfHref);
internal sealed record MessagePageResult(MessageResponse[] Messages, Uri? PreviousHref);
public sealed record ThreadListItem(string Id, string Title, DateTimeOffset CreatedOn, DateTimeOffset ModifiedOn, Uri SelfHref, Uri MessagesHref);

internal sealed record ServiceDiscoveryResponse([property: JsonPropertyName("_links")] ServiceDiscoveryLinks? Links);
internal sealed record ServiceDiscoveryLinks(ControllerLink? Threads, ControllerLink? Events, ControllerLink? OperationalEvents);
internal sealed record OperationalEvent(string EventType, OperationalEventData Event);
internal sealed record OperationalEventData(string ThreadId, string? RepliedToMessageId);
internal sealed record StreamMessage(
    string MessageId,
    string ThreadId,
    long MessageNumber,
    string EventType,
    string Content,
    DateTimeOffset CreatedOn,
    string? Model,
    string? RepliedToMessageId,
    [property: JsonPropertyName("_links")] MessageLinks Links)
{
    internal MessageResponse ToResponse() =>
        new(MessageId, MessageNumber, EventType, Content, CreatedOn, Model, RepliedToMessageId, Links);
}
internal sealed record MessageLinks(ControllerLink Thread, ControllerLink Events);
internal sealed record ThreadListResponse(
    [property: JsonPropertyName("_embedded")] ThreadListEmbedded Embedded,
    [property: JsonPropertyName("_links")] ThreadListLinks Links);
internal sealed record ThreadListLinks(ControllerLink Self);
internal sealed record ThreadListEmbedded(ThreadResponse[] Threads);
internal sealed record ThreadResponse(
    string ThreadId,
    string? Title,
    DateTimeOffset CreatedOn,
    DateTimeOffset ModifiedOn,
    [property: JsonPropertyName("_links")] ThreadLinks Links);
internal sealed record ThreadLinks(ControllerLink Self, ControllerLink Messages);
internal sealed record MessagePageResponse(
    [property: JsonPropertyName("_embedded")] MessagePageEmbedded Embedded,
    [property: JsonPropertyName("_links")] MessagePageLinks Links);
internal sealed record MessagePageEmbedded(MessageResponse[] Messages);
internal sealed record MessageResponse(
    string MessageId,
    long MessageNumber,
    string EventType,
    string Content,
    DateTimeOffset CreatedOn,
    string? Model,
    string? RepliedToMessageId,
    [property: JsonPropertyName("_links")] MessageLinks Links);
internal sealed record MessagePageLinks(ControllerLink First, ControllerLink? Prev);
internal sealed record ControllerLink(Uri Href);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(CreateMessageRequest))]
[JsonSerializable(typeof(CreateThreadResponse))]
[JsonSerializable(typeof(SendMessageResponse))]
[JsonSerializable(typeof(ServiceDiscoveryResponse))]
[JsonSerializable(typeof(ThreadListResponse))]
[JsonSerializable(typeof(ThreadResponse))]
[JsonSerializable(typeof(StreamMessage))]
[JsonSerializable(typeof(OperationalEvent))]
[JsonSerializable(typeof(MessagePageResponse))]
internal sealed partial class ControllerJsonContext : JsonSerializerContext
{
}
