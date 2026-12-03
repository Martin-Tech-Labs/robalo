using Robalo.Common.Sychronization;
using Robalo.Domain.Models;

namespace Robalo.Domain.Synchronization;

public interface IThreadSynchronizer : ISynchronizer<ThreadIdentifier, CriticalSection>
{ }