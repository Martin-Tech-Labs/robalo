
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Common.Services;
using Robalo.Common.Streaming;
using Robalo.Domain.Clients;
using Robalo.Domain.Clients.Models;
using Robalo.Domain.Configuration;
using Robalo.Domain.Models;
using Robalo.Domain.Models.Streaming;
using Robalo.Domain.Repositories;
using Robalo.Domain.Synchronization;

namespace Robalo.Domain.Services;

#pragma warning disable CC019

public sealed class CompactionService : ICompactionService
{
    readonly ILogger _logger;
    readonly ILlmClient _llmClient;
    readonly ITokenCounter _tokenCounter;
    readonly IOptionsMonitor<LlmOptions> _options;
    readonly IThreadSynchronizer _synchronizer;
    readonly IThreadRepository _repository;
    readonly IDateTimeOffsetProvider _dateTimeOffsetProvider;
    readonly IStreamingBus<OperationalEvent> _streamingBus;

    const double _normalContextSizeThreshold = .6;
    const double _targetContextSizePercentage = .1;
    const double _minSummaryTokensPercentage = .05;
    const double _preemptiveContextSizeThreshold = .3;
    const double _recentMessagesTokensPercentage = .05;
    const int _minRecentMessagesCount = 4;
    const double _recentMessagesMaxTokens = double.PositiveInfinity;

    static readonly CompositeFormat _compactionPrompt = CompositeFormat.Parse(
    """
    Summarize this conversation above so another assistant can pick up where it left off. Preserve the goals and constraints, decisions and their reasons, completed work and outcomes, and unresolved requests. Keep exact names, ids, paths, and error messages when they matter. Fold any previous summary into one up-to-date account. Start your reply with "Goal" and keep to max {0} characters.
    """);

    public CompactionService(
        ILogger logger,
        IOptionsMonitor<LlmOptions> options,
        ILlmClient llmClient,
        ITokenCounter tokenCounter,
        IThreadSynchronizer sychronizer,
        IThreadRepository repository,
        IDateTimeOffsetProvider dateTimeOffsetProvider,
        IStreamingBus<OperationalEvent> streamingBus)
    {
        _logger = logger.ForContext(GetType());
        _llmClient = llmClient;
        _tokenCounter = tokenCounter;
        _options = options;
        _synchronizer = sychronizer;
        _repository = repository;
        _dateTimeOffsetProvider = dateTimeOffsetProvider;
        _streamingBus = streamingBus;
    }

    public async Task<CompactionResult> CompactThread(ThreadSnaphot threadSnapshot, CompactionMode compactionMode, CancellationToken cancellationToken)
    {
        var modelName = _options.CurrentValue.Model!;
        var modelContextSize = _options.CurrentValue.ContextSize;

        var contextSize = _tokenCounter.GetContextSize(modelName, threadSnapshot.Context);

        // Normal threshold: Context Window exceeds a normal percentage of configured model context size.
        // E.g. Context Window >= 70% of Model Context Size 
        if (contextSize < _normalContextSizeThreshold * modelContextSize && compactionMode == CompactionMode.Normal)
        {
            return CompactionResult.Skipped;
        }

        // Preemptive threshold: Context Window exceeds a preemptive percentage of configured model context size.
        // E.g. Context Window >= 30% of Model Context Size
        if (contextSize < _preemptiveContextSizeThreshold * modelContextSize && compactionMode == CompactionMode.Preemptive)
        {
            return CompactionResult.Skipped;
        }

        // Context Window should have more messages than it is configured to be copied "as is" to the new segment
        // E.g. 4 messages.
        if (threadSnapshot.Context.Count <= _minRecentMessagesCount)
        {
            return CompactionResult.Skipped;
        }

        await _streamingBus.Push(
            new CompactionStarted(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
        try
        {
            return await DoCompaction();
        }
        catch
        {
            try
            {
                await _streamingBus.Push(
                    new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
            }
            catch (Exception exc)
            {
                _logger.Error(exc, "Failed to stream {EventType} for thread {ThreadId}", nameof(Models.Streaming.CompactionFailed), threadSnapshot.Id);
            }
            throw;
        }

        async Task<CompactionResult> DoCompaction()
        {
            List<ContextMessage> recentMessages = new();
            double recentTokens = 0;
            var maxRecentTokens = Math.Min(_recentMessagesTokensPercentage * modelContextSize, _recentMessagesMaxTokens);
            var lastMessageIndex = threadSnapshot.Context.Count - 1;
            for (lastMessageIndex = threadSnapshot.Context.Count - 1; lastMessageIndex >= 0; lastMessageIndex--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tokens = _tokenCounter.GetTokenEstimate(modelName, threadSnapshot.Context[lastMessageIndex]);
                if (recentMessages.Count >= _minRecentMessagesCount && recentTokens + tokens > maxRecentTokens)
                {
                    break;
                }
                recentMessages.Insert(0, threadSnapshot.Context[lastMessageIndex]);
                recentTokens += tokens;
            }

            var targetSize = _targetContextSizePercentage * modelContextSize;
            var summaryMaxTokens = Math.Max(_minSummaryTokensPercentage * modelContextSize, targetSize - recentTokens);

            var summaryMessages = threadSnapshot.Context.ToList()[..(lastMessageIndex + 1)];
            var summaryMessagesTokens = _tokenCounter.GetContextSize(modelName, summaryMessages);

            if (summaryMessagesTokens <= summaryMaxTokens)
            {
                _logger.Warning("Compaction would result in all context messages being copied to the new segment (messages to summarize <= summary max tokens), which defeats the purpose of context reduction. Compaction skipped.");
                await _streamingBus.Push(
                    new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);

                return CompactionResult.Skipped;
            }

            var summaryInstruction = string.Format(CultureInfo.InvariantCulture, _compactionPrompt, (int)Math.Ceiling(summaryMaxTokens * .8 * 4));
            var summaryPrompt = new ThreadMessage(summaryInstruction, MessageRole.User);

            var messages = threadSnapshot.Context.ToList()[..(lastMessageIndex + 1)].Select(ThreadMessage.FromContextMessage).ToList();
            // A final assistant message can be treated as a prefill and yield an empty reply.
            // Append the summary request as a user message because some chat templates require system messages to come first.
            messages.Add(summaryPrompt);

            var llmResponse = await _llmClient.GetResponse(new LlmRequest(messages.ToArray()) with { TokenLimit = (int)Math.Floor(summaryMaxTokens) }, cancellationToken);

            if (llmResponse is not LlmResponse summaryResponse)
            {
                _logger.Error("LLM returned an error respone {Error}", llmResponse.Value);

                await _streamingBus.Push(
                    new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                return CompactionResult.Failed;
            }

            if (summaryResponse.Metadata.IsCutOff)
            {
                _logger.Error("LLM returned an incomplete (cut-off) response");

                await _streamingBus.Push(
                    new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                return CompactionResult.Failed;
            }

            MessageIdentifier? lastMessageId;

            using (await _synchronizer.Enter(threadSnapshot.Id, cancellationToken))
            {
                var threadOrNone = await _repository.LoadThread(threadSnapshot.Id, cancellationToken);
                if (threadOrNone.IsNone)
                {
                    _logger.Warning("Thread {ThreadId} got deleted", threadSnapshot.Id);

                    await _streamingBus.Push(
                        new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                    return CompactionResult.Skipped;
                }

                var thread = threadOrNone.ValueOrFailure;

                var isAnswered = thread.IsAnswered;

                if (thread.PersistedVersion.ValueOrFailure < threadSnapshot.Version)
                {
                    _logger.Error("Thread {ThreadId} got unexpected version after load: {OldVersion} -> {NewVersion}",
                        threadSnapshot.Id, threadSnapshot.Version, thread.PersistedVersion.ValueOrFailure);

                    await _streamingBus.Push(
                        new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                    return CompactionResult.Failed;
                }

                if (thread.Context.Count < threadSnapshot.Context.Count)
                {
                    _logger.Error("Thread {ThreadId} got less messages after refresh: {OldContext} -> {NewContext}",
                      threadSnapshot.Id, threadSnapshot.Context.Count, thread.Context.Count);

                    await _streamingBus.Push(
                        new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                    return CompactionResult.Failed;
                }

                thread.AddBreakMessage("End of segment", _dateTimeOffsetProvider.UtcNow);
                thread.AddSummaryMessage(
                    summaryResponse.Content,
                    summaryMessages.Select(s => s.MessageId).ToArray(),
                    summaryResponse.Metadata.OutputTokens,
                    summaryResponse.Metadata.Model,
                    _dateTimeOffsetProvider.UtcNow);

                foreach (var message in recentMessages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    thread.AddCopyOfMessage(message.MessageId, _dateTimeOffsetProvider.UtcNow);
                }

                var newContextSize = _tokenCounter.GetContextSize(modelName, thread.Context);

                if (newContextSize >= contextSize)
                {
                    _logger.Error("Compaction resulted in a bigger or equal context size (excluding message arrived after compaction started): {OldContextSize} -> {NewContextSize}. Aborting compaction.", contextSize, newContextSize);

                    await _streamingBus.Push(
                        new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                    return CompactionResult.Failed;
                }

                if (newContextSize >= _normalContextSizeThreshold * modelContextSize)
                {
                    _logger.Error("Compaction resulted in a context size, which still equals or exceeds the threshold for compaction: {OldContextSize} -> {NewContextSize}. Aborting compaction.", contextSize, newContextSize);

                    await _streamingBus.Push(
                        new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                    return CompactionResult.Failed;
                }

                foreach (var message in thread.ExtendedContext.ToList()[threadSnapshot.Context.Count..])
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    thread.AddCopyOfMessage(message.MessageId, _dateTimeOffsetProvider.UtcNow);
                }

                if (isAnswered != thread.IsAnswered)
                {
                    _logger.Error("Compaction resulted in a change in the answered state: {OldIsAnswered} -> {NewIsAnswered}. Aborting compaction.", isAnswered, thread.IsAnswered);

                    await _streamingBus.Push(
                        new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                    return CompactionResult.Failed;
                }

                lastMessageId = thread.PendingEvents[^1].MessageId;
                var result = await _repository.SaveThread(thread, cancellationToken);
                if (result is not Updated)
                {
                    _logger.Error("Repository returns unexpected response {Response} on saving thread {ThreadId}", result.Value, thread.Id);
                    await _streamingBus.Push(
                        new Models.Streaming.CompactionFailed(Guid.NewGuid(), threadSnapshot.Id, _dateTimeOffsetProvider.UtcNow), cancellationToken);
                    return CompactionResult.Failed;
                }
            }

            try
            {
                await _streamingBus.Push(
                    new CompactionCompleted(Guid.NewGuid(), threadSnapshot.Id, lastMessageId, _dateTimeOffsetProvider.UtcNow), cancellationToken);
            }
            // A failure to publish CompactionCompleted should not result in compaction failure, even on cancellation token,
            // since the thread has been already saved.
            catch (Exception exc)
            {
                _logger.Error(exc, "Failed to stream {EventType} for thread {ThreadId}", nameof(CompactionCompleted), threadSnapshot.Id);
            }
            return CompactionResult.Succeeded;
        }
    }
}