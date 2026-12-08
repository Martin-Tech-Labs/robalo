using Robalo.Common.Streaming;
using Serilog;
using Xunit.Runner.Common;

namespace Robalo.Common.UnitTests.Streaming;

public class StreamingBusTests
{
    readonly StreamingBus<int> _sut = new(Log.Logger);
    readonly Fixture _fixture = new();

    [Fact]
    public async Task Push_ShouldDeliverEventsInOrder_ToEachSubscriber()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        int[] events = [_fixture.Create<int>(), _fixture.Create<int>(), _fixture.Create<int>()];
        var firstSubscriber = _sut.Pull(timeout.Token).Take(events.Length).ToListAsync(timeout.Token);
        var secondSubscriber = _sut.Pull(timeout.Token).Take(events.Length).ToListAsync(timeout.Token);

        foreach (var evt in events)
        {
            await _sut.Push(evt, timeout.Token);
        }

        (await firstSubscriber).ShouldBe(events);
        (await secondSubscriber).ShouldBe(events);
    }

    [Fact]
    public async Task Pull_ShouldReceiveOnlyEventsPublishedAfterSubscription()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        var event1 = _fixture.Create<int>();
        var event2 = _fixture.Create<int>();

        var firstSubscriber = _sut.Pull(timeout.Token).Take(2).ToListAsync(timeout.Token);
        await _sut.Push(event1, timeout.Token);

        var lateSubscriber = _sut.Pull(timeout.Token).Take(1).ToListAsync(timeout.Token);
        await _sut.Push(event2, timeout.Token);

        (await firstSubscriber).ShouldBe([event1, event2]);
        (await lateSubscriber).ShouldBe([event2]);
    }

    [Fact]
    public async Task Pull_ShouldKeepDeliveringEvents_AfterAnotherSubscriberDisconnects()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        var activeSubscriber = _sut.Pull(timeout.Token).Take(2).ToListAsync(timeout.Token);
        var disconnectingSubscriber = ReadOneEvent();

        var event1 = _fixture.Create<int>();
        var event2 = _fixture.Create<int>();

        await _sut.Push(event1, timeout.Token);
        (await disconnectingSubscriber).ShouldBe(event1);

        await _sut.Push(event2, timeout.Token);

        (await activeSubscriber).ShouldBe([event1, event2]);

        async Task<int> ReadOneEvent()
        {
            int? eventToReturn = default;
            await foreach (var evt in _sut.Pull(timeout.Token))
            {
                eventToReturn = evt;
                break;
            }

            return eventToReturn!.Value;

        }
    }

    [Fact]
    public async Task Pull_ShouldCancelOneSubscription_WhileOtherSubscribersKeepReceivingEvents()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);

        var canceledSubscriber = _sut.Pull(cancellation.Token).ToListAsync(cancellation.Token);
        var activeSubscriber = _sut.Pull(timeout.Token).Take(1).ToListAsync(timeout.Token);

        await cancellation.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () => await canceledSubscriber);

        var event1 = _fixture.Create<int>();

        await _sut.Push(event1, timeout.Token);

        (await activeSubscriber).ShouldBe([event1]);
    }
}
