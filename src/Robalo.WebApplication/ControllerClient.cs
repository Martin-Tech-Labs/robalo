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
    private readonly Dictionary<string, string?> pendingReplyTargets = new();
    private readonly HashSet<string> compactingThreads = new();
    private Task? subscription;

    internal event Action<StreamMessage>? MessageReceived;

    internal event Action? ActivityChanged;

    internal bool IsTyping(string threadId) => pendingReplyTargets.ContainsKey(threadId);

    internal bool IsCompacting(string threadId) => compactingThreads.Contains(threadId);

    internal void StartMessageSubscription() => subscription ??= Task.WhenAll(
        ReceiveEventsAsync(links => links.Events, ControllerJsonContext.Default.StreamMessage, NotifyMessageReceived, subscriptionCancellation.Token),
        ReceiveEventsAsync(links => links.OperationalEvents, ControllerJsonContext.Default.OperationalEvent, OnOperationalEvent, subscriptionCancellation.Token));

    private void OnOperationalEvent(OperationalEvent item)
    {
        if (item.EventType == "AnswerStarted")
        {
            var activityChanged = compactingThreads.Remove(item.Event.ThreadId);
            var wasTyping = pendingReplyTargets.ContainsKey(item.Event.ThreadId);
            pendingReplyTargets[item.Event.ThreadId] = item.Event.RepliedToMessageId;
            activityChanged |= !wasTyping;

            if (activityChanged)
            {
                ActivityChanged?.Invoke();
            }
        }
        else if (item.EventType == "AnswerFailed")
        {
            StopTyping(item.Event.ThreadId, item.Event.RepliedToMessageId);
        }
        else if (item.EventType == "CompactionStarted")
        {
            if (compactingThreads.Add(item.Event.ThreadId))
            {
                ActivityChanged?.Invoke();
            }
        }
        else if (item.EventType is "CompactionCompleted" or "CompactionFailed")
        {
            StopCompacting(item.Event.ThreadId);
        }
    }

    private void StopTyping(string threadId, string? repliedToMessageId)
    {
        if (!pendingReplyTargets.TryGetValue(threadId, out var pendingRepliedToMessageId) ||
            pendingRepliedToMessageId != repliedToMessageId)
        {
            return;
        }

        pendingReplyTargets.Remove(threadId);
        ActivityChanged?.Invoke();
    }

    private void StopCompacting(string threadId)
    {
        if (compactingThreads.Remove(threadId))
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
            finally
            {
                var changed = pendingReplyTargets.Count > 0 || compactingThreads.Count > 0;
                pendingReplyTargets.Clear();
                compactingThreads.Clear();

                if (changed)
                {
                    ActivityChanged?.Invoke();
                }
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
        if (message.EventType == "AssistantMessageAdded")
        {
            StopTyping(message.ThreadId, message.RepliedToMessageId);
        }
        else if (message.EventType == "BreakMessageAdded")
        {
            StopCompacting(message.ThreadId);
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

    internal async Task<MessagePageResult> GetMessagePageAsync(Uri pageHref, CancellationToken cancellationToken)
    {
        var page = await GetMessages(pageHref, cancellationToken);
        return new MessagePageResult(
            [.. page.Embedded.Messages.OrderBy(message => message.MessageNumber)],
            page.Links.Prev?.Href);
    }

    internal async Task<string> SendMessageAsync(Uri submitHref, string content, CancellationToken cancellationToken)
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

        var result = await response.Content.ReadFromJsonAsync(ControllerJsonContext.Default.SendMessageResponse, cancellationToken);
        if (string.IsNullOrWhiteSpace(result?.ThreadId))
        {
            throw new JsonException("The Controller returned no thread ID.");
        }

        return result.ThreadId;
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

        if (!string.IsNullOrWhiteSpace(thread.Title))
        {
            return new ThreadListItem(thread.ThreadId, thread.Title, thread.CreatedOn, thread.ModifiedOn, thread.Links.Messages.Href);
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
        return new ThreadListItem(thread.ThreadId, title, thread.CreatedOn, thread.ModifiedOn, thread.Links.Messages.Href);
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
        using var response = await SendGetAsync(targetUri, cancellationToken);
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

    private async Task<HttpResponseMessage> SendGetAsync(Uri targetUri, CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.GetAsync(targetUri, cancellationToken);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !cancellationToken.IsCancellationRequested)
        {
            var statusCode = (ex as HttpRequestException)?.StatusCode;
            throw new HttpRequestException($"Request to '{targetUri}' failed: {ex.Message}", ex, statusCode);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !cancellationToken.IsCancellationRequested)
        {
            var statusCode = (ex as HttpRequestException)?.StatusCode;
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

internal sealed record SendMessageResponse(string ThreadId);
internal sealed record CreateMessageRequest(string Content);
internal sealed record ThreadListResult(ThreadListItem[] Threads, Uri SelfHref);
internal sealed record MessagePageResult(MessageResponse[] Messages, Uri? PreviousHref);
public sealed record ThreadListItem(string Id, string Title, DateTimeOffset CreatedOn, DateTimeOffset ModifiedOn, Uri MessagesHref);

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
    [property: JsonPropertyName("_links")] MessageLinks Links);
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
internal sealed record ThreadLinks(ControllerLink Messages);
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
