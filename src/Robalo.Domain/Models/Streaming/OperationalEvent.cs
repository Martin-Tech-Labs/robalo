namespace Robalo.Domain.Models.Streaming;

public closed record OperationalEvent(Guid EventId, DateTimeOffset CreatedOn);