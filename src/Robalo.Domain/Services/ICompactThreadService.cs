using Robalo.Domain.Models;

namespace Robalo.Domain.Services;

public interface ICompactThreadService
{
    Task<CompactionResult> CompactThread(Thread thread, CompactionMode compactionMode, CancellationToken cancellationToken);
}