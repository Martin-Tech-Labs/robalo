using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Robalo.WebApplication;

public sealed class ControllerClient(HttpClient httpClient)
{
    internal async Task<ThreadListItem[]> ListThreads()
    {
        var discovery = await httpClient.GetFromJsonAsync(httpClient.BaseAddress, ControllerJsonContext.Default.ServiceDiscoveryResponse);
        var threadsHref = discovery?.Links?.Threads?.Href;
        if (string.IsNullOrWhiteSpace(threadsHref))
        {
            throw new JsonException("The Controller service discovery response did not include a threads link.");
        }

        var threadList = await httpClient.GetFromJsonAsync(threadsHref, ControllerJsonContext.Default.ThreadListResponse)
            ?? throw new JsonException("The Controller returned no thread list.");
        var items = await Task.WhenAll(threadList.Embedded.Threads.Select(LoadThread));
        return items.OfType<ThreadListItem>().ToArray();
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

    private async Task<MessagePageResponse> GetMessages(string href) =>
        await httpClient.GetFromJsonAsync(href, ControllerJsonContext.Default.MessagePageResponse)
        ?? throw new JsonException("The Controller returned no message page.");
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
internal sealed record ControllerLink(string Href);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ServiceDiscoveryResponse))]
[JsonSerializable(typeof(ThreadListResponse))]
[JsonSerializable(typeof(MessagePageResponse))]
internal sealed partial class ControllerJsonContext : JsonSerializerContext
{
}
