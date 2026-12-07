namespace AICore.API.Commands.ChatGpt;

internal static class ChatGptCommands
{
    public static string GetFailureMessage(ChatGptAuthenticationError error) => Messages.Get(error switch
    {
        ChatGptAuthenticationError.AlreadySignedIn => LocalizationKeys.ChatGptAlreadySignedIn,
        ChatGptAuthenticationError.ConsentRequired => LocalizationKeys.ChatGptConsentRequired,
        ChatGptAuthenticationError.SignInRequired => LocalizationKeys.ChatGptSignInRequired,
        ChatGptAuthenticationError.SessionExpired => LocalizationKeys.ChatGptSessionExpired,
        ChatGptAuthenticationError.AuthorizationDeclined => LocalizationKeys.ChatGptAuthorizationDeclined,
        ChatGptAuthenticationError.AuthorizationExpired => LocalizationKeys.ChatGptAuthorizationExpired,
        ChatGptAuthenticationError.BrowserUnavailable => LocalizationKeys.ChatGptBrowserUnavailable,
        _ => LocalizationKeys.RequestFailed
    });

    public static async Task<int> ExecuteAsync(IServiceProvider services, ApiCommandKind kind, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case ApiCommandKind.ChatGptModels:
                var connectionId = services.GetRequiredService<ActiveModuleOptions>().ConnectionId;
                var factory = services.GetRequiredService<LLMClientFactory>();
                if (!factory.GetConnection(connectionId).UseChatGPT || factory.Resolve(connectionId) is not OpenAiClient openAi)
                {
                    Console.Error.WriteLine(Messages.Get(LocalizationKeys.ChatGptConnectionRequired));
                    return 1;
                }

                var models = await openAi.ListModelsAsync(cancellationToken);
                foreach (var model in models)
                {
                    Console.WriteLine($"{model.Id}\t{model.DisplayName}");
                }

                return 0;
            case ApiCommandKind.ChatGptLogout:
                var signOut = await services.GetRequiredService<ChatGptAuthentication>().SignOutAsync(cancellationToken);
                Console.WriteLine(Messages.Get(signOut.RevocationConfirmed
                    ? LocalizationKeys.ChatGptSignedOut : LocalizationKeys.ChatGptRevocationUnconfirmed));
                return signOut.RevocationConfirmed ? 0 : 1;
            case ApiCommandKind.ChatGptLogin or ApiCommandKind.ChatGptConsent or ApiCommandKind.ChatGptDifferentAccount:
                Console.WriteLine(Messages.Get(LocalizationKeys.ChatGptContinueInBrowser));
                var account = await services.GetRequiredService<ChatGptAuthentication>()
                    .SignInAsync(kind == ApiCommandKind.ChatGptDifferentAccount, kind == ApiCommandKind.ChatGptConsent, cancellationToken);
                if (!account.IsSignedIn)
                {
                    throw new ChatGptAuthenticationException(ChatGptAuthenticationError.SignInRequired);
                }

                Console.WriteLine(Messages.Get(LocalizationKeys.ChatGptSignedIn));
                return 0;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
