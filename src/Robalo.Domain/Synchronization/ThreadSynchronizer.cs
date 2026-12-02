using Robalo.Common.Sychronization;
using Robalo.Domain.Models;

namespace Robalo.Domain.Synchronization;

public sealed class ThreadSynchronizer : Synchronizer<ThreadIdentifier, CrticialSection>, IThreadSynchronizer
{
}