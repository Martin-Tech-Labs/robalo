using Robalo.Common.Models;

namespace Robalo.Domain.Clients.Models;


public sealed record LlmRequest(params ThreadMessage[] Messages)
{
    public Option<int> TokenLimit { get; init; } = None.Default;
}