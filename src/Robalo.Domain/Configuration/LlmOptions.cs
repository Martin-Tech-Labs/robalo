using System.Diagnostics.CodeAnalysis;
using Robalo.Common.Extensions;

namespace Robalo.Domain.Configuration;

public sealed record LlmOptions
{
    public Uri? Endpoint { get; set; }
    public int ContextSize { get; set; }
    public string? Model { get; set; }
    public string? Key { get; set; }

    public LlmSettings AsSettings()
    {
        Verify();
        return new LlmSettings(Endpoint!, Model, Key);
    }

    public LlmOptions ToSafeOptions() => this with { Key = "<hidden>" };

    [MemberNotNull(nameof(Model))]
    [MemberNotNull(nameof(Key))]
    [MemberNotNull(nameof(Endpoint))]
    public void Verify()
    {
        if (Endpoint is null || !Endpoint.IsAbsoluteUri)
        {
            throw new InvalidOperationException($"{nameof(Endpoint)} must be provided and be an absolute URI");
        }

        if (string.IsNullOrWhiteSpace(Model))
        {
            throw new InvalidOperationException($"{nameof(Model)} must be provided");
        }

        if (string.IsNullOrWhiteSpace(Key))
        {
            throw new InvalidOperationException($"{nameof(Key)} must be provided");
        }

        const int minContextSize = 4 * 1024, maxContextSize = 100 * 1024 * 1024;

        if (ContextSize < minContextSize || ContextSize > maxContextSize)
        {
            throw new InvalidOperationException($"{nameof(ContextSize)} must be provided and lie between {minContextSize} and {maxContextSize}");
        }
    }
}