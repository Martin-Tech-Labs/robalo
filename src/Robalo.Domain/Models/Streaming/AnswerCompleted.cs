namespace Robalo.Domain.Models.Streaming;

public sealed record AnswerCompleted(
    Guid EventId,
    string ThreadId,
    string RepliedToMessageId,
    string MessageId,
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, ThreadId, CreatedOn);