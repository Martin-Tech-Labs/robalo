using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Serilog;

namespace Robalo.Common.Streaming;

public sealed class StreamingBus<TEvent> : IStreamingBus<TEvent> where TEvent : notnull
{
    readonly ILogger _logger;
    readonly ConcurrentDictionary<Guid, ChannelWriter<TEvent>> _channels = new();
    public StreamingBus(ILogger logger)
    {
        _logger = logger.ForContext(GetType());
    }

    public async IAsyncEnumerable<TEvent> Pull([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            throw new ArgumentException("Must be cancellable", nameof(cancellationToken));
        }

        var channel = Channel.CreateUnbounded<TEvent>();
        var id = Guid.NewGuid();
        _channels[id] = channel;

        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
        }
        finally
        {
            _channels.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }

    public async Task Push(TEvent e, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            throw new ArgumentException("Must be cancellable", nameof(cancellationToken));
        }

        foreach (var channel in _channels.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await channel.WriteAsync(e, cancellationToken);
            }
            catch (ChannelClosedException)
            {
            }
        }
    }
}