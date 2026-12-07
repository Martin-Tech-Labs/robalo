using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Moq;
using Robalo.Common.Models;
using Robalo.Domain.Models;
using Shouldly;

namespace Robalo.Tests.Common;

public static class AssertionExtensions
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ShouldBeEquivalentToWithGivenMessageIds(
        this IEnumerable<Message> actual,
        IEnumerable<Message> expected,
        IReadOnlyList<MessageIdentifier> messageIds,
        string? customMessage = null)
    {

        var newExpected = expected.ToList();
        for (var i = 0; i < newExpected.Count; i++)
        {
            newExpected[i] = newExpected[i] with { MessageId = messageIds[newExpected[i].Number - 1] };
        }

        actual.ToList().ShouldBeEquivalentTo(newExpected);
    }

    public static async Task ShouldBeNone<T>(this Task<Option<T>> actual) where T : notnull
    {
        (await actual).ShouldBeNone();
    }


    public static void ShouldBe<T>(
        this T actual,
        Option<T> expected) where T : notnull
    {
        (actual == expected).ShouldBeTrue(
            $"Expected {actual} to equal {expected}.");
    }

    public static void ShouldBe<T>(
        this Option<T> actual,
        T expected) where T : notnull
    {
        (actual == expected).ShouldBeTrue(
            $"Expected {actual} to equal {expected}.");
    }


    public static void ShouldBeNone<T>(this Option<T> value) where T : notnull
    {
        (value is None).ShouldBeTrue($"Expected {value} to be None");
    }

    public static void ShouldBeSome<T>(this Option<T> value) where T : notnull
    {
        (value is Some<T>).ShouldBeTrue($"Expected {value} to be Some");
    }

    extension(It)
    {
        public static Option<TValue> IsNone<TValue>() where TValue : notnull =>
            It.Is<Option<TValue>>(o => o.IsNone);
    }
}