namespace AICore.API.Controllers;

[ApiController]
[Route(ApiEndpoints.Sessions)]
[Authorize(Policy = SessionAuthenticationHandler.PolicyName)]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[SessionErrors]
public sealed class SessionsController(SessionService sessions) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<SessionDetailDto>(StatusCodes.Status201Created)]
    public ActionResult<SessionDetailDto> Create(CreateSessionRequestDto request, CancellationToken cancellationToken)
    {
        var created = sessions.Create(request, Messages.Get(LocalizationKeys.SessionUntitled), cancellationToken);
        return created.Created
            ? Created($"{ApiEndpoints.Sessions}/{created.Detail.Session.SessionId:D}", created.Detail)
            : Ok(created.Detail);
    }

    [HttpGet]
    public ActionResult<SessionListDto> List([FromQuery] SessionStatus? status, [FromQuery] string? cursor,
        [FromQuery] int? limit, CancellationToken cancellationToken) =>
        Ok(sessions.List(status, cursor, limit, cancellationToken));

    [HttpGet("{sessionId:guid}")]
    public ActionResult<SessionDetailDto> Get(Guid sessionId, CancellationToken cancellationToken) =>
        Ok(sessions.Get(sessionId, cancellationToken));

    [HttpPatch("{sessionId:guid}")]
    public ActionResult<SessionDetailDto> Update(Guid sessionId, UpdateSessionRequestDto request, CancellationToken cancellationToken) =>
        Ok(sessions.Update(sessionId, request, cancellationToken));

    [HttpDelete("{sessionId:guid}")]
    public IActionResult Delete(Guid sessionId, [FromQuery] long expectedVersion, CancellationToken cancellationToken)
    {
        sessions.Delete(sessionId, expectedVersion, cancellationToken);
        return NoContent();
    }

    [HttpGet("{sessionId:guid}/histories/{historyId:guid}/entries")]
    public ActionResult<HistoryPageDto> GetEntries(Guid sessionId, Guid historyId, [FromQuery] long? cursor,
        [FromQuery] int? limit, CancellationToken cancellationToken) =>
        Ok(sessions.GetEntries(sessionId, historyId, cursor, limit, cancellationToken));

    [HttpGet("{sessionId:guid}/usage")]
    public ActionResult<SessionUsageDto> GetUsage(Guid sessionId, [FromQuery] Guid? historyId, CancellationToken cancellationToken) =>
        Ok(sessions.GetUsage(sessionId, historyId, cancellationToken));

    [HttpGet("{sessionId:guid}/turns/{requestId:guid}")]
    public ActionResult<ChatTurnDetailDto> GetTurn(Guid sessionId, Guid requestId, CancellationToken cancellationToken) =>
        Ok(sessions.GetTurn(sessionId, requestId, cancellationToken, includeBenchmarkUsage: true));
}

internal sealed class SessionErrorsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not SessionException failure)
        {
            return;
        }

        var status = failure.Code switch
        {
            SessionErrorCode.InvalidRequest => StatusCodes.Status400BadRequest,
            SessionErrorCode.NotFound => StatusCodes.Status404NotFound,
            SessionErrorCode.Conflict or SessionErrorCode.Archived => StatusCodes.Status409Conflict,
            SessionErrorCode.StorageUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError
        };
        context.Result = new ObjectResult(new SessionErrorDto(failure.Code)) { StatusCode = status };
    }
}
