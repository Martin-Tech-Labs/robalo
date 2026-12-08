namespace Robalo.Domain.Models.Streaming;

public sealed record AnswerStarted(
    Guid EventId, 
    ThreadIdentifier ThreadId, 
    MessageIdentifier RepliedToMessageId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, CreatedOn);