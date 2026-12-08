using Moq;
using Robalo.Common.Models;
using Robalo.Common.Streaming;
using Robalo.Controller.Api.Controllers;
using Robalo.Controller.Api.Responses;
using Robalo.Domain.Models;
using Robalo.Domain.Models.Streaming;
using Robalo.Domain.Repositories;
using Serilog;
using HttpResults = Microsoft.AspNetCore.Http.HttpResults;

namespace Robalo.Controller.UnitTests.Controllers;

public class OperationalEventsController_GetTests
{
    readonly OperationalEventsController _sut;
    readonly Mock<IThreadRepository> _repository = new();
    readonly Mock<IStreamingBus<OperationalEvent>> _streamingBus = new();
    readonly Fixture _fixture = new();

    public OperationalEventsController_GetTests()
    {
        _sut = new(Log.Logger, _repository.Object, _streamingBus.Object);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task ShouldSubscribe_WithNoThread(string? threadId)
    {
        _streamingBus
            .Setup(b => b.Pull(TestContext.Current.CancellationToken))
            .Returns(AsyncEnumerable.Empty<OperationalEvent>());

        var result = await _sut.Get(threadId, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<HttpResults.ServerSentEventsResult<OperationalEventWrapper>>();

        _repository.VerifyNoOtherCalls();
        _streamingBus.Verify(b => b.Pull(TestContext.Current.CancellationToken), Times.Once());
        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ShouldSubscribe_WithExistingThread()
    {
        var thread = _fixture.Create<ThreadInfo>();

        _repository
            .Setup(r => r.GetThreadInfo(thread.Id, TestContext.Current.CancellationToken))
            .ReturnsAsync(thread);

        _streamingBus
            .Setup(b => b.Pull(TestContext.Current.CancellationToken))
            .Returns(AsyncEnumerable.Empty<OperationalEvent>());

        var result = await _sut.Get(thread.Id, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<HttpResults.ServerSentEventsResult<OperationalEventWrapper>>();

        _repository.Verify(r => r.GetThreadInfo(thread.Id, TestContext.Current.CancellationToken), Times.Once());
        _repository.VerifyNoOtherCalls();
        _streamingBus.Verify(b => b.Pull(TestContext.Current.CancellationToken), Times.Once());
        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ShouldReturnNotFound_OnNonExistingThread()
    {
        var threadId = ThreadIdentifier.NewIdentifier();
        _repository
            .Setup(r => r.GetThreadInfo(threadId, TestContext.Current.CancellationToken))
            .ReturnsAsync(None.Default);

        var result = await _sut.Get(threadId, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<HttpResults.NotFound>();
        _repository.Verify(r => r.GetThreadInfo(threadId, TestContext.Current.CancellationToken), Times.Once());
        _repository.VerifyNoOtherCalls();
        _streamingBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ShouldReturnNotFound_OnInvalidThreadId()
    {
        var result = await _sut.Get(_fixture.Create<string>(), TestContext.Current.CancellationToken);

        result.ShouldBeOfType<HttpResults.NotFound>();
        _repository.VerifyNoOtherCalls();
        _streamingBus.VerifyNoOtherCalls();
    }
}
