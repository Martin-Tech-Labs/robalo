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

        // Special case, when a context starts with an AssistantMEssage with PromptTokens, but there's no prompt before, so we need to ignore PromptTokens.
        // This should not happen in Production generally.

        if (lastAssistantMessageForModelIndex == 0)
        {
            _logger.Warning("Context starts with an assistant message and non-zero PromptTokens, which is unexpected");
            lastAssistantMessageForModelIndex = -1;
        }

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

    private static double GetTokenEstimate(int length) => length / _charactersPerToken;

    public double GetTokenEstimate(string model, ContextMessage message) =>
       _extraTokensPerMessage + (message.Model == model && message.Tokens is Some<int> tokens ? tokens : GetTokenEstimate(message.Content.Length));
}