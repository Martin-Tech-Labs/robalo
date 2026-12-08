namespace Robalo.Domain.Models.Streaming;

public sealed record AnswerCompleted(
    Guid EventId,
    ThreadIdentifier ThreadId,
    MessageIdentifier RepliedToMessageId,
    MessageIdentifier MessageId,
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, CreatedOn);