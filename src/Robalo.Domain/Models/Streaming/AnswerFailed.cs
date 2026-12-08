namespace Robalo.Domain.Models.Streaming;

public sealed record AnswerFailed(
    Guid EventId, 
    string ThreadId, 
    string RepliedToMessageId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, ThreadId, CreatedOn);