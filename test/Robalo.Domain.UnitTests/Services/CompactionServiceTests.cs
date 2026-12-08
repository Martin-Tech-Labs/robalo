using Microsoft.Extensions.Options;
using Moq;
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Common.Rop;
using Robalo.Common.Services;
using Robalo.Common.Streaming;
using Robalo.Domain.Clients;
using Robalo.Domain.Clients.Models;
using Robalo.Domain.Configuration;
using Robalo.Domain.Models;
using Robalo.Domain.Models.Events;
using Robalo.Domain.Models.Streaming;
using Robalo.Domain.Repositories;
using Robalo.Domain.Services;
using Robalo.Domain.Synchronization;
using Robalo.Tests.Common;
using Serilog;

using CompactionFailed = Robalo.Domain.Models.CompactionFailed;
using CompactionFailedEvent = Robalo.Domain.Models.Streaming.CompactionFailed;

namespace Robalo.Domain.UnitTests.Services;

public class CompactionServiceTests
{
    readonly CompactionService _sut;
    readonly Mock<ILlmClient> _llmClient = new();
    readonly Mock<IOptionsMonitor<LlmOptions>> _optionsMonitor = new();
    readonly Mock<ITokenCounter> _tokenCounter = new();
    readonly Mock<IThreadSynchronizer> _threadSynchronizer = new();
    readonly Mock<IThreadRepository> _threadRepository = new();
    readonly Mock<IDateTimeOffsetProvider> _dateTimeOffsetProvider = new();
    readonly Mock<IStreamingBus<OperationalEvent>> _streamingBus = new();

    readonly Fixture _fixture = new();
    readonly DateTimeOffset _utcNow;

    public CompactionServiceTests()
    {
        _sut = new CompactionService(
            logger: Log.Logger,
            options: _optionsMonitor.Object,
            llmClient: _llmClient.Object,
            tokenCounter: _tokenCounter.Object,
            sychronizer: _threadSynchronizer.Object,
            repository: _threadRepository.Object,
            dateTimeOffsetProvider: _dateTimeOffsetProvider.Object,
            streamingBus: _streamingBus.Object);

        _utcNow = _fixture.Create<DateTimeOffset>();
        _dateTimeOffsetProvider.SetupGet(d => d.UtcNow).Returns(_utcNow);
    }

    [Theory]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, false, typeof(LlmResponse), typeof(Updated), false, typeof(CompactionSucceeded))]
    [InlineData(CompactionMode.Preemptive, 4096, .3 * 4096, .31 * 4096, 5, false, typeof(LlmResponse), typeof(Updated), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, false, typeof(LlmResponse), typeof(Updated), true, typeof(CompactionSkipped))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .6 * 4096, 5, false, typeof(LlmResponse), typeof(Updated), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .71 * 4096, 5, false, typeof(LlmResponse), typeof(Updated), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, false, typeof(LlmResponse), typeof(Created), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, false, typeof(LlmResponse), typeof(ConcurrencyConflict), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, false, typeof(ServiceError), typeof(Updated), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, false, typeof(ClientError), typeof(Updated), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, false, typeof(UnexpectedError), typeof(Updated), false, typeof(CompactionFailed))]
    [InlineData(CompactionMode.Normal, 4096, .7 * 4096, .59 * 4096, 5, true, typeof(LlmResponse), typeof(Updated), false, typeof(CompactionFailed))]
    public async Task CompactThread_Should_Correctly_Handle_UnhappyPaths
        (CompactionMode compactionMode, int modelContextSize, double countedContextSize, double newContextSize, int contextCount, bool isCutOff, Type llmResponseType, Type updateThreadResponseType, bool threadDeleted, Type expectedResponseType)
    {
        var options = _fixture.Create<LlmOptions>() with { ContextSize = modelContextSize };
        _optionsMonitor.SetupGet(o => o.CurrentValue).Returns(options);

        var llmResponse = _fixture.Create<LlmResponse>();
        llmResponse = llmResponse with { Metadata = llmResponse.Metadata with { IsCutOff = isCutOff } };

        ServiceResult<LlmResponse, ClientError> llmClientResponse = llmResponseType switch
        {
            _ when llmResponseType == typeof(LlmResponse) => llmResponse,
            _ when llmResponseType == typeof(ServiceError) => new ServiceError(),
            _ when llmResponseType == typeof(UnexpectedError) => new UnexpectedError(),
            _ when llmResponseType == typeof(ClientError) => ClientError.AsForbidden(),
            _ => throw new ArgumentException("Invalid type")
        };

        var utcNow = _utcNow.AddHours(-1);
        var thread = Thread.NewThread(utcNow);

        for (var i = 0; i < contextCount - 1; i++)
        {
            thread.AddUserMessage(_fixture.Create<string>(), thread.ModifiedOn.AddSeconds(1));
            var message = thread.Context[^1];

            _tokenCounter
               .Setup(t => t.GetTokenEstimate(options.Model!, It.Is<ContextMessage>(t => t.MessageId == message.MessageId)))
               .Returns((double)countedContextSize / contextCount);
        }
        thread.AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, default, default, options.Model!, thread.ModifiedOn.AddSeconds(1));
        thread.MarkAggregateAsSynchronized();

        var snaphot = thread.GetSnapshot();

        thread.AddUserMessage(_fixture.Create<string>(), thread.ModifiedOn.AddSeconds(1));
        var newMessageId = thread.Context[^1].MessageId;
        thread.MarkAggregateAsSynchronized();

        // Any new messages after snapshot end do not count towards  context size, so we simulate it with Positive Infifinty
        _tokenCounter
            .Setup(t => t.GetTokenEstimate(It.IsAny<string>(), It.Is<ContextMessage>(t => t.OriginalMessageId == newMessageId)))
            .Returns(double.PositiveInfinity);

        _tokenCounter
            .Setup(t => t.GetContextSize(options.Model!, It.Is<IReadOnlyList<ContextMessage>>(c => c.Any(c => c.OriginalMessageId == newMessageId))))
            .Returns(double.PositiveInfinity);

        _tokenCounter
          .Setup(t => t.GetContextSize(options.Model!, It.Is<IReadOnlyList<ContextMessage>>(c => c.All(c => c.Role != MessageRole.Summary) && c.All(c => c.OriginalMessageId != newMessageId))))
          .Returns(countedContextSize);

        _tokenCounter
            .Setup(t => t.GetContextSize(options.Model!, It.Is<IReadOnlyList<ContextMessage>>(c => c.Any(c => c.Role == MessageRole.Summary) && c.All(c => c.OriginalMessageId != newMessageId))))
            .Returns(newContextSize);

        _llmClient
           .Setup(t => t.GetResponse(It.IsAny<LlmRequest>(), TestContext.Current.CancellationToken))
           .ReturnsAsync(llmClientResponse);

        _threadRepository
            .Setup(t => t.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(threadDeleted ? None.Default : thread);

        UpdateResult updateThreadResponse = updateThreadResponseType switch
        {
            _ when updateThreadResponseType == typeof(Updated) => new Updated(),
            _ when updateThreadResponseType == typeof(Created) => new Created(),
            _ when updateThreadResponseType == typeof(ConcurrencyConflict) => new ConcurrencyConflict(),
            _ => throw new ArgumentException("Invalid value")
        };

        _threadRepository
            .Setup(t => t.SaveThread(thread, TestContext.Current.CancellationToken))
            .ReturnsAsync(updateThreadResponse);


        var result = await _sut.CompactThread(snaphot, compactionMode, TestContext.Current.CancellationToken);
        result.Value.ShouldBeOfType(expectedResponseType);

        // If we are not testing a failure case by thread persistence, then this means we would have failed before
        if (updateThreadResponseType == typeof(Updated) && expectedResponseType == typeof(CompactionFailed))
        {
            _threadRepository
                .Verify(t => t.SaveThread(It.IsAny<Thread>(), It.IsAny<CancellationToken>()), Times.Never());
        }

        _streamingBus.Verify(b => b.Push(
            It.Is<CompactionStarted>(e => e.ThreadId == thread.Id),TestContext.Current.CancellationToken), Times.Once());

        if (expectedResponseType == typeof(CompactionSucceeded))
        {
            var lastMessageId = thread.PendingEvents[^1].MessageId;
            _streamingBus.Verify(b => b.Push(
                It.Is<CompactionCompleted>(e => e.ThreadId == thread.Id && e.LastMessageId == lastMessageId),
                TestContext.Current.CancellationToken), Times.Once());
        }
        else
        {
            _streamingBus.Verify(b => b.Push(
                It.Is<CompactionFailedEvent>(e => e.ThreadId == thread.Id),
                TestContext.Current.CancellationToken), Times.Once());
        }
        _streamingBus.VerifyNoOtherCalls();
    }

    [Theory]
    // Number of recent messages to copy = Max(4 messages, .05 * ContextSize)
    // TokenLimit = Max(.05 * ContextSize (204.8), .1*ContextSize (409.6) - RecentMessages)
    [InlineData(4096, .7 * 4096, 70, 5, 0, 204)]
    [InlineData(4096, .7 * 4096, 140, 10, 0, 204)]
    [InlineData(4096, .7 * 4096, 69, 4, 0, 243)]
    [InlineData(4096, .7 * 4096, 69, 4, 3, 243)]
    public async Task CompactThread_HappyPath(int modelContextSize, double countedContextSize, int contextCount, int recentMessagesCopied, int newMessagesAfterLoad, int tokenLimit)
    {
        var options = _fixture.Create<LlmOptions>() with { ContextSize = modelContextSize };
        _optionsMonitor.SetupGet(o => o.CurrentValue).Returns(options);

        var llmResponse = _fixture.Create<LlmResponse>();

        var utcNow = _utcNow.AddHours(-1);
        var thread = Thread.NewThread(utcNow);

        for (var i = 0; i < contextCount - 1; i++)
        {
            thread.AddUserMessage(_fixture.Create<string>(), thread.ModifiedOn.AddSeconds(1));
            var message = thread.Context[^1];

            _tokenCounter
               .Setup(t => t.GetTokenEstimate(options.Model!, It.Is<ContextMessage>(t => t.MessageId == message.MessageId)))
               .Returns((double)countedContextSize / contextCount);
        }
        thread.AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, default, default, options.Model!, thread.ModifiedOn.AddSeconds(1));

        var oldContext = thread.Context.ToList();

        var newMessages = new List<ContextMessage>();
        thread.MarkAggregateAsSynchronized();
        var snapshot = thread.GetSnapshot();
        for (var i = 0; i < newMessagesAfterLoad; i++)
        {
            thread.AddUserMessage(_fixture.Create<string>(), thread.ModifiedOn.AddSeconds(1));
            newMessages.Add(thread.Context[^1]);
        }
        if (newMessagesAfterLoad > 0)
        {
            thread.MarkAggregateAsSynchronized();
        }

        _tokenCounter
          .Setup(t => t.GetContextSize(options.Model!, It.Is<IReadOnlyList<ContextMessage>>(c => c.All(c => c.Role != MessageRole.Summary))))
          .Returns(countedContextSize);

        _llmClient
           .Setup(t => t.GetResponse(It.IsAny<LlmRequest>(), TestContext.Current.CancellationToken))
           .ReturnsAsync(llmResponse);

        _threadRepository
            .Setup(t => t.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        List<MessageAdded> events = new();

        _threadRepository
            .Setup(t => t.SaveThread(thread, TestContext.Current.CancellationToken))
            .Callback<Thread, CancellationToken>((t, _) =>
            {
                events = t.PendingEvents.ToList();
                t.MarkAggregateAsSynchronized();
            })
            .ReturnsAsync(new Updated());

        var result = await _sut.CompactThread(snapshot, CompactionMode.Normal, TestContext.Current.CancellationToken);
        result.Value.ShouldBeOfType<CompactionSucceeded>();

        var summaryMessages = oldContext[..^recentMessagesCopied];

        thread.Context.Count.ShouldBe(recentMessagesCopied + 1 + newMessagesAfterLoad); // Summary + 1 Recent Message
        thread.Context[0].Role.ShouldBe(MessageRole.Summary);
        thread.Context[0].References.ShouldBeSome();
        thread.Context[0].References.ValueOrFailure.Count.ShouldBe(contextCount - recentMessagesCopied);
        thread.Context[0].References.ValueOrFailure.ToList().ShouldBeEquivalentTo(summaryMessages.Select(m => m.MessageId).ToList());
        for (var i = 0; i < recentMessagesCopied; i++)
        {
            var message = thread.Context[i + 1];
            var oldContextMessage = oldContext[^(recentMessagesCopied - i)];
            message.OriginalMessageId.ShouldBe(oldContextMessage.MessageId);
            message.MessageId.ShouldNotBe(message.OriginalMessageId);
            message.ShouldBeEquivalentTo(oldContextMessage with { MessageId = message.MessageId });
        }

        for (var i = 0; i < newMessagesAfterLoad; i++)
        {
            var message = thread.Context[^(newMessagesAfterLoad - i)];
            var newMessage = newMessages[i];
            message.OriginalMessageId.ShouldBe(newMessage.MessageId);
            message.MessageId.ShouldNotBe(message.OriginalMessageId);
            message.ShouldBeEquivalentTo(newMessage with { MessageId = message.MessageId });
        }

        _threadRepository.Verify(t => t.SaveThread(thread, TestContext.Current.CancellationToken), Times.Once());

        _llmClient.Verify(l => l.GetResponse(It.Is<LlmRequest>(
            r => r.TokenLimit == tokenLimit &&
            r.Messages.Length == summaryMessages.Count + 1 &&
            r.Messages.SkipLast(1).Select(c => c.Content).SequenceEqual(summaryMessages.Select(c => c.Content)) &&
            r.Messages.SkipLast(1).SequenceEqual(summaryMessages.Select(ThreadMessage.FromContextMessage)) &&
            r.Messages.Last().Source == MessageRole.User), TestContext.Current.CancellationToken), Times.Once());

        thread.PendingVersion.ShouldBe(thread.PersistedVersion);
        thread.PendingEvents.ShouldBeEmpty();
        thread.ExtendedContext.ShouldBeEmpty();

        events.Count.ShouldBe(1 + 1 + recentMessagesCopied + newMessagesAfterLoad); // Break + Summary + Recent Messages + Newly added messages
        events[0].ShouldBeOfType<BreakMessageAdded>();
        events[1].ShouldBeOfType<SummaryMessageAdded>();

        var summaryMessageAdded = (SummaryMessageAdded)events[1];
        summaryMessageAdded.References.ToList().ShouldBeEquivalentTo(summaryMessages.Select(s => s.MessageId).ToList());
        summaryMessageAdded.Content.ShouldBe(llmResponse.Content);

        for (var i = 0; i < recentMessagesCopied; i++)
        {
            var messageAdded = events[2 + i];
            var originalMessage = oldContext[^(recentMessagesCopied - i)];
            messageAdded.Content.ShouldBe(originalMessage.Content);
            messageAdded.ShouldBeAssignableTo<MessageCopied>();
            var messageCopied = (MessageCopied)messageAdded;
            messageCopied.OriginalMessageId.ShouldBe(originalMessage.MessageId);
            messageCopied.MessageId.ShouldNotBe(messageCopied.OriginalMessageId);
        }

        for (var i = 0; i < newMessagesAfterLoad; i++)
        {
            var messageAdded = events[2 + recentMessagesCopied + i];
            var originalMessage = newMessages[i];
            messageAdded.Content.ShouldBe(newMessages[i].Content);
            messageAdded.ShouldBeAssignableTo<MessageCopied>();
            var messageCopied = (MessageCopied)messageAdded;
            messageCopied.OriginalMessageId.ShouldBe(originalMessage.MessageId);
            messageCopied.MessageId.ShouldNotBe(messageCopied.OriginalMessageId);
        }

        var lastMessageId = events[^1].MessageId;
        _streamingBus.Verify(b => b.Push(
            It.Is<CompactionStarted>(e => e.ThreadId == thread.Id),
            TestContext.Current.CancellationToken), Times.Once());
        _streamingBus.Verify(b => b.Push(
            It.Is<CompactionCompleted>(e => e.ThreadId == thread.Id && e.LastMessageId == lastMessageId),
            TestContext.Current.CancellationToken), Times.Once());
        _streamingBus.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(CompactionMode.Normal, 4096, 4096 * .59, 5, typeof(CompactionSkipped))]
    [InlineData(CompactionMode.Normal, 4096, 4096 * .60, 5, typeof(CompactionSucceeded))]
    [InlineData(CompactionMode.Normal, 16384, 16384 * .59, 5, typeof(CompactionSkipped))]
    [InlineData(CompactionMode.Normal, 16384, 16384 * .60, 5, typeof(CompactionSucceeded))]
    [InlineData(CompactionMode.Normal, 16384, 16384 * .60, 4, typeof(CompactionSkipped))]

    [InlineData(CompactionMode.Preemptive, 4096, 4096 * .29, 5, typeof(CompactionSkipped))]
    [InlineData(CompactionMode.Preemptive, 4096, 4096 * .30, 5, typeof(CompactionSucceeded))]
    [InlineData(CompactionMode.Preemptive, 16384, 16384 * .29, 5, typeof(CompactionSkipped))]
    [InlineData(CompactionMode.Preemptive, 16384, 16384 * .30, 5, typeof(CompactionSucceeded))]
    [InlineData(CompactionMode.Preemptive, 16384, 16384 * .30, 4, typeof(CompactionSkipped))]
    public async Task CompactThread_ShouldCorrectlyHandleThresholds(CompactionMode mode, int configuredContextSize, double countedContextSize, int contextCount, Type expectedResult)
    {
        var options = _fixture.Create<LlmOptions>() with { ContextSize = configuredContextSize };
        _optionsMonitor.SetupGet(o => o.CurrentValue).Returns(options);

        var utcNow = _utcNow.AddHours(-1);

        var thread = Thread.NewThread(utcNow);

        for (var i = 0; i < contextCount - 1; i++)
        {
            thread.AddUserMessage(_fixture.Create<string>(), thread.ModifiedOn.AddSeconds(1));
        }

        thread.AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, None.Default, None.Default, _fixture.Create<string>(), thread.ModifiedOn.AddSeconds(1));
        thread.MarkAggregateAsSynchronized();

        foreach (var message in thread.Context)
        {
            _tokenCounter
                .Setup(t => t.GetTokenEstimate(options.Model!, It.Is<ContextMessage>(t => t.MessageId == message.MessageId)))
                .Returns(countedContextSize / thread.Context.Count);
        }

        _tokenCounter
            .Setup(t => t.GetContextSize(options.Model!, It.Is<IReadOnlyList<ContextMessage>>(c => c.All(c => c.Role != MessageRole.Summary))))
            .Returns(countedContextSize);

        _llmClient
            .Setup(t => t.GetResponse(It.IsAny<LlmRequest>(), TestContext.Current.CancellationToken))
            .ReturnsAsync(_fixture.Create<LlmResponse>());

        _threadRepository
            .Setup(t => t.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        _threadRepository
            .Setup(t => t.SaveThread(thread, TestContext.Current.CancellationToken))
            .ReturnsAsync(new Updated());

        var result = await _sut.CompactThread(thread.GetSnapshot(), mode, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType(expectedResult);

        if (result.Value is CompactionSucceeded)
        {
            _llmClient.Verify(l => l.GetResponse(It.IsAny<LlmRequest>(), TestContext.Current.CancellationToken), Times.Once());
            _threadRepository.Verify(l => l.LoadThread(thread.Id, TestContext.Current.CancellationToken), Times.Once());
            _threadRepository.Verify(l => l.SaveThread(thread, TestContext.Current.CancellationToken));
            _threadSynchronizer.Verify(l => l.Enter(thread.Id, TestContext.Current.CancellationToken));

            var lastMessageId = thread.PendingEvents[^1].MessageId;
            _streamingBus.Verify(b => b.Push(
                It.Is<CompactionStarted>(e => e.ThreadId == thread.Id),
                TestContext.Current.CancellationToken), Times.Once());
            _streamingBus.Verify(b => b.Push(
                It.Is<CompactionCompleted>(e => e.ThreadId == thread.Id && e.LastMessageId == lastMessageId),
                TestContext.Current.CancellationToken), Times.Once());
            _streamingBus.VerifyNoOtherCalls();
        }

        if (result.Value is CompactionSkipped)
        {
            _llmClient.VerifyNoOtherCalls();
            _threadRepository.VerifyNoOtherCalls();
            _tokenCounter.Verify(t => t.GetContextSize(options.Model!, It.Is<IReadOnlyList<ContextMessage>>(t => t.SequenceEqual(thread.Context))), Times.Once());
            _tokenCounter.VerifyNoOtherCalls();
            _threadSynchronizer.VerifyNoOtherCalls();
            _streamingBus.VerifyNoOtherCalls();
        }
    }
}
