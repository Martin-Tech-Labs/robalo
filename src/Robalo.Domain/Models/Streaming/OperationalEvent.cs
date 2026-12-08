namespace Robalo.Domain.Models.Streaming;

public closed record OperationalEvent(
    Guid EventId,
    string? ThreadId,
    DateTimeOffset CreatedOn);