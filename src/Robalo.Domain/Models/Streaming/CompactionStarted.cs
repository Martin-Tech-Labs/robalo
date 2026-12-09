namespace Robalo.Domain.Models.Streaming;

public sealed record CompactionStarted(
    Guid EventId, 
    string ThreadId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, ThreadId, CreatedOn);