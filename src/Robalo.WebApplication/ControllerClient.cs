using System.Text.Json;
using System.Text.Json.Serialization;

namespace Robalo.WebApplication;

public sealed class ControllerClient(HttpClient httpClient, ControllerOptions options)
{
    internal async Task<ThreadListItem[]> ListThreads()
    {
        var discovery = await GetJsonAsync(options.ControllerUrl, ControllerJsonContext.Default.ServiceDiscoveryResponse);
        if (discovery.Links?.Threads?.Href is not { } threadsHref)
        {
            throw new JsonException($"The Controller service discovery response from '{options.ControllerUrl}' did not include a threads link.");
        }

        var threadList = await GetJsonAsync(threadsHref, ControllerJsonContext.Default.ThreadListResponse);
        var items = await Task.WhenAll(threadList.Embedded.Threads.Select(LoadThread));
        return items.OfType<ThreadListItem>().ToArray();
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

    private async Task<ThreadListItem?> LoadThread(ThreadResponse thread)
    {
        var page = await GetMessages(thread.Links.Messages.Href);
        if (page.Embedded.Messages.Length == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(thread.Title))
        {
            return new ThreadListItem(thread.ThreadId, thread.Title, thread.CreatedOn, thread.ModifiedOn);
        }

        if (page.Links.Prev is not null)
        {
            page = await GetMessages(page.Links.First.Href);
        }

        var title = page.Embedded.Messages.FirstOrDefault()?.Content;
        return string.IsNullOrWhiteSpace(title)
            ? null
            : new ThreadListItem(thread.ThreadId, title, thread.CreatedOn, thread.ModifiedOn);
    }

    private Task<MessagePageResponse> GetMessages(Uri href) =>
        GetJsonAsync(href, ControllerJsonContext.Default.MessagePageResponse);

    private async Task<T> GetJsonAsync<T>(Uri targetUri, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> jsonTypeInfo)
    {
        using var response = await SendGetAsync(targetUri);
        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadBodySnippetAsync(response.Content);
            var bodyDetail = string.IsNullOrWhiteSpace(body) ? string.Empty : $" Response: {body}";
            throw new HttpRequestException(
                $"Request to '{targetUri}' failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).{bodyDetail}",
                null,
                response.StatusCode);
        }

        try
        {
            return await response.Content.ReadFromJsonAsync(jsonTypeInfo)
                ?? throw new JsonException($"The Controller returned an empty JSON response from '{targetUri}'.");
        }
        catch (JsonException ex)
        {
            throw new JsonException($"Invalid JSON response from '{targetUri}': {ex.Message}", ex);
        }
    }

    private async Task<HttpResponseMessage> SendGetAsync(Uri targetUri)
    {
        try
        {
            return await httpClient.GetAsync(targetUri);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            var statusCode = (ex as HttpRequestException)?.StatusCode;
            throw new HttpRequestException($"Request to '{targetUri}' failed: {ex.Message}", ex, statusCode);
        }
    }

    private static async Task<string> ReadBodySnippetAsync(HttpContent content)
    {
        try
        {
            var body = (await content.ReadAsStringAsync()).Trim();
            const int maxLength = 500;
            return body.Length <= maxLength ? body : body[..maxLength] + "…";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return string.Empty;
        }
    }
}

internal sealed record ThreadListItem(string Id, string Title, DateTimeOffset CreatedOn, DateTimeOffset ModifiedOn);

internal sealed record ServiceDiscoveryResponse([property: JsonPropertyName("_links")] ServiceDiscoveryLinks? Links);
internal sealed record ServiceDiscoveryLinks(ControllerLink? Threads);
internal sealed record ThreadListResponse([property: JsonPropertyName("_embedded")] ThreadListEmbedded Embedded);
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
internal sealed record MessageResponse(string Content);
internal sealed record MessagePageLinks(ControllerLink First, ControllerLink? Prev);
internal sealed record ControllerLink(Uri Href);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ServiceDiscoveryResponse))]
[JsonSerializable(typeof(ThreadListResponse))]
[JsonSerializable(typeof(MessagePageResponse))]
internal sealed partial class ControllerJsonContext : JsonSerializerContext
{
}
