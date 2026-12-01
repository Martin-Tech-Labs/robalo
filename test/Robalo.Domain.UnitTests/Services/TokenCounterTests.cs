using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Domain.Models;
using Serilog;

namespace Robalo.Domain.Services.UnitTests;

public class TokenCounterTests
{
    readonly Fixture _fixture = new();
    readonly TokenCounter _sut = new(Log.Logger);

    [Theory]
    [InlineData("model", 32, "test", "model", 32 + 3)]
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
    public void GetTokenEstimate_And_GetContextSize_For1Message_ShouldReturn_ExpectedValue
        (string? messageModel, int? messageTokens, string messageContent, string argumentModel, double expectedResult)
    {
        var message = _fixture.Create<ContextMessage>() with
        {
            Model = messageModel.AsOption(),
            Tokens = messageTokens.AsOption(),
            Content = messageContent,
            PromptTokens = _fixture.Create<int>()
        };

        var tokens = _sut.GetTokenEstimate(argumentModel, message);
        tokens.ShouldBe(expectedResult);

        var size = _sut.GetContextSize(argumentModel, new[] { message });
        size.ShouldBe(expectedResult);
    }


    [Fact]
    public void GetContextSize_ShouldReturn_0_On_EmptyContext()
    {
        var size = _sut.GetContextSize(_fixture.Create<string>(), Array.Empty<ContextMessage>());
        size.ShouldBe(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void GetContextSize_ShouldThrow_On_EmptyModel(string model)
    {
        Should.Throw<ArgumentException>(() => _sut.GetContextSize(model, Array.Empty<ContextMessage>()));
    }

    [Theory]
    [InlineData(new string?[] { "model" }, new int[] { 12 }, new int[] { 13 }, new string[] { "march" }, "model", 12 + 3)]
    [InlineData(new string?[] { "model" }, new int[] { 12 }, new int[] { 13 }, new string[] { "march" }, "model2", 1.25 + 3)]
    [InlineData(new string?[] { "model", null }, new int[] { 12, -1 }, new int[] { 13, -1 }, new string[] { "march", "october" }, "model", 12 + 3 + 1.75 + 3)]
    [InlineData(new string?[] { "model2", null, "model", "model2" }, new int[] { 12, -1, 14, 22 }, new int[] { 13, -1, 25, 12 }, new string[] { "march", "october", "may", "september" }, "model", 25 + 14 + 3 + 2.25 + 3)]
    [InlineData(new string?[] { "model2", null, "model", "model2" }, new int[] { 12, -1, 14, 22 }, new int[] { 13, -1, 25, 12 }, new string[] { "march", "october", "may", "september" }, "model2", 12 + 22 + 3)]
    [InlineData(new string?[] { "model2", null, "model", "model2" }, new int[] { 12, -1, 14, -1 }, new int[] { 13, -1, 25, 12 }, new string[] { "march", "october", "may", "september" }, "model2", 12 + 2.25 + 3)]
    [InlineData(new string?[] { "model", null, "model", null, "model", null, "model" }, new int[] { 12, -1, 14, -1, 27, -1, 24 }, new int[] { 13, -1, 25, -1, 23, -1, -1 }, new string[] { "march", "october", "may", "september", "june", "january", "november" }, "model", 23 + 27 + 3 + 1.75 + 3 + 24 + 3)]
    [InlineData(new string?[] { "model", null, "model", null, "model", null, "model" }, new int[] { 12, -1, 14, -1, 27, -1, -1 }, new int[] { 13, -1, 25, -1, 23, -1, 2 }, new string[] { "march", "october", "may", "september", "june", "january", "november" }, "model", 2 + 3 + 2)]
    public void GetContextSize_ShouldReturn_ExpectedValue
        (string?[] messageModel, int[] messageTokens, int[] messagePromptTokens, string[] messageContent, string argumentModel, double expectedResult)
    {
        var context = new List<ContextMessage>();
        for (var i = 0; i < messageModel.Length; i++)
        {
            var message = _fixture.Create<ContextMessage>() with
            {
                Model = messageModel[i].AsOption(),
                Tokens = messageTokens[i] == -1 ? None.Default : messageTokens[i],
                PromptTokens = messagePromptTokens[i] == -1 ? None.Default : messagePromptTokens[i],
                Content = messageContent[i],
            };
            context.Add(message);
        }

        var result = _sut.GetContextSize(argumentModel, context);
        result.ShouldBe(expectedResult);
    }
}