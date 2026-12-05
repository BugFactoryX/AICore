namespace IACore.API.Controllers;

[ApiController]
public sealed class ModulesController(ActiveModuleDto activeModule) : ControllerBase
{
    [HttpGet(ApiEndpoints.ActiveModules)]
    public ActiveModuleDto[] GetActive() => [activeModule];
}
