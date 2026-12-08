namespace Robalo.Domain.Models.Streaming;

public sealed record CompactionCompleted(
    Guid EventId,
    string ThreadId,
    MessageIdentifier LastMessageId,
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, ThreadId, CreatedOn);