namespace Robalo.Domain.Models.Streaming;

public sealed record CompactionFailed(
    Guid EventId, 
    string ThreadId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, ThreadId, CreatedOn);