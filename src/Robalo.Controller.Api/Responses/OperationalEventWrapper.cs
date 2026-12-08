using Robalo.Domain.Models.Streaming;

namespace Robalo.Controller.Api.Responses;

public sealed record OperationalEventWrapper(string EventType, OperationalEvent Event)
{
    public static OperationalEventWrapper FromEvent(OperationalEvent Event) => new(Event.GetType().Name, Event);
}