using IACore.Modules.Mappers;
using IACore.Modules.Modules.ClothingSearch.Plugins;

namespace IACore.Modules.Modules.ClothingSearch;

public sealed class ClothingSearchModule(ILLMClient llmClient, ClothingSearchPlugin plugin) : IChatModule
{
    public const string ModuleId = "ClothingSearch";

    private static readonly string PromptPath = Path.Combine(
        AppContext.BaseDirectory, "Modules", "ClothingSearch", "Prompts", "clothing-search.system-prompt.md");

    public string Id => ModuleId;

    public async Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, CancellationToken cancellationToken)
    {
        var systemPrompt = await File.ReadAllTextAsync(PromptPath, cancellationToken);
        if (string.IsNullOrWhiteSpace(systemPrompt))
        {
            throw new InvalidOperationException("A ClothingSearch rendszerpromptja üres.");
        }

        var catalogContext = $"{systemPrompt.TrimEnd()}\n\n## Fiktív katalógus\n{plugin.GetCatalog()}";
        var response = await llmClient.ChatAsync(prompt.ToDto(catalogContext), cancellationToken);
        return response.ToDto();
    }
}
