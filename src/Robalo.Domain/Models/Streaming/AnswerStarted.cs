namespace Robalo.Domain.Models.Streaming;

public sealed record AnswerStarted(
    Guid EventId, 
    string ThreadId, 
    string RepliedToMessageId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, ThreadId, CreatedOn);