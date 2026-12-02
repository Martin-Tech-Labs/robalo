namespace Robalo.Common.Sychronization;

public interface ISynchronizer<TResource, TSection> : IDisposable
    where TResource : notnull
    where TSection : notnull
{
    public Task<IDisposable> Enter(TResource resourceId, CancellationToken cancellationToken);
    public Task<IDisposable> Enter(TResource resourceId, TSection section, CancellationToken cancellationToken);
}