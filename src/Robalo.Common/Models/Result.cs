namespace Robalo.Common.Models;

public sealed record Created;
public sealed record Updated;
public sealed record NoChanges;
public sealed record ConcurrencyConflict;
public sealed record NotFound;
public struct Failure;
public struct Success;

public readonly union UpdateResult(Created, Updated, NoChanges, ConcurrencyConflict);
public readonly union SuccessOrNotFound(Success, NotFound);
public readonly union SuccessOrFailure(Success, Failure)
{
    public static SuccessOrFailure AsSuccess() => new Success();
    public static SuccessOrFailure AsFailure() => new Failure();
}