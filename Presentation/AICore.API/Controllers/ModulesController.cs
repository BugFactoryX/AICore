namespace AICore.API.Controllers;

[ApiController]
public sealed class ModulesController(ActiveModuleDto[] activeModules) : ControllerBase
{
    [HttpGet(ApiEndpoints.ActiveModules)]
    public ActiveModuleDto[] GetActive() => activeModules;
}
