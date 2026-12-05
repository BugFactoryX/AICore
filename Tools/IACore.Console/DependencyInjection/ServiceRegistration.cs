using IACore.Console.Clients;
using IACore.Console.Menus;
using Microsoft.Extensions.Configuration;

namespace IACore.Console.DependencyInjection;

internal static class ServiceRegistration
{
    public static ServiceProvider BuildServiceProvider()
    {
        var configuration = AppSettings.Load();
        var services = new ServiceCollection();
        services.AddOptions<LocalizationSettings>()
            .Bind(configuration.GetSection(LocalizationSettings.SectionName), options => options.ErrorOnUnknownConfiguration = true);
        services.AddOptions<ApiSettings>()
            .Bind(configuration.GetRequiredSection(ApiSettings.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(settings => settings.HasLoopbackHttpAddress(), "Api:BaseUrl must be an absolute loopback HTTP address.");

        services.AddHttpClient<ModulesApiClient>((provider, httpClient) =>
        {
            httpClient.BaseAddress = provider.GetRequiredService<IOptions<ApiSettings>>().Value.BaseUrl;
            httpClient.Timeout = TimeSpan.FromSeconds(5);
        });
        services.AddSingleton(provider =>
        {
            var baseUrl = provider.GetRequiredService<IOptions<ApiSettings>>().Value.BaseUrl;
            return new HubConnectionBuilder().WithUrl(new Uri(baseUrl, ApiEndpoints.ChatHub)).Build();
        });
        services.AddTransient<ChatHubClient>();
        services.AddTransient<MainMenu>();

        return services.BuildServiceProvider();
    }
}
