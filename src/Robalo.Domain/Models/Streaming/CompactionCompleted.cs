namespace Robalo.Domain.Models.Streaming;

public sealed record CompactionCompleted(
    Guid EventId,
    string ThreadId,
    string LastMessageId,
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, ThreadId, CreatedOn);