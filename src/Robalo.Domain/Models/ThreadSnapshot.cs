namespace Robalo.Domain.Models;

public sealed record ThreadSnaphot(
    ThreadIdentifier Id,
    string? Title,
    DateTimeOffset CreatedOn,
    DateTimeOffset ModifiedOn,
    int Version,
    IReadOnlyList<ContextMessage> Context) : ThreadInfo(Id, Title, CreatedOn, ModifiedOn, Version)
{
}