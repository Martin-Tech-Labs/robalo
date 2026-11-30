using Robalo.Domain.Models;

namespace Robalo.Domain.Services;

public interface ICompactThreadService
{
    Task<CompactionResult> CompactAndRefreshThread(Thread thread, CancellationToken cancellationToken);
}