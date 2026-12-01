using Robalo.Common.Extensions;
using Robalo.Domain.Models;
using Serilog;

namespace Robalo.Domain.Services.UnitTests;

public class TokenCounterTests
{
    readonly Fixture _fixture = new();
    readonly TokenCounter _sut = new(Log.Logger);

    [Theory]
    [InlineData("model", 32, "test", "model", 32)]
    [InlineData(null, 32, "test", "model", 4)]
    [InlineData("model2", 32, "test", "model", 4)]
    [InlineData("model", null, "test", "model", 4)]
    [InlineData("model", null, "test2", "model", 4.25)]
    [InlineData("model", null, "test23", "model", 4.5)]
    [InlineData("model", null, "test234", "model", 4.75)]
    [InlineData("model", null, "test2345", "model", 5)]
    [InlineData("model", null, "tes", "model", 3.75)]
    [InlineData("model", null, "te", "model", 3.5)]
    [InlineData("model", null, "t", "model", 3.25)]
    [InlineData("model", null, "", "model", 3)]
    public void GetTokenEstimate(string? messageModel, int? messageTokens, string messageContent, string argumentModel, double expectedResult)
    {
        var message = _fixture.Create<ContextMessage>() with
        {
            Model = messageModel.AsOption(),
            Tokens = messageTokens.AsOption(),
            Content = messageContent
        };
        var tokens = _sut.GetTokenEstimate(argumentModel, message);
        tokens.ShouldBe(expectedResult);
    }
}