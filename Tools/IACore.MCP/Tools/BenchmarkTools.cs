using System.ComponentModel;
using System.Linq;
using IACore.Benchmark.Contracts.DTOs;
using IACore.Benchmark.Execution;
using IACore.MCP.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace IACore.MCP.Tools;

[McpServerToolType]
public sealed class BenchmarkTools(BenchmarkRunService benchmark)
{
    [McpServerTool(Name = "list_benchmarks", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List approved benchmark profiles and their execution limits.")]
    public async Task<BenchmarkProfilesDto> ListAsync(CancellationToken cancellationToken)
    {
        var profiles = await ToToolResponseAsync(benchmark.ListBenchmarksAsync(cancellationToken));
        return new BenchmarkProfilesDto(profiles.Select(profile => new BenchmarkProfileDto(profile.Id, profile.ModuleId, profile.DatasetId,
            profile.MaxParallelism, profile.WarmupRequests, profile.Repetitions, profile.ConnectionTimeoutSeconds,
            profile.CaseTimeoutSeconds, profile.RunTimeoutSeconds)).ToArray());
    }

    [McpServerTool(Name = "start_benchmark", Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Start a benchmark and return its run ID. It may send prompts to the configured external LLM and incur costs.")]
    public Task<BenchmarkRunStatusDto> StartAsync([Description("Profile ID from list_benchmarks.")] string profileId,
        [Description("New UUID for this run. Reuse it to retry this same start request.")] Guid requestId,
        CancellationToken cancellationToken,
        [Description("One approved case ID, or omit to run the full dataset.")] string? caseId = null,
        [Description("One or two workers, subject to the profile limit.")] int parallelism = 1)
    {
        var request = new BenchmarkRunRequestDto(requestId, profileId, caseId, parallelism);
        return ToToolResponseAsync(benchmark.StartBenchmarkAsync(request, cancellationToken));
    }

    [McpServerTool(Name = "get_benchmark_status", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get the state and counts for a benchmark run.")]
    public Task<BenchmarkRunStatusDto> GetStatusAsync(Guid runId, CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.GetStatusAsync(runId, cancellationToken));

    [McpServerTool(Name = "get_benchmark_results", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get the benchmark summary and measured statistics, including partial results.")]
    public Task<BenchmarkResultDto> GetResultsAsync(Guid runId, CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.GetResultsAsync(runId, cancellationToken));

    [McpServerTool(Name = "cancel_benchmark", Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Cancel the benchmark owned by this host and preserve its checkpoint.")]
    public Task<BenchmarkRunStatusDto> CancelAsync(Guid runId, CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.CancelBenchmarkAsync(runId, cancellationToken));

    [McpServerTool(Name = "resume_benchmark", Destructive = false, OpenWorld = true, UseStructuredContent = true)]
    [Description("Resume an eligible benchmark and skip recorded attempts. It may send prompts to the configured external LLM and incur costs.")]
    public Task<BenchmarkRunStatusDto> ResumeAsync(Guid runId, CancellationToken cancellationToken) =>
        ToToolResponseAsync(benchmark.ResumeBenchmarkAsync(runId, cancellationToken));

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
}
