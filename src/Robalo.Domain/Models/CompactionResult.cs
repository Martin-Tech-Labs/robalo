namespace Robalo.Domain.Models;

public sealed record CompactionSkipped;
public sealed record CompactionSucceeded;
public sealed record CompactionFailed;

public readonly union CompactionResult(CompactionSkipped, CompactionSucceeded, CompactionFailed)
{
    public static CompactionResult Skipped { get; } = new CompactionSkipped();
    public static CompactionResult Succeeded { get; } = new CompactionSucceeded();
    public static CompactionResult Failed { get; } = new CompactionFailed();
}