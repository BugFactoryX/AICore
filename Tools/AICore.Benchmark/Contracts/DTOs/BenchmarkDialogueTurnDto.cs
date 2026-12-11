namespace AICore.Benchmark.Contracts.DTOs;

public enum BenchmarkHistoryAction
{
    Continue,
    Branch,
    Main
}

public enum BenchmarkSearchIntent
{
    Search,
    Conversation,
    Clarification,
    InvalidCriteria,
    PageUnavailable
}

public sealed record BenchmarkExpectedProductDto(string Id, string[] Skus);

public sealed record BenchmarkSearchExpectationDto(BenchmarkSearchIntent Intent, ClothingSearchCriteriaDto? Criteria = null,
    BenchmarkExpectedProductDto[]? Products = null, long? Total = null, int Offset = 0);

public sealed record BenchmarkDialogueTurnDto(string Prompt, BenchmarkSearchExpectationDto Expected,
    BenchmarkHistoryAction History = BenchmarkHistoryAction.Continue, bool Reopen = false)
{
    [JsonIgnore]
    internal bool IsPageRequest => string.Equals(Prompt, ClothingSearchPageDto.NextPageCommand, StringComparison.Ordinal);
}

public sealed record BenchmarkCatalogDto(string IndexName, long MaximumSequenceNumber, string SeedFingerprint);
