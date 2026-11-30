
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Domain.Clients;
using Robalo.Domain.Models;

namespace Robalo.Domain.Services;

public sealed class CompactThreadService : ICompactThreadService
{
    readonly ILogger _logger;
    readonly ILlmClient _llmClient;

    public CompactThreadService(ILogger logger, ILlmClient llmClient)
    {
        _logger = logger.ForContext(GetType());
        _llmClient = llmClient;
    }

    public async Task<CompactionResult> CompactAndRefreshThread(Thread thread, CancellationToken cancellationToken)
    {
        if (!thread.PersistedVersion.HasValue || thread.PersistedVersion != thread.PendingVersion)
        {
            throw new InvalidOperationException("Thread must not have pending events");
        }

        var model = "test";
        var maxContextSize = 32_000;

        var contextSize = CalculateContextSize(thread.Context, model);
        if (contextSize < maxContextSize)
        {
            return new NoCompactionNecessary();
        }

        

        return new CompactionSucceeded();


    }

    private static int CalculateContextSize(IReadOnlyList<ContextMessage> context, string model)
    {
        var index = context.ToList().FindLastIndex(c => c.PromptTokens.HasValue && c.Model == model);
        int contextSize = 0;
        if (index != -1 && context[index].Model == model && context[index].PromptTokens is Some<int> promptTokens)
        {
            contextSize = promptTokens;
        }
        else
        {
            index = 0;
        }

        for (var i = index; i < context.Count; i++)
        {
            var message = context[i];
            if (message.Model == model && message.Tokens is Some<int> tokens)
            {
                contextSize += tokens;
            }
            else
            {
                contextSize += (message.Content.Length + 3) / 4;
            }
        }

        return contextSize;
    }
}