namespace AICore.MCP.Tools;

[McpServerToolType]
public sealed class BenchmarkTools(BenchmarkRunService benchmark)
{
    private const string ApprovedRunIdVariable = "AICORE_MCP_APPROVED_RUN_ID";
    private const string ApprovedProfileVariable = "AICORE_MCP_APPROVED_PROFILE";

    [McpServerTool(Name = "list_benchmarks", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List approved benchmark profiles, execution limits, and model-call plans for v2 profiles.")]
    public async Task<BenchmarkProfilesDto> ListAsync(CancellationToken cancellationToken)
    {
        var profiles = await ToToolResponseAsync(benchmark.ListBenchmarksAsync(cancellationToken));
        var results = new BenchmarkProfileDto[profiles.Length];
        for (var index = 0; index < profiles.Length; index++)
        {
            var profile = profiles[index];
            var plan = await ToToolResponseAsync(benchmark.GetProfilePlanAsync(profile.Id, cancellationToken));
            results[index] = new BenchmarkProfileDto(profile.Id, profile.ModuleId, profile.DatasetId,
                profile.MaxParallelism, profile.WarmupRequests, profile.Repetitions, profile.ConnectionTimeoutSeconds,
                profile.CaseTimeoutSeconds, profile.RunTimeoutSeconds)
            { Plan = plan };
        }

        return new BenchmarkProfilesDto(results);
    }

    [McpServerTool(Name = "start_benchmark", Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Start a benchmark and return its run ID. It may send prompts to the configured external LLM and incur costs.")]
    public Task<BenchmarkRunStatusDto> StartAsync([Description("Profile ID from list_benchmarks.")] string profileId,
        [Description("New UUID for this run. Reuse it to retry this same start request.")] Guid requestId,
        CancellationToken cancellationToken,
        [Description("One approved case ID, or omit to run the full dataset.")] string? caseId = null,
        [Description("One or two workers, subject to the profile limit.")] int parallelism = 1)
    {
        RequireOperatorApproval(requestId, profileId);
        var request = new BenchmarkRunRequestDto(requestId, profileId, caseId, parallelism);
        return ToToolResponseAsync(benchmark.StartBenchmarkAsync(request, cancellationToken));
    }

    [McpServerTool(Name = "get_benchmark_status", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get the state and counts for a benchmark run.")]
    public Task<BenchmarkRunStatusDto> GetStatusAsync(Guid runId, CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.GetStatusAsync(runId, cancellationToken));

    [McpServerTool(Name = "get_benchmark_results", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get measured statistics and per-conversation and turn evidence for v2, including partial results.")]
    public Task<BenchmarkResultDto> GetResultsAsync(Guid runId, CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.GetResultsAsync(runId, cancellationToken));

    [McpServerTool(Name = "cancel_benchmark", Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Cancel the benchmark owned by this host and preserve its checkpoint.")]
    public Task<BenchmarkRunStatusDto> CancelAsync(Guid runId, CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.CancelBenchmarkAsync(runId, cancellationToken));

    [McpServerTool(Name = "resume_benchmark", Destructive = false, OpenWorld = true, UseStructuredContent = true)]
    [Description("Resume an eligible benchmark and skip recorded attempts. It may send prompts to the configured external LLM and incur costs.")]
    public async Task<BenchmarkRunStatusDto> ResumeAsync(Guid runId, CancellationToken cancellationToken)
    {
        var run = await ToToolResponseAsync(benchmark.GetStatusAsync(runId, cancellationToken));
        RequireOperatorApproval(runId, run.ProfileId);
        return await ToToolResponseAsync(benchmark.ResumeBenchmarkAsync(runId, cancellationToken));
    }

    [McpServerTool(Name = "get_test_case", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read one approved, packaged synthetic test case and its fixed expected results without starting a benchmark.")]
    public Task<BenchmarkTestCaseDto> GetTestCaseAsync(string datasetId, string caseId, CancellationToken cancellationToken,
        string? datasetFingerprint = null) =>
        ToToolResponseAsync(benchmark.GetTestCaseAsync(datasetId, caseId, datasetFingerprint, cancellationToken));

    [McpServerTool(Name = "get_failed_cases", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read failed or unscored measured attempts, with turn outcomes and field differences for v2. Use caseId to focus on one test case.")]
    public Task<BenchmarkFailedCasesDto> GetFailedCasesAsync(Guid runId, CancellationToken cancellationToken, string? caseId = null,
        int offset = 0, int limit = 5) =>
        ToToolResponseAsync(benchmark.GetFailedCasesAsync(runId, caseId, offset, limit, cancellationToken));

    [McpServerTool(Name = "compare_benchmarks", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Compare saved baseline and candidate runs, including changed cases, field metrics, and limits on comparability.")]
    public Task<BenchmarkComparisonDto> CompareBenchmarksAsync(Guid baselineRunId, Guid candidateRunId,
        CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.CompareBenchmarksAsync(baselineRunId, candidateRunId, cancellationToken));

    private static async Task<T> ToToolResponseAsync<T>(Task<T> operation)
    {
        try
        {
            return await operation;
        }
        catch (BenchmarkRunException exception)
        {
            throw new McpException(exception.Error.ToString());
        }
    }

    private static void RequireOperatorApproval(Guid runId, string profileId)
    {
        if (runId == Guid.Empty || !Guid.TryParse(Environment.GetEnvironmentVariable(ApprovedRunIdVariable), out var approvedRunId)
            || approvedRunId != runId || !string.Equals(Environment.GetEnvironmentVariable(ApprovedProfileVariable), profileId, StringComparison.Ordinal))
        {
            throw new McpException("OperatorApprovalRequired");
        }
    }
}
