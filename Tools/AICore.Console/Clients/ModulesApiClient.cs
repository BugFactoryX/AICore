namespace AICore.Console.Clients;

internal sealed class ModulesApiClient(HttpClient httpClient)
{
    public async Task<ActiveModuleDto[]> GetActiveModulesAsync(CancellationToken cancellationToken)
    {
        var modules = await httpClient.GetFromJsonAsync<ActiveModuleDto[]>(ApiEndpoints.ActiveModules, cancellationToken);
        if (modules is not { Length: > 0 } || modules.Any(module => module is null || string.IsNullOrWhiteSpace(module.ModuleId)
            || string.IsNullOrWhiteSpace(module.Provider) || string.IsNullOrWhiteSpace(module.ModelId))
            || modules.Select(module => module.ModuleId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != modules.Length)
        {
            throw new JsonException("The API did not return valid active chat modules.");
        }

        return modules;
    }
}
