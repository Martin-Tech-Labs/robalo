#pragma warning disable OPENAI001,SCME0001,CC019

using System.ClientModel;
using System.Diagnostics;
using OpenAI;
using OpenAI.Chat;
using Robalo.Common.Configuration;
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Domain.Clients.Models;
using Serilog;

namespace Robalo.Domain.Clients;

public sealed class LlmClient : ILlmClient
{
    readonly ILogger _logger;
    readonly ISmart<ChatClient> _chatClient;

    public LlmClient(ILogger logger, ISmart<ChatClient> chatClient)
    {
        _logger = logger.ForContext(GetType());
        _chatClient = chatClient;
    }

    public async Task<ServiceResult<LlmResponse, ClientError>> GetResponse(LlmRequest request, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.Messages.Length, 0, nameof(request.Messages));
        if (request.TokenLimit is Some<int> value)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value.Value, 1, nameof(request.TokenLimit));
        }
        try
        {
            var stopwatch = Stopwatch.StartNew();

            var chatClient = _chatClient.Value;

            var response = await chatClient.CompleteChatAsync(
                messages: request.Messages.Select(ThreadMessage.ToChatMessage),
                options: request.TokenLimit switch
                {
                    Some<int> tokenLimit => CreateOptions(tokenLimit, chatClient.Endpoint),
                    _ => null
                },
                cancellationToken: cancellationToken);

            stopwatch.Stop();

            var text = string.Concat(response.Value.Content.Select(c => c.Text));
            var completion = response.Value;

            _logger.Information(
                "LLM response ({ElapsedMilliseconds} ms): FinishReason={FinishReason}, InputTokens={InputTokens}, OutputTokens={OutputTokens}, ContentParts={ContentParts}, TextLength={TextLength}",
                stopwatch.ElapsedMilliseconds,
                completion.FinishReason,
                completion.Usage?.InputTokenCount,
                completion.Usage?.OutputTokenCount,
                completion.Content.Count,
                text.Length);

            if (string.IsNullOrWhiteSpace(text))
            {
                _logger.Error("LLM responded with empty content.");
                return new ServiceError();
            }
            return new LlmResponse(text, new LlmMetadata(
                Endpoint: chatClient.Endpoint,
                Model: chatClient.Model,
                InputTokens: (completion.Usage?.InputTokenCount).SomeIf(v => v > 0),
                OutputTokens: (completion.Usage?.OutputTokenCount).SomeIf(v => v > 0),
                IsCutOff: completion.FinishReason is ChatFinishReason.Length or ChatFinishReason.ContentFilter));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // Preserve caller cancellation.
        }
        catch (ClientResultException ex) when (ex.Status is 401)
        {
            _logger.Error(ex, "LLM request failed with Unauthorized error with status {Status}", ex.Status);
            return ClientError.AsUnauthorized();
        }
        catch (ClientResultException ex) when (ex.Status is 403)
        {
            _logger.Error(ex, "LLM request failed with Forbidden error with status {Status}", ex.Status);
            return ClientError.AsForbidden();
        }
        catch (ClientResultException ex) when (ex.Status is 404)
        {
            _logger.Error(ex, "LLM request failed with NotFound error with status {Status}", ex.Status);
            return ClientError.AsNotFound();
        }
        catch (ClientResultException ex)
        {
            _logger.Error(ex, "LLM request failed with status {Status}", ex.Status);
            return new ServiceError();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Unexpected failure calling the LLM");
            return new UnexpectedError();
        }
    }

    static ChatCompletionOptions CreateOptions(int maxTokenLimit, Uri endpoint)
    {
        if (string.Equals(endpoint.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase))
        {
            return new ChatCompletionOptions
            {
                MaxOutputTokenCount = maxTokenLimit
            };
        }
        var options = new ChatCompletionOptions();

        //Ollama expects max_tokens 
        options.Patch.Set("$.max_tokens"u8, maxTokenLimit);
        return options;
    }
}