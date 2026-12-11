namespace AICore.API.Controllers;

[ApiController]
public sealed class ModulesController(IReadOnlyList<IChatModule> activeModules) : ControllerBase
{
    [HttpGet(ApiEndpoints.ActiveModules)]
    public async Task<ActiveModuleDto[]> GetActiveAsync(CancellationToken cancellationToken)
    {
        var modules = new List<ActiveModuleDto>(activeModules.Count);
        foreach (var module in activeModules)
        {
            modules.Add(await module.DescribeAsync(cancellationToken));
        }

        return modules.ToArray();
    }
}
