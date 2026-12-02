using System.Collections.Concurrent;
using Robalo.Common.Models;

namespace Robalo.Common.Sychronization;

public class Synchronizer<TResource, TSection> : ISynchronizer<TResource, TSection>
    where TResource : notnull
    where TSection : notnull
{
    sealed record ResourceWithSection(TResource Resource, Option<TSection> Section);

    readonly ConcurrentDictionary<ResourceWithSection, Lazy<SemaphoreWrapper>> _semaphores = new();
    public Task<IDisposable> Enter(TResource resource, CancellationToken cancellationToken) =>
         Enter(new ResourceWithSection(resource, None.Default), cancellationToken);

    public Task<IDisposable> Enter(TResource resource, TSection section, CancellationToken cancellationToken) =>
         Enter(new ResourceWithSection(resource, section), cancellationToken);

    Task<IDisposable> Enter(ResourceWithSection resourceWithSection, CancellationToken cancellationToken)
    {
        var semaphore = _semaphores
             .GetOrAdd(resourceWithSection, threadId => new Lazy<SemaphoreWrapper>(() => new SemaphoreWrapper(new SemaphoreSlim(1, 1))));

        return semaphore.Value.Wait(cancellationToken);
    }

    public void Dispose()
    {
        var values = _semaphores.Values;
        foreach (var semaphore in values.Where(s => s.IsValueCreated))
        {
            semaphore.Value.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}