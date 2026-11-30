using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Domain.Models;

namespace Robalo.Domain.Services;

public sealed class TokenCounter : ITokenCounter
{
    const double _charactersPerToken = 4;
    const double _extraTokensPerMessage = 3;
    
    readonly ILogger _logger;
    public TokenCounter(ILogger logger)
    {
        _logger = logger.ForContext(GetType());
    }

    public double GetContextSize(string model, IReadOnlyList<ContextMessage> messages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (messages.Count == 0)
        {
            return 0;
        }

        var lastAssistantMessageForModelIndex = messages.ToList().FindLastIndex(c => c.PromptTokens.HasValue && c.Model == model);

        double contextSize = 0;

        if (lastAssistantMessageForModelIndex != -1)
        {
            var assistantMessage = messages[lastAssistantMessageForModelIndex];
            // PromptTokens + Tokens
            contextSize = assistantMessage.PromptTokens.ValueOrFailure + GetTokenEstimate(model, assistantMessage);
        }

        for (var i = lastAssistantMessageForModelIndex + 1; i < messages.Count; i++)
        {
            contextSize += GetTokenEstimate(model, messages[i]);
        }

        return contextSize;
    }

    private static double GetTokenEstimate(int length) => _extraTokensPerMessage + length / _charactersPerToken;

    public double GetTokenEstimate(string model, ContextMessage message) =>
        message.Model == model && message.Tokens is Some<int> tokens ? tokens : GetTokenEstimate(message.Content.Length);
}