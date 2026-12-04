using Robalo.Domain.Models;

namespace Robalo.Domain.Services;

public interface ICompactionService
{
    Task<CompactionResult> CompactThread(ThreadSnaphot threadSnapshot, CompactionMode compactionMode, CancellationToken cancellationToken);
}