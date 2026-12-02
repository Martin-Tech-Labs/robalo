
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Common.Services;
using Robalo.Domain.Clients;
using Robalo.Domain.Clients.Models;
using Robalo.Domain.Configuration;
using Robalo.Domain.Models;
using Robalo.Domain.Repositories;
using Robalo.Domain.Synchronization;

namespace Robalo.Domain.Services;

public sealed class CompactThreadService : ICompactThreadService
{
    readonly ILogger _logger;
    readonly ILlmClient _llmClient;
    readonly ITokenCounter _tokenCounter;
    readonly IOptionsMonitor<LlmOptions> _options;
    readonly IThreadSynchronizer _synchronizer;
    readonly IThreadRepository _repository;
    readonly IDateTimeOffsetProvider _dateTimeOffsetProvider;

    const double _maxContextSizePercentage = .6;
    const double _targetContextSizePercentage = .1;
    const double _minContextSizeForCompactionPercentage = .3;
    const double _recentMessagesTokensPercentage = .05;
    const double _recentMessagesMaxTokens = double.PositiveInfinity;

    static readonly CompositeFormat _compactionPrompt = CompositeFormat.Parse(
    """
    Summarize this conversation so another assistant can pick up where it left off. Preserve the goals and constraints, decisions and their reasons, completed work and outcomes, and unresolved requests. Keep exact names, ids, paths, and error messages when they matter. Fold any previous summary into one up-to-date account. Return only the summary. Keep the summary to about {0} tokens.
    """);

    public CompactThreadService(
        ILogger logger,
        IOptionsMonitor<LlmOptions> options,
        ILlmClient llmClient,
        ITokenCounter tokenCounter,
        IThreadSynchronizer sychronizer,
        IThreadRepository repository,
        IDateTimeOffsetProvider dateTimeOffsetProvider)
    {
        _logger = logger.ForContext(GetType());
        _llmClient = llmClient;
        _tokenCounter = tokenCounter;
        _options = options;
        _synchronizer = sychronizer;
        _repository = repository;
        _dateTimeOffsetProvider = dateTimeOffsetProvider;
    }

    public async Task<CompactionResult> CompactThread(Thread thread, CompactionMode compactionMode, CancellationToken cancellationToken)
    {
        var modelName = _options.CurrentValue.Model!;
        var modelContextSize = _options.CurrentValue.ContextSize;

        if (!thread.PersistedVersion.HasValue || thread.PersistedVersion != thread.PendingVersion)
        {
            throw new InvalidOperationException("Thread must not have pending events");
        }

        var contextSize = _tokenCounter.GetContextSize(modelName, thread.Context);
        if (contextSize < _maxContextSizePercentage * modelContextSize && compactionMode == CompactionMode.Normal)
        {
            return CompactionResult.Skipped;
        }

        if (contextSize < _minContextSizeForCompactionPercentage * modelContextSize && compactionMode == CompactionMode.Preemptive)
        {
            return CompactionResult.Skipped;
        }

        List<ContextMessage> recentMessages = new();
        double recentTokens = 0;
        var maxRecentTokens = Math.Min(_recentMessagesTokensPercentage * modelContextSize, _recentMessagesMaxTokens);
        var lastMessageIndex = thread.Context.Count - 1;
        for (lastMessageIndex = thread.Context.Count - 1; lastMessageIndex >= 0; lastMessageIndex--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tokens = _tokenCounter.GetTokenEstimate(modelName, thread.Context[lastMessageIndex]);
            if (recentTokens + tokens > maxRecentTokens)
            {
                break;
            }
            recentMessages.Insert(0, thread.Context[lastMessageIndex]);
            recentTokens += tokens;
        }

        if (lastMessageIndex == -1)
        {
            _logger.Warning("Compaction would result in all context messages being copied to the new segment (recent messages = all messages), which defeats the purpose of context reduction. Compaction skipped.");
            return CompactionResult.Skipped;
        }

        var targetSize = _targetContextSizePercentage * modelContextSize;
        var summaryMaxTokens = targetSize - recentTokens;

        var summaryMessages = thread.Context.ToList()[..(lastMessageIndex + 1)];
        var summaryMessagesTokens = _tokenCounter.GetContextSize(modelName, summaryMessages);

        if (summaryMessagesTokens <= summaryMaxTokens)
        {
            _logger.Warning("Compaction would result in all context messages being copied to the new segment (messages to summarize <= summary max tokens), which defeats the purpose of context reduction. Compaction skipped.");
            return CompactionResult.Skipped;
        }

        var summaryInstruction = string.Format(CultureInfo.InvariantCulture, _compactionPrompt, (int)Math.Ceiling(summaryMaxTokens * .8));
        var summaryPrompt = new ThreadMessage(summaryInstruction, MessageRole.System);

        var messages = thread.Context.ToList()[..(lastMessageIndex + 1)].Select(ThreadMessage.FromContextMessage).ToList();
        messages.Insert(0, summaryPrompt);

        var llmResponse = await _llmClient.GetResponse(new LlmRequest(messages.ToArray()) with { TokenLimit = (int)Math.Floor(summaryMaxTokens) }, cancellationToken);

        if (llmResponse is not LlmResponse response)
        {
            _logger.Error("LLM returned an error respone {Error}", llmResponse.Value);
            return CompactionResult.Failed;
        }

        if (response.Metadata.IsCutOff)
        {
            _logger.Error("LLM returned an incomplete (cut-off) response");
            return CompactionResult.Failed;
        }

        var versionBefore = thread.PersistedVersion.ValueOrFailure;
        var contextCountBefore = thread.Context.Count;

        using (await _synchronizer.Enter(thread.Id, cancellationToken))
        {
            var successOrNotFound = await _repository.RefreshThread(thread, cancellationToken);
            if (successOrNotFound is NotFound)
            {
                _logger.Warning("Thread {ThreadId} got deleted", thread.Id);
                return CompactionResult.Skipped;
            }

            if (thread.PersistedVersion.ValueOrFailure < versionBefore)
            {
                _logger.Error("Thread {ThreadId} got unexpected version after refresh: {OldVersion} -> {NewVersion}",
                    thread.Id, versionBefore, thread.PersistedVersion.ValueOrFailure);
                return CompactionResult.Failed;
            }

            if (thread.Context.Count < contextCountBefore)
            {
                _logger.Error("Thread {ThreadId} got less messages after refresh: {OldContext} -> {NewContext}",
                  thread.Id, contextCountBefore, thread.Context.Count);
                return CompactionResult.Failed;
            }

            thread.AddBreakMessage("End of segment", _dateTimeOffsetProvider.UtcNow);
            thread.AddSummaryMessage(
                response.Content,
                summaryMessages.Select(s => s.MessageId).ToArray(),
                response.Metadata.OutputTokens,
                response.Metadata.Model,
                _dateTimeOffsetProvider.UtcNow);

            recentMessages = [.. recentMessages, .. thread.ExtendedContext.ToList()[versionBefore..]];

            foreach (var message in recentMessages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                thread.AddCopyOfMessage(message, _dateTimeOffsetProvider.UtcNow);
            }

            var result = await _repository.SaveThread(thread, cancellationToken);
            if (result is not Updated)
            {
                _logger.Error("Repository returns unexpected response {Response} on saving thread {ThreadId}", result.Value, thread.Id);
                return CompactionResult.Failed;
            }
        }

        return CompactionResult.Succeeded;
    }
}