using IACore.Modules.Configurations;

namespace IACore.Modules.Orchestration;

public sealed class PromptOrchestrator(IEnumerable<IChatModule> modules, ActiveModulesConfiguration configuration)
{
    private readonly IChatModule _activeModule = modules.SingleOrDefault(module =>
        string.Equals(module.Id, configuration.Chat[0].Id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ActiveModulesConfigurationException("ActiveModules.NotRegistered");

    public string ActiveModuleId => _activeModule.Id;

    public Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, CancellationToken cancellationToken)
    {
        return _activeModule.ExecuteAsync(prompt, cancellationToken);
    }
}
