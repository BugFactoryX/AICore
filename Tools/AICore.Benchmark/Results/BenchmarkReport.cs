namespace AICore.Benchmark.Results;

internal static class BenchmarkReport
{
    public static BenchmarkCountsDto Count(BenchmarkRunSnapshot run, IEnumerable<BenchmarkCaseCheckpoint> checkpoints)
    {
        var measured = checkpoints.Where(item => !item.Warmup).ToArray();
        var succeeded = measured.Where(item => item.Outcome == BenchmarkOutcome.Succeeded).ToArray();
        return new BenchmarkCountsDto(run.PlannedCases, succeeded.Length,
            measured.Count(item => item.Outcome == BenchmarkOutcome.Failed),
            measured.Count(item => item.Outcome == BenchmarkOutcome.ProviderTimeout),
            measured.Count(item => item.Outcome == BenchmarkOutcome.ClientTimeout),
            measured.Count(item => item.Outcome == BenchmarkOutcome.Cancelled),
            run.IsActive() ? 0 : measured.Count(item => item.Outcome == BenchmarkOutcome.Started),
            succeeded.Count(item => item.Score == BenchmarkScore.Correct),
            succeeded.Count(item => item.Score == BenchmarkScore.Incorrect),
            succeeded.Count(item => item.Score == BenchmarkScore.Unscored));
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

    public static BenchmarkFailedCasesDto FailedCases(BenchmarkRunSnapshot run, IEnumerable<BenchmarkCaseCheckpoint> checkpoints,
        string? caseId, int offset, int limit)
    {
        var measured = checkpoints.Where(item => !item.Warmup).ToArray();
        var active = run.IsActive();
        var failures = measured.Where(item => (caseId is null || item.CaseId == caseId)
                && (item.Outcome != BenchmarkOutcome.Started || !active)
                && (item.Outcome != BenchmarkOutcome.Succeeded || item.Score != BenchmarkScore.Correct))
            .OrderBy(item => item.Sequence).ToArray();
        return new BenchmarkFailedCasesDto(run.Request.RequestId, failures.Length,
            failures.Skip(offset).Take(limit).Select(item => item.ToFailedCaseDto()).ToArray(), ExtractionMetrics(run, measured));
    }

    public static BenchmarkComparisonDto Compare(BenchmarkRunSnapshot baseline, IEnumerable<BenchmarkCaseCheckpoint> baselineCases,
        BenchmarkRunSnapshot candidate, IEnumerable<BenchmarkCaseCheckpoint> candidateCases)
    {
        var baseSamples = baselineCases.Where(item => !item.Warmup).OrderBy(item => item.Sequence).ToArray();
        var candidateSamples = candidateCases.Where(item => !item.Warmup).OrderBy(item => item.Sequence).ToArray();
        var conditions = new List<BenchmarkComparisonCondition>();
        if (baseline.Fingerprint != candidate.Fingerprint || baseline.Request.CaseId != candidate.Request.CaseId
            || baseline.Request.Parallelism != candidate.Request.Parallelism)
        {
            conditions.Add(BenchmarkComparisonCondition.ScenarioMismatch);
        }

        if (baseline.EvaluatorRevision != candidate.EvaluatorRevision)
        {
            conditions.Add(BenchmarkComparisonCondition.EvaluatorMismatch);
        }

        if (baseline.Target is { } baseTarget && candidate.Target is { } candidateTarget
            && !BenchmarkRunSnapshot.SameTarget(baseTarget, candidateTarget))
        {
            conditions.Add(BenchmarkComparisonCondition.TargetMismatch);
        }

        var baselineRevision = baseline.Target?.RuntimeRevision;
        var candidateRevision = candidate.Target?.RuntimeRevision;
        var promptChanged = baselineRevision is not null && candidateRevision is not null
            && baselineRevision.PromptSha256 != candidateRevision.PromptSha256;
        if (baselineRevision is not null && candidateRevision is not null
            && (baselineRevision with { PromptSha256 = candidateRevision.PromptSha256 }) != candidateRevision)
        {
            conditions.Add(BenchmarkComparisonCondition.RuntimeRevisionMismatch);
        }

        var comparable = conditions.Count == 0;
        var complete = HasCompleteSamples(baseline, baseSamples) && HasCompleteSamples(candidate, candidateSamples)
            && baseSamples.Select(item => (item.CaseId, item.Repetition))
                .SequenceEqual(candidateSamples.Select(item => (item.CaseId, item.Repetition)));

        if (!complete)
        {
            conditions.Add(BenchmarkComparisonCondition.IncompleteSamples);
        }

        if (baseline.Target is null || candidate.Target is null || baseline.EvaluatorRevision is null || candidate.EvaluatorRevision is null)
        {
            conditions.Add(BenchmarkComparisonCondition.RecordedIdentityUnavailable);
        }

        if (baselineRevision is null || candidateRevision is null)
        {
            conditions.Add(BenchmarkComparisonCondition.EffectiveSettingsAndPromptRevisionUnverified);
        }
        else if (promptChanged)
        {
            conditions.Add(BenchmarkComparisonCondition.PromptRevisionChanged);
        }
        var improved = new List<string>();
        var regressed = new List<string>();
        if (comparable && complete)
        {
            foreach (var baselineCase in baseSamples.GroupBy(item => item.CaseId, StringComparer.Ordinal))
            {
                var previous = baselineCase.Count(item => item.Score == BenchmarkScore.Correct);
                var current = candidateSamples.Count(item => item.CaseId == baselineCase.Key && item.Score == BenchmarkScore.Correct);
                if (current > previous)
                {
                    improved.Add(baselineCase.Key);
                }
                else if (current < previous)
                {
                    regressed.Add(baselineCase.Key);
                }
            }
        }

        var comparability = !comparable ? BenchmarkComparability.Incompatible
            : !complete ? BenchmarkComparability.Incomplete
            : conditions.Count > 0 ? BenchmarkComparability.Qualified : BenchmarkComparability.Comparable;
        return new BenchmarkComparisonDto(baseline.Request.RequestId, candidate.Request.RequestId,
            JsonNamingPolicy.CamelCase.ConvertName(comparability.ToString()),
            conditions.Select(condition => JsonNamingPolicy.CamelCase.ConvertName(condition.ToString())).ToArray(),
            Create(baseline, baseSamples).Metrics, Create(candidate, candidateSamples).Metrics,
            ExtractionMetrics(baseline, baseSamples), ExtractionMetrics(candidate, candidateSamples),
            improved.ToArray(), regressed.ToArray());
    }

    public static string ToMarkdown(BenchmarkResultDto result)
    {
        var status = result.Status;
        var counts = status.Counts;
        var metrics = result.Metrics;
        var text = new StringBuilder("# AICore benchmark\n\n");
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

    private static bool HasCompleteSamples(BenchmarkRunSnapshot run, BenchmarkCaseCheckpoint[] measured) =>
        run.State == BenchmarkRunState.Completed && measured.Length == run.PlannedCases
        && measured.All(item => item.Outcome is not (BenchmarkOutcome.Started or BenchmarkOutcome.Cancelled));

    private static BenchmarkExtractionMetricsDto? ExtractionMetrics(BenchmarkRunSnapshot run, BenchmarkCaseCheckpoint[] measured)
    {
        var evaluated = measured.Select(item => item.Extraction).OfType<BenchmarkExtractionResultDto>().ToArray();
        if (evaluated.Length == 0 && run.EvaluatorRevision is not (StructuredExtractionEvaluator.Revision or StructuredExtractionEvaluator.LegacyRevision))
        {
            return null;
        }

        var fields = evaluated.SelectMany(result => result.Fields).GroupBy(field => (field.Kind, field.Field))
            .OrderBy(group => group.Key.Kind).ThenBy(group => group.Key.Field, StringComparer.Ordinal)
            .Select(group => new BenchmarkFieldMetricsDto(group.Key.Kind, group.Key.Field,
                group.Count(field => field.Matches), group.Count())).ToArray();
        return new BenchmarkExtractionMetricsDto(run.PlannedCases, evaluated.Length, evaluated.Count(item => item.StructuredExact),
            evaluated.Count(item => item.MatchesCorrect), fields);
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
