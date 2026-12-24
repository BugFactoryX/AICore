namespace AICore.API.Sessions;

internal static class SessionAccessRegistration
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<LocalSessionHost>();
        services.AddHostedService(provider => provider.GetRequiredService<LocalSessionHost>());
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(
            SessionAuthenticationHandler.SchemeName, configureOptions: null);
        services.AddAuthorizationBuilder().AddPolicy(SessionAuthenticationHandler.PolicyName, policy => policy
            .AddAuthenticationSchemes(SessionAuthenticationHandler.SchemeName).RequireAuthenticatedUser());
    }
}
