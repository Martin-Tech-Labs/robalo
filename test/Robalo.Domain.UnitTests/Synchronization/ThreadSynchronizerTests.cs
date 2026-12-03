using System.Diagnostics.Metrics;
using Robalo.Common.Sychronization;
using Robalo.Domain.Models;
using Robalo.Domain.Synchronization;

namespace Robalo.Common.UnitTests.Synchronization;

public class ThreadSynchronizerTests : IDisposable
{
    readonly Fixture _fixture = new();
    readonly ThreadSynchronizer _sut = new();
    [Fact]
    public async Task Synchronizer_Should_Correctly_Serialize_Requests()
    {
        int counter1 = 0, counter2 = 0, counter3 = 0, counter4 = 0, counter5 = 0;
        var id1 = ThreadIdentifier.NewIdentifier();
        var id2 = ThreadIdentifier.NewIdentifier();

        var action1 = async () =>
        {
            using (await _sut.Enter(id1, TestContext.Current.CancellationToken))
            {
                var value = counter1;
                await Task.Delay(Random.Shared.Next(5, 100));
                counter1 = value + 1;
            }
        };
        var action2 = async () =>
        {
            using (await _sut.Enter(id2, CriticalSection.Compaction, TestContext.Current.CancellationToken))
            {
                var value = counter2;
                await Task.Delay(Random.Shared.Next(5, 100));
                counter2 = value + 1;
            }
        };

        var action3 = async () =>
        {
            using (await _sut.Enter(id2, CriticalSection.Compaction, TestContext.Current.CancellationToken))
            {
                var value = counter3;
                await Task.Delay(Random.Shared.Next(5, 100));
                counter3 = value + 1;
            }
        };

        var action4 = async () =>
        {
            using (await _sut.Enter(id2, CriticalSection.Answer, TestContext.Current.CancellationToken))
            {
                var value = counter4;
                await Task.Delay(Random.Shared.Next(5, 100));
                counter4 = value + 1;
            }
        };

        var action5 = async () =>
        {
            using (await _sut.Enter(id2, TestContext.Current.CancellationToken))
            {
                var value = counter5;
                await Task.Delay(Random.Shared.Next(5, 100));
                counter5 = value + 1;
            }
        };

        var tasks1 = Enumerable.Range(1, 10).Select(_ => Task.Run(action1));
        var tasks2 = Enumerable.Range(1, 12).Select(_ => Task.Run(action2));
        var tasks3 = Enumerable.Range(1, 14).Select(_ => Task.Run(action3));
        var tasks4 = Enumerable.Range(1, 16).Select(_ => Task.Run(action4));
        var tasks5 = Enumerable.Range(1, 9).Select(_ => Task.Run(action5));

        await Task.WhenAll([.. tasks1, .. tasks2, .. tasks3, .. tasks4, .. tasks5]);
        counter1.ShouldBe(10);
        counter2.ShouldBe(12);
        counter3.ShouldBe(14);
        counter4.ShouldBe(16);
        counter5.ShouldBe(9);
    }

    [Fact]
    public async Task Synchronizer_ShouldNot_Allow_Locks_With_Same_ReconstructedThreadId()
    {
        var idString = ThreadIdentifier.NewIdentifier().IdString;
        using var lock1 = await _sut.Enter(ThreadIdentifier.FromIdString(idString), TestContext.Current.CancellationToken);
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(100);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.Enter(ThreadIdentifier.FromIdString(idString), cts.Token));
    }

    public void Dispose()
    {
        _sut.Dispose();
        GC.SuppressFinalize(this);
    }
}