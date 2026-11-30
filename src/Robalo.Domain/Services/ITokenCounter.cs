using Robalo.Domain.Models;

namespace Robalo.Domain.Services;

public interface ITokenCounter
{
    public double GetContextSize(string model, params IReadOnlyList<ContextMessage> messages);
    public double GetTokenEstimate(string model, ContextMessage message);
}