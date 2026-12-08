namespace Robalo.Domain.Models.Streaming;

public sealed record CompactionStarted(
    Guid EventId, 
    ThreadIdentifier ThreadId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, CreatedOn);