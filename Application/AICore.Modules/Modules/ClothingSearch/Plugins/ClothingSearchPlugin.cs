namespace AICore.Modules.Modules.ClothingSearch.Plugins;

public sealed class ClothingSearchPlugin(ClothingSearchFeature feature, ILogger<ClothingSearchPlugin> logger)
{
    internal Task<ClothingSearchResult> SearchAsync(string input, ClothingIntentResult intent, CancellationToken cancellationToken)
    {
        logger.LogDebug("The clothing search plugin is dispatching the search feature.");
        return feature.SearchAsync(input, intent, cancellationToken);
    }
}
