using Microsoft.AspNetCore.Http.Extensions;
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Controller.Api.Hypermedia.Resources;
using Robalo.Domain.Models;

namespace Robalo.Controller.Api.Hypermedia;

public static class Extensions
{
    public static Link AsLink(this Uri uri) => new(Href: uri, Templated: false);
    public static Link LinkToPath(this HttpContext context, string path)
    {
        var baseUri = new Uri(UriHelper.BuildAbsolute(
            scheme: context.Request.Scheme,
            host: context.Request.Host,
            pathBase: context.Request.PathBase,
            path: "/"));

        return new Uri(baseUri, path.TrimStart('/')).AsLink();
    }

    public static Link LinkToThreads(this IHttpContextAccessor accessor)
         => accessor.HttpContext!.LinkToPath($"/threads");

    public static Link LinkToConfiguration(this IHttpContextAccessor accessor)
         => accessor.HttpContext!.LinkToPath($"/configuration");

    public static Link LinkToApp(this IHttpContextAccessor accessor)
         => accessor.HttpContext!.LinkToPath($"/app/");

    public static Link LinkToThreadId(this IHttpContextAccessor accessor, string threadId)
        => accessor.HttpContext!.LinkToPath($"/threads/{threadId}");

    public static Link LinkToMessage(
        this IHttpContextAccessor accessor,
        MessageIdentifier messageId)
            => accessor.HttpContext!.LinkToPath($"/messages/{messageId}");

    public static Link LinkToMessages(
        this IHttpContextAccessor accessor,
        ThreadIdentifier threadId)
            => accessor.HttpContext!.LinkToPath($"/threads/{threadId}/messages");

    public static Link LinkToCursor(
        this IHttpContextAccessor accessor,
        ThreadIdentifier threadId,
        Cursor cursor)
            => accessor.HttpContext!.LinkToPath($"/threads/{threadId}/messages/query/{cursor}");


    public static Link LinkToEventsWithThreadId(
        this IHttpContextAccessor accessor,
        ThreadIdentifier threadId)
            => accessor.HttpContext!.LinkToPath($"/events?thread={threadId}");

    public static Link LinkToEventsWithThreadIdAndCheckpoint(
        this IHttpContextAccessor accessor,
        ThreadIdentifier threadId,
        int checkpoint)
            => accessor.HttpContext!.LinkToPath($"/events?thread={threadId}&checkpoint={checkpoint}");

    public static Link LinkToEvents(this IHttpContextAccessor accessor)
            => accessor.HttpContext!.LinkToPath($"/events");

    public static Link LinkToOperationalEvents(this IHttpContextAccessor accessor)
            => accessor.HttpContext!.LinkToPath($"/operational-events");


    public static Link LinkToServiceDiscovery(this IHttpContextAccessor accessor)
        => accessor.HttpContext!.LinkToPath($"");

    public static MessageResource GetMessageResource(
        this IHttpContextAccessor httpContextAccessor,
        Message message) => new(
            MessageId: message.MessageId,
            Content: message.Content,
            CreatedOn: message.CreatedOn,
            EventType: message.EventType,
            ThreadId: message.ThreadId,
            MessageNumber: message.Number,
            RepliedToMessageId: message.RepliedToMessageId switch { Some<MessageIdentifier> m => m.Value.IdString, _ => null },
            PromptTokens: message.PromptTokens.ToNullable(),
            Tokens: message.Tokens.ToNullable(),
            Model: message.Model.ToNullable(),
            Links: new MessageLinks(
                Self: httpContextAccessor.LinkToMessage(message.MessageId),
                Thread: httpContextAccessor.LinkToThreadId(message.ThreadId),
                Events: httpContextAccessor.LinkToEventsWithThreadIdAndCheckpoint(message.ThreadId, message.Number),
                RepliedTo: message.RepliedToMessageId switch
                {
                    Some<MessageIdentifier> messageId => httpContextAccessor.LinkToMessage(messageId),
                    _ => null
                }));
}