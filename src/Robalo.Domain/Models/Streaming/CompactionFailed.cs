namespace Robalo.Domain.Models.Streaming;

public sealed record CompactionFailed(
    Guid EventId, 
    ThreadIdentifier threadId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, CreatedOn);