namespace Robalo.Domain.Models.Streaming;

public sealed record AnswerFailed(
    Guid EventId, 
    ThreadIdentifier ThreadId, 
    MessageIdentifier RepliedToMessageId, 
    DateTimeOffset CreatedOn)
    : OperationalEvent(EventId, CreatedOn);