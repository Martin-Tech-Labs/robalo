using Moq;
using Robalo.Common.Models;
using Robalo.Common.Services;
using Robalo.Common.Streaming;
using Robalo.Domain.Clients;
using Robalo.Domain.Clients.Models;
using Robalo.Domain.Models;
using Robalo.Domain.Models.Events;
using Robalo.Domain.Models.Streaming;
using Robalo.Domain.Repositories;
using Robalo.Domain.Services;
using Serilog;

namespace Robalo.Domain.UnitTests.Services;

public class AnswerThreadServiceTests : IDisposable
{
    readonly AnswerThreadService _sut;
    readonly Mock<ILlmClient> _llmClient = new();
    readonly Mock<IThreadRepository> _repository = new();
    readonly Mock<IDateTimeOffsetProvider> _datetimeOffsetProvider = new();
    readonly Mock<ICompactionService> _compactionService = new();
    readonly Mock<IStreamingBus<OperationalEvent>> _streamingBus = new();
    readonly Fixture _fixture = new();
    readonly DateTimeOffset _utcNow;
    LlmResponse _llmResponse;

    readonly int _messageNumber;

    public AnswerThreadServiceTests()
    {
        _sut = new AnswerThreadService(
            Log.Logger,
            _llmClient.Object,
            _repository.Object,
            _datetimeOffsetProvider.Object,
            _compactionService.Object,
            _streamingBus.Object);

        _utcNow = _fixture.Create<DateTimeOffset>();
        _datetimeOffsetProvider.SetupGet(d => d.UtcNow).Returns(_utcNow);
        _llmResponse = _fixture.Create<LlmResponse>();
        _llmClient
            .Setup(l => l.GetResponse(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_llmResponse);

        _messageNumber = _fixture.Create<int>();
        _repository
            .Setup(r => r.AppendEvent(It.IsAny<ThreadIdentifier>(), It.IsAny<AssistantMessageAdded>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_messageNumber);

        _compactionService
            .Setup(s => s.CompactThread(It.IsAny<ThreadSnaphot>(), CompactionMode.Normal, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CompactionResult.Skipped);
    }

    [Fact]
    public async Task Answer_ShouldReturnSuccess_OnNonExistingThread()
    {
        var threadId = ThreadIdentifier.NewIdentifier();
        _repository
            .Setup(r => r.LoadThread(threadId, TestContext.Current.CancellationToken))
            .ReturnsAsync(None.Default);

        var result = await _sut.Answer(threadId, TestContext.Current.CancellationToken);
        result.Value.ShouldBeOfType<Success>();

        _compactionService.VerifyNoOtherCalls();
        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldSkipProcessing_IfCompactionSucceeded()
    {
        _compactionService
            .Setup(s => s.CompactThread(It.IsAny<ThreadSnaphot>(), CompactionMode.Normal, TestContext.Current.CancellationToken))
            .ReturnsAsync(CompactionResult.Succeeded);

        var thread = Thread.NewThread(_utcNow.AddSeconds(-4));
        thread.AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-3))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2))
            .AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, _fixture.Create<int>(), _fixture.Create<int>(), _fixture.Create<string>(), _utcNow.AddSeconds(-1));

        thread.MarkAggregateAsSynchronized();

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Success>();
        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken), Times.Once());
        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());
        _repository.VerifyNoOtherCalls();
        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldSkipProcessing_IfCompactionFailed()
    {
        _compactionService
            .Setup(s => s.CompactThread(It.IsAny<ThreadSnaphot>(), CompactionMode.Normal, TestContext.Current.CancellationToken))
            .ReturnsAsync(CompactionResult.Failed);

        var thread = Thread.NewThread(_utcNow.AddSeconds(-4));
        thread.AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-3))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2))
            .AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, _fixture.Create<int>(), _fixture.Create<int>(), _fixture.Create<string>(), _utcNow.AddSeconds(-1));

        thread.MarkAggregateAsSynchronized();

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Failure>();
        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken), Times.Once());
        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());
        _repository.VerifyNoOtherCalls();
        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldCorrectlyProcess()
    {
        var thread = Thread.NewThread(_utcNow.AddSeconds(-4));
        thread.AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-3))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2))
            .AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, _fixture.Create<int>(), _fixture.Create<int>(), _fixture.Create<string>(), _utcNow.AddSeconds(-1));

        thread.MarkAggregateAsSynchronized();

        var contextCount = thread.Context.Count;

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Success>();

        _llmClient.Verify(
            l => l.GetResponse(It.Is<LlmRequest>(
                r => r.Messages.Length == 3 &&
                r.Messages[0].Content == thread.Context[0].Content &&
                r.Messages[0].Source == MessageRole.User &&
                r.Messages[1].Content == thread.Context[1].Content &&
                r.Messages[1].Source == MessageRole.Assistant &&
                r.Messages[2].Content == thread.Context[2].Content &&
                r.Messages[2].Source == MessageRole.User),
            TestContext.Current.CancellationToken), Times.Once());
        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.AppendEvent(thread.Id, It.Is<AssistantMessageAdded>(
            l => l.AddedOn == _utcNow
            && l.Content == _llmResponse.Content
            && l.RepliedToMessageId == thread.Context[2].MessageId
            && l.MessageId != l.RepliedToMessageId),
            TestContext.Current.CancellationToken), Times.Once());

        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());

        _compactionService
            .Verify(c => c.CompactThread(It.Is<ThreadSnaphot>(s => s.Id == thread.Id && s.Context.Count == contextCount), CompactionMode.Normal, TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.Verify(b => b.Push(It.Is<AnswerStarted>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == thread.Context[2].MessageId), TestContext.Current.CancellationToken), Times.Once()); _streamingBus.Verify(b => b.Push(It.IsAny<AnswerCompleted>(), TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.Verify(b => b.Push(It.Is<AnswerCompleted>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == thread.Context[2].MessageId), TestContext.Current.CancellationToken), Times.Once()); _streamingBus.Verify(b => b.Push(It.IsAny<AnswerCompleted>(), TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldCorrectlyProcess_With_Break_Summary_AndCopyMessages()
    {
        var thread = Thread.NewThread(_utcNow);
        thread.AddUserMessage(_fixture.Create<string>(), _utcNow)
            .AddAssistantMessage(_fixture.Create<string>(), thread.Context[0].MessageId, _fixture.Create<int>(), _fixture.Create<int>(), _fixture.Create<string>(), _utcNow);
        thread.MarkAggregateAsSynchronized();
        thread.AddBreakMessage(_fixture.Create<string>(), _utcNow);
        thread.AddSummaryMessage(_fixture.Create<string>(), thread.ExtendedContext.Select(c => c.MessageId).ToList(), _fixture.Create<int>(), _fixture.Create<string>(), _utcNow);
        thread.AddCopyOfMessage(thread.ExtendedContext[0].MessageId, _utcNow);
        thread.AddCopyOfMessage(thread.ExtendedContext[1].MessageId, _utcNow);
        thread.MarkAggregateAsSynchronized();
        thread.AddBreakMessage(_fixture.Create<string>(), _utcNow);
        foreach (var msg in thread.ExtendedContext)
        {
            thread.AddCopyOfMessage(msg.MessageId, _utcNow);
        }
        thread.AddUserMessage(_fixture.Create<string>(), _utcNow);
        thread.MarkAggregateAsSynchronized();

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Success>();

        _llmClient.Verify(
            l => l.GetResponse(It.Is<LlmRequest>(
                r => r.Messages.Length == 4 &&
                r.Messages[0].Content == thread.Context[0].Content &&
                r.Messages[0].Source == MessageRole.Summary &&
                r.Messages[1].Content == thread.Context[1].Content &&
                r.Messages[1].Source == MessageRole.User &&
                r.Messages[2].Content == thread.Context[2].Content &&
                r.Messages[2].Source == MessageRole.Assistant &&
                r.Messages[3].Content == thread.Context[3].Content &&
                r.Messages[3].Source == MessageRole.User),
            TestContext.Current.CancellationToken), Times.Once());
        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.AppendEvent(thread.Id, It.Is<AssistantMessageAdded>(
            l => l.AddedOn == _utcNow
            && l.Content == _llmResponse.Content
            && l.RepliedToMessageId == thread.Context[3].MessageId
            && l.MessageId != l.RepliedToMessageId),
            TestContext.Current.CancellationToken), Times.Once());

        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());

        _compactionService
            .Verify(c => c.CompactThread(It.Is<ThreadSnaphot>(s => s.Id == thread.Id), CompactionMode.Normal, TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.Verify(b => b.Push(It.Is<AnswerStarted>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == thread.Context[3].MessageId), TestContext.Current.CancellationToken), Times.Once()); _streamingBus.Verify(b => b.Push(It.IsAny<AnswerCompleted>(), TestContext.Current.CancellationToken), Times.Once()); _streamingBus.Verify(b => b.Push(It.IsAny<AnswerCompleted>(), TestContext.Current.CancellationToken), Times.Once());
        _streamingBus.Verify(b => b.Push(It.Is<AnswerCompleted>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == thread.Context[3].MessageId), TestContext.Current.CancellationToken), Times.Once()); _streamingBus.Verify(b => b.Push(It.IsAny<AnswerCompleted>(), TestContext.Current.CancellationToken), Times.Once()); _streamingBus.Verify(b => b.Push(It.IsAny<AnswerCompleted>(), TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldReturnSuccess_IfThreadGotDeletedAfterLlmRequest()
    {
        var thread = Thread.NewThread(_utcNow.AddSeconds(-4))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-1));
        thread.MarkAggregateAsSynchronized();

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        _repository
            .Setup(r => r.AppendEvent(It.IsAny<ThreadIdentifier>(), It.IsAny<AssistantMessageAdded>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(None.Default);

        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Success>();

        _llmClient.Verify(
            l => l.GetResponse(It.Is<LlmRequest>(r => r.Messages.Length == 2),
            TestContext.Current.CancellationToken), Times.Once());
        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.AppendEvent(thread.Id, It.Is<AssistantMessageAdded>(
            l => l.AddedOn == _utcNow
            && l.Content == _llmResponse.Content
            && l.RepliedToMessageId == thread.Context[1].MessageId
            && l.MessageId != l.RepliedToMessageId),
            TestContext.Current.CancellationToken), Times.Once());

        _compactionService
            .Verify(c => c.CompactThread(It.Is<ThreadSnaphot>(s => s.Id == thread.Id), CompactionMode.Normal, TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.Verify(b => b.Push(It.Is<AnswerStarted>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == thread.Context[1].MessageId), TestContext.Current.CancellationToken), Times.Once()); 

        _streamingBus.Verify(b => b.Push(It.Is<AnswerFailed>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == thread.Context[1].MessageId), TestContext.Current.CancellationToken), Times.Once()); _streamingBus.VerifyNoOtherCalls();

        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldReturnSuccess_IfThreadGotDeletedAfterRefresh()
    {
        var thread = Thread.NewThread(_utcNow.AddSeconds(-4))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-1));
        thread.MarkAggregateAsSynchronized();

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        _repository.Setup(r => r.RefreshThread(thread, TestContext.Current.CancellationToken))
            .ReturnsAsync(new NotFound());


        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Success>();

        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken), Times.Once());
        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());
        _repository.VerifyNoOtherCalls();

        _compactionService.VerifyNoOtherCalls();
        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldReturnSuccess_IfThreadAlreadyAnswered()
    {
        var thread = Thread.NewThread(_utcNow.AddSeconds(-4))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2));

        thread.AddAssistantMessage(_fixture.Create<string>(), thread.Context.Single().MessageId, _fixture.Create<int>(), _fixture.Create<int>(), _fixture.Create<string>(), _utcNow);
        thread.MarkAggregateAsSynchronized();

        thread.IsAnswered.ShouldBeTrue();

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Success>();

        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken), Times.Once());
        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());
        _repository.VerifyNoOtherCalls();

        _compactionService
            .Verify(c => c.CompactThread(It.Is<ThreadSnaphot>(s => s.Id == thread.Id), CompactionMode.Normal, TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Answer_ShouldReturnSuccess_IfThreadAlreadyAnswered_AtRefresh()
    {
        var thread = Thread.NewThread(_utcNow.AddSeconds(-4))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2));
        thread.MarkAggregateAsSynchronized();
        thread.IsAnswered.ShouldBeFalse();


        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        _repository
            .Setup(r => r.RefreshThread(thread, TestContext.Current.CancellationToken))
            .ReturnsAsync(new Success())
            .Callback(() =>
            {
                thread.AddAssistantMessage(_fixture.Create<string>(), thread.Context.Single().MessageId, _fixture.Create<int>(), _fixture.Create<int>(), _fixture.Create<string>(), _utcNow);
                thread.MarkAggregateAsSynchronized();
            });

        var contextCount = thread.Context.Count + 1;


        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Success>();

        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken), Times.Once());
        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());
        _repository.VerifyNoOtherCalls();

        _compactionService
            .Verify(c => c.CompactThread(It.Is<ThreadSnaphot>(s => s.Id == thread.Id && s.Context.Count == contextCount), CompactionMode.Normal, TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(typeof(ClientError))]
    [InlineData(typeof(UnexpectedError))]
    [InlineData(typeof(ServiceError))]
    public async Task Answer_ShouldReturnFailure_OnLlmFailure(Type llmFailure)
    {
        var thread = Thread.NewThread(_utcNow.AddSeconds(-4))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-2))
            .AddUserMessage(_fixture.Create<string>(), _utcNow.AddSeconds(-1));
        thread.MarkAggregateAsSynchronized();

        var repliedToMessageId = thread.Context[^1].MessageId;

        _repository
            .Setup(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        _repository
            .Setup(r => r.AppendEvent(It.IsAny<ThreadIdentifier>(), It.IsAny<AssistantMessageAdded>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(None.Default);


        ServiceResult<LlmResponse, ClientError> llmServiceError = new ServiceError();
        if (llmFailure == typeof(UnexpectedError))
        {
            llmServiceError = new UnexpectedError();
        }
        if (llmFailure == typeof(ClientError))
        {
            llmServiceError = ClientError.AsForbidden();
        }

        _llmClient
            .Setup(r => r.GetResponse(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(llmServiceError);

        var result = await _sut.Answer(thread.Id, TestContext.Current.CancellationToken);

        result.Value.ShouldBeOfType<Failure>();

        _llmClient.Verify(
            l => l.GetResponse(It.Is<LlmRequest>(r => r.Messages.Length == 2),
            TestContext.Current.CancellationToken), Times.Once());
        _llmClient.VerifyNoOtherCalls();

        _repository.Verify(r => r.LoadThread(thread.Id, TestContext.Current.CancellationToken), Times.Once());
        _repository.Verify(r => r.RefreshThread(thread, TestContext.Current.CancellationToken), Times.Once());

        _repository.VerifyNoOtherCalls();

        _streamingBus.Verify(b => b.Push(It.Is<AnswerStarted>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == repliedToMessageId
        ), TestContext.Current.CancellationToken), Times.Once());

        _streamingBus.Verify(b => b.Push(It.Is<AnswerFailed>(
            m => m.ThreadId == thread.Id && m.RepliedToMessageId == repliedToMessageId
        ), TestContext.Current.CancellationToken), Times.Once());
        _streamingBus.VerifyNoOtherCalls();
    }

    public void Dispose()
    {
        _sut.Dispose();
        GC.SuppressFinalize(this);
    }
}
