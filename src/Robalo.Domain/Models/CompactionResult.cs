namespace Robalo.Domain.Models;

public sealed record NoCompactionNecessary;
public sealed record CompactionSucceeded;

public readonly union CompactionResult(NoCompactionNecessary, CompactionSucceeded);