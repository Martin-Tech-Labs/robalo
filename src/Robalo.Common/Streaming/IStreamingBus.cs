namespace Robalo.Common.Streaming;

public interface IStreamingBus<TEvent> where TEvent : notnull
{
    public IAsyncEnumerable<TEvent> Pull(CancellationToken cancellationToken);
    public Task Push(TEvent e, CancellationToken cancellationToken);
}