using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Common.Rop;
using Robalo.Common.Streaming;
using Robalo.Controller.Api.Hypermedia;
using Robalo.Controller.Api.Hypermedia.Resources;
using Robalo.Controller.Api.Responses;
using Robalo.Domain.Models;
using Robalo.Domain.Models.Streaming;
using Robalo.Domain.Repositories;

namespace Robalo.Controller.Api.Controllers;

[ApiController]
[Route("operational-events")]
public class OperationalEventsController : ControllerBase
{
    readonly ILogger _logger;
    readonly IThreadRepository _repository;
    readonly IStreamingBus<OperationalEvent> _streamingBus;

    public OperationalEventsController(
        ILogger logger,
        IThreadRepository repository,
        IStreamingBus<OperationalEvent> streamingBus)
    {
        _logger = logger.ForContext(GetType());
        _repository = repository;
        _streamingBus = streamingBus;
    }

    [HttpGet("")]
    public async Task<IResult> Get([FromQuery(Name = "thread")] string? threadId, CancellationToken cancellationToken)
    {
        return await GetThreadOrNone()
                    .Map(Subscribe);

        IResult Subscribe(Option<ThreadInfo> threadOrNone)
        {
            var result = threadOrNone switch
            {
                Some<ThreadInfo> thread => _streamingBus.Pull(cancellationToken),
                _ => _streamingBus.Pull(cancellationToken)
            };

            return Results.ServerSentEvents(result.Map(s => OperationalEventWrapper.FromEvent(s), cancellationToken));
        }

        async Task<Result<Option<ThreadInfo>, IResult>> GetThreadOrNone()
        {
            if (string.IsNullOrWhiteSpace(threadId))
            {
                return Option<ThreadInfo>.None;
            }

            var threadIdOrNone = ThreadIdentifier.TryGetFromId(threadId);
            if (threadIdOrNone is not Some<ThreadIdentifier> threadIdentifier)
            {
                return Results.NotFound();
            }

            var threadOrNone = await _repository.GetThreadInfo(threadIdentifier, cancellationToken);
            return threadOrNone.HasValue ? threadOrNone : Results.NotFound();
        }
    }
}