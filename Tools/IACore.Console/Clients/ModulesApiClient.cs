using System.Net.Http.Json;

namespace IACore.Console.Clients;

internal sealed class ModulesApiClient(HttpClient httpClient)
{
    public async Task<ActiveModuleDto> GetActiveModuleAsync(CancellationToken cancellationToken)
    {
        var modules = await httpClient.GetFromJsonAsync<ActiveModuleDto[]>(ApiEndpoints.ActiveModules, cancellationToken);
        return modules is [ActiveModuleDto module]
            ? module
            : throw new JsonException("The API did not return one active module.");
    }
}
