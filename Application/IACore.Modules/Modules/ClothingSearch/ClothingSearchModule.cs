namespace IACore.Modules.Modules.ClothingSearch;

public sealed class ClothingSearchModule(ILLMClient llmClient, ClothingCatalog catalog) : IChatModule
{
    public const string ModuleId = "ClothingSearch";

    private static readonly string PromptPath = Path.Combine(
        AppContext.BaseDirectory, "Modules", "ClothingSearch", "Prompts", "clothing-search.system-prompt.md");

    public string Id => ModuleId;

    public async Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, CancellationToken cancellationToken)
    {
        var systemPrompt = (await File.ReadAllTextAsync(PromptPath, cancellationToken)).TrimEnd();
        if (string.IsNullOrWhiteSpace(systemPrompt))
        {
            throw new InvalidOperationException("A ClothingSearch rendszerpromptja üres.");
        }

        if (prompt.Text.StartsWith(ClothingExtraction.Command, StringComparison.Ordinal))
        {
            return await ClothingExtraction.ExecuteAsync(llmClient, catalog, prompt.Text[ClothingExtraction.Command.Length..],
                systemPrompt, cancellationToken);
        }

        var catalogContext = $"{systemPrompt}\n\n## Fiktív katalógus\n{catalog.GetCatalog()}";
        var response = await llmClient.ChatAsync(prompt.ToDto(catalogContext), cancellationToken);
        return response.ToDto();
    }
}
