namespace Robalo.Domain.Models;

public record ThreadInfo(
    ThreadIdentifier Id, 
    string? Title, 
    DateTimeOffset CreatedOn, 
    DateTimeOffset ModifiedOn,
    int Version);