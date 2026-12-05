using Microsoft.AspNetCore.Http;

namespace IACore.API.Controllers;

[ApiController]
public sealed class HealthController : ControllerBase
{
    [HttpGet(ApiEndpoints.Health)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Get() => Ok();
}
