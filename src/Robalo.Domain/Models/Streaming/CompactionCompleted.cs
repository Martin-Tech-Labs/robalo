namespace Robalo.Domain.Models.Streaming;

public sealed record CompactionCompleted(
    Guid EventId,
    ThreadIdentifier ThreadId,
    MessageIdentifier LastMessageId,
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, CreatedOn);