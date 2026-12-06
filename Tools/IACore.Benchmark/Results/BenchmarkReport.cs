using System.Globalization;
using System.Text;

namespace IACore.Benchmark.Results;

internal static class BenchmarkReport
{
    public static BenchmarkCountsDto Count(BenchmarkRunSnapshot run, IEnumerable<BenchmarkCaseCheckpoint> checkpoints)
    {
        var outcomes = checkpoints.Where(item => !item.Warmup).ToLookup(item => item.Outcome);
        var scores = outcomes[BenchmarkOutcome.Succeeded].ToLookup(item => item.Score);
        return new BenchmarkCountsDto(run.PlannedCases,
            outcomes[BenchmarkOutcome.Succeeded].Count(), outcomes[BenchmarkOutcome.Failed].Count(),
            outcomes[BenchmarkOutcome.ProviderTimeout].Count(), outcomes[BenchmarkOutcome.ClientTimeout].Count(),
            outcomes[BenchmarkOutcome.Cancelled].Count(), run.IsActive() ? 0 : outcomes[BenchmarkOutcome.Started].Count(),
            scores[BenchmarkScore.Correct].Count(), scores[BenchmarkScore.Incorrect].Count(), scores[BenchmarkScore.Unscored].Count());
    }

    public static BenchmarkResultDto Create(BenchmarkRunSnapshot run, IEnumerable<BenchmarkCaseCheckpoint> checkpoints)
    {
        var counts = Count(run, checkpoints);
        var durations = checkpoints.Where(item => !item.Warmup && item.Outcome == BenchmarkOutcome.Succeeded && item.DurationMs.HasValue)
            .Select(item => item.DurationMs.GetValueOrDefault()).Order().ToArray();
        var scored = counts.Correct + counts.Incorrect;
        var completed = counts.Succeeded + counts.Failed + counts.ProviderTimeouts + counts.ClientTimeouts;
        var metrics = new BenchmarkMetricsDto(durations.Length,
            durations.Length == 0 ? null : durations[0], durations.Length == 0 ? null : durations[^1],
            durations.Length == 0 ? null : durations.Average(),
            Percentile(durations, 0.50), Percentile(durations, 0.95), Percentile(durations, 0.99),
            !run.IsActive() && run.MeasuredSeconds is > 0 ? completed / run.MeasuredSeconds : null,
            completed > 0 ? (double)counts.Succeeded / completed : null,
            completed > 0 ? (double)counts.Failed / completed : null,
            completed > 0 ? (double)(counts.ProviderTimeouts + counts.ClientTimeouts) / completed : null,
            scored > 0 ? (double)counts.Correct / scored : null,
            counts.Planned > 0 ? (double)scored / counts.Planned : null);
        return new BenchmarkResultDto(run.ToDto(counts), metrics);
    }

    public static string ToMarkdown(BenchmarkResultDto result)
    {
        var status = result.Status;
        var counts = status.Counts;
        var metrics = result.Metrics;
        var text = new StringBuilder("# IACore benchmark\n\n");
        text.AppendLine($"- Run ID: {status.RunId:D}");
        text.AppendLine($"- Profile: {status.ProfileId}");
        text.AppendLine($"- State: {status.State}");
        text.AppendLine($"- Module: {MarkdownText(status.Target?.ModuleId)}");
        text.AppendLine($"- Provider: {MarkdownText(status.Target?.Provider)}");
        text.AppendLine($"- Model: {MarkdownText(status.Target?.ModelId)}");
        text.AppendLine($"- Parallelism: {status.Parallelism}");
        if (status.Error is { } error)
        {
            text.AppendLine($"- Error: {error}");
        }

        text.AppendLine();
        text.AppendLine($"- Planned / executed: {counts.Planned} / {counts.Executed}");
        text.AppendLine($"- Succeeded / failed: {counts.Succeeded} / {counts.Failed}");
        text.AppendLine($"- Provider / client timeouts: {counts.ProviderTimeouts} / {counts.ClientTimeouts}");
        text.AppendLine($"- Success / error / timeout rates: {Format(metrics.SuccessRate, "P1")} / {Format(metrics.ErrorRate, "P1")} / {Format(metrics.TimeoutRate, "P1")}");
        text.AppendLine($"- Cancelled / uncertain: {counts.Cancelled} / {counts.Uncertain}");
        text.AppendLine($"- Correct / incorrect / unscored successful responses: {counts.Correct} / {counts.Incorrect} / {counts.Unscored}");
        text.AppendLine($"- Accuracy among scored responses: {Format(metrics.AnswerAccuracy, "P1")}");
        text.AppendLine($"- Evaluation coverage of planned cases: {Format(metrics.EvaluationCoverage, "P1")}");
        text.AppendLine();
        text.AppendLine($"- E2E latency samples (successful calls): {metrics.LatencySamples}");
        text.AppendLine($"- Min / max / mean (ms): {Format(metrics.MinimumMs)} / {Format(metrics.MaximumMs)} / {Format(metrics.AverageMs)}");
        text.AppendLine($"- P50 / P95 / P99 (ms): {Format(metrics.P50Ms)} / {Format(metrics.P95Ms)} / {Format(metrics.P99Ms)}");
        text.AppendLine($"- Completed calls per active measurement second: {Format(metrics.ThroughputPerSecond)}");
        return text.ToString();
    }

    private static double? Percentile(double[] sorted, double fraction) =>
        sorted.Length == 0 ? null : sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];

    private static string Format(double? value, string format = "F2") =>
        value?.ToString(format, CultureInfo.InvariantCulture) ?? "Unavailable";

    private static string MarkdownText(string? value)
    {
        if (value is null)
        {
            return "Unavailable";
        }

        var text = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.GetUnicodeCategory(character) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                text.Append(' ');
            }
            else
            {
                if ("\\`*_{}[]<>()#!&|~@:$".Contains(character))
                {
                    text.Append('\\');
                }

                text.Append(character);
            }
        }

        return text.ToString();
    }
}
