using Microsoft.Extensions.Options;
using Moq;
using Robalo.Common.Models;
using Robalo.Common.Services;
using Robalo.Domain.Clients;
using Robalo.Domain.Clients.Models;
using Robalo.Domain.Configuration;
using Robalo.Domain.Models;
using Robalo.Domain.Repositories;
using Robalo.Domain.Services;
using Robalo.Domain.Synchronization;
using Serilog;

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
            dateTimeOffsetProvider: _dateTimeOffsetProvider.Object);

        _utcNow = _fixture.Create<DateTimeOffset>();
        _dateTimeOffsetProvider.SetupGet(d => d.UtcNow).Returns(_utcNow);
    }

    // [Fact]
    // public async Task CompactThread_HappyPath()
    // {
    //     var modelName = _fixture.Create<string>();
    //     var options = _fixture.Create<LlmOptions>() with { ContextSize = 4096 };
    //     _optionsMonitor.SetupGet(o => o.CurrentValue).Returns(options);

    //     var utcNow = _utcNow.AddHours(-1);

    //     var thread = Thread.NewThread(utcNow);

    //     for (var i = 0; i < 10; i++)
    //     {
    //         thread.AddUserMessage(_fixture.Create<string>(), thread.ModifiedOn.AddSeconds(1));
    //     }
    //     thread.AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, default, default, modelName, thread.ModifiedOn.AddSeconds(1));
    //     thread.MarkAggregateAsSynchronized();
        

    // }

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

        }

        if (result.Value is CompactionSkipped)
        {
            _llmClient.VerifyNoOtherCalls();
            _threadRepository.VerifyNoOtherCalls();
            _tokenCounter.Verify(t => t.GetContextSize(options.Model!, It.Is<IReadOnlyList<ContextMessage>>(t => t.SequenceEqual(thread.Context))), Times.Once());
            _tokenCounter.VerifyNoOtherCalls();
            _threadSynchronizer.VerifyNoOtherCalls();
        }
    }
}