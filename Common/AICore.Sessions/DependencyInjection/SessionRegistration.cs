namespace AICore.Sessions.DependencyInjection;

public static class SessionRegistration
{
    private const int MaxStorageTimeoutSeconds = 30;
    private const long MaxTariffRate = 1_000_000_000_000;

    public static void AddSessions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SessionsOptions>()
            .Bind(configuration.GetSection(SessionsOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(options => Enum.IsDefined(options.Scope) && options.StorageTimeoutSeconds is > 0 and <= MaxStorageTimeoutSeconds
                && options.ContextLimitTokens > 0 && ValidBudget(options.Budget) && ValidModels(options.Models),
                "The sessions scope, storage timeout, local budget or model limits are invalid.")
            .ValidateOnStart();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<ISessionStore>(provider => new SqliteSessionStore(provider.GetRequiredService<LocalDataPaths>(),
            provider.GetRequiredService<IOptions<SessionsOptions>>().Value));
        services.AddSingleton(provider => new SessionService(provider.GetRequiredService<ISessionStore>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<IOptions<SessionsOptions>>().Value));
    }

    private static bool ValidBudget(SessionBudgetOptions? budget) => budget is null ||
        (budget.MaxTokens is not <= 0 && budget.BranchMaxTokens is not <= 0 && budget.CostLimitMicros is not <= 0
        && budget.BranchCostLimitMicros is not <= 0
        && (budget.MaxTokens.HasValue || budget.BranchMaxTokens.HasValue || budget.CostLimitMicros.HasValue || budget.BranchCostLimitMicros.HasValue)
        && (budget.CostLimitMicros.HasValue || budget.BranchCostLimitMicros.HasValue
            ? budget.Currency is { } currency && SessionService.IsCurrency(currency) : budget.Currency is null));

    private static bool ValidModels(List<SessionModelOptions> models)
    {
        var connections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models)
        {
            if (string.IsNullOrWhiteSpace(model.ConnectionId) || !connections.Add(model.ConnectionId)
                || string.IsNullOrWhiteSpace(model.Provider) || string.IsNullOrWhiteSpace(model.ModelId)
                || model.MaxOutputTokens <= 0 || model.ContextWindowTokens <= model.MaxOutputTokens
                || !ValidTariff(model.Tariff))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ValidTariff(SessionTariffOptions? tariff) => tariff is null ||
        (!string.IsNullOrWhiteSpace(tariff.Revision) && tariff.Source is { IsAbsoluteUri: true, Scheme: "https", UserInfo: "" }
        && tariff.Currency is { } currency && SessionService.IsCurrency(currency) && tariff.MaxInputTokens > 0
        && tariff.InputMicrosPerMillion is >= 0 and <= MaxTariffRate
        && tariff.CachedInputMicrosPerMillion >= 0 && tariff.CachedInputMicrosPerMillion <= tariff.InputMicrosPerMillion
        && tariff.CacheWriteMicrosPerMillion is >= 0 and <= MaxTariffRate
        && tariff.OutputMicrosPerMillion is >= 0 and <= MaxTariffRate);
}
