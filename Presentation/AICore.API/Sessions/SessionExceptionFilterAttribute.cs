namespace AICore.API.Sessions;

internal sealed class SessionExceptionFilterAttribute : ExceptionFilterAttribute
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
