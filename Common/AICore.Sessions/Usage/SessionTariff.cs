namespace AICore.Sessions.Usage;

public sealed class SessionTariff(SessionTariffOptions options)
{
    private const int TokensPerMillion = 1_000_000;

    public string Revision => options.Revision;
    public int MaxInputTokens => options.MaxInputTokens;

    public SessionMoneyDto? Estimate(ModelTokensDto tokens)
    {
        if (tokens.Input is not { } input || tokens.Output is not { } output || input > MaxInputTokens)
        {
            return null;
        }

        var cached = tokens.CachedInput ?? 0;
        var written = tokens.CacheWriteInput ?? input - cached;
        var uncachedRate = options.InputMicrosPerMillion;
        var writeRate = tokens.CacheWriteInput.HasValue ? options.CacheWriteMicrosPerMillion
            : Math.Max(uncachedRate, options.CacheWriteMicrosPerMillion);
        var total = (input - cached - written) * (decimal)uncachedRate + cached * (decimal)options.CachedInputMicrosPerMillion
            + written * (decimal)writeRate + output * (decimal)options.OutputMicrosPerMillion;
        var micros = decimal.Ceiling(total / TokensPerMillion);
        return micros <= long.MaxValue ? new SessionMoneyDto(options.Currency, (long)micros) : null;
    }
}

public sealed record SessionModelPolicy(int ContextWindowTokens, int MaxOutputTokens, SessionTariff? Tariff);
