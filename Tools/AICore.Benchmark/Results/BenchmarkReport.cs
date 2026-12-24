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
            measured.Count(item => item.Outcome == BenchmarkOutcome.Uncertain || !run.IsActive() && item.Outcome == BenchmarkOutcome.Started),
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
        var (dialogue, conversations) = SummarizeDialogue(run, checkpoints);
        return new BenchmarkResultDto(run.ToDto(counts), metrics) { Dialogue = dialogue, Conversations = conversations };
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

        var isDialogue = baseline.Plan is not null || candidate.Plan is not null;
        if (!isDialogue && baseline.Target is { } baseTarget && candidate.Target is { } candidateTarget
            && !BenchmarkRunSnapshot.SameTarget(baseTarget, candidateTarget))
        {
            conditions.Add(BenchmarkComparisonCondition.TargetMismatch);
        }

        var baselineRevision = baseline.Target?.RuntimeRevision;
        var candidateRevision = candidate.Target?.RuntimeRevision;
        var promptChanged = baselineRevision is not null && candidateRevision is not null
            && baselineRevision.PromptSha256 != candidateRevision.PromptSha256;
        if (!isDialogue && baselineRevision is not null && candidateRevision is not null
            && !BenchmarkRunSnapshot.SameLegacyRevision(baselineRevision with { PromptSha256 = candidateRevision.PromptSha256 },
                candidateRevision))
        {
            conditions.Add(BenchmarkComparisonCondition.RuntimeRevisionMismatch);
        }

        var comparable = conditions.Count == 0;
        if (isDialogue)
        {
            comparable = AssessDialogueComparison(baselineRevision, candidateRevision, conditions) && comparable;
        }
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
        if (comparable && complete && (!isDialogue || conditions.Count == 0))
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
        var baselineResult = Create(baseline, baseSamples);
        var candidateResult = Create(candidate, candidateSamples);
        return new BenchmarkComparisonDto(baseline.Request.RequestId, candidate.Request.RequestId,
            JsonNamingPolicy.CamelCase.ConvertName(comparability.ToString()),
            conditions.Select(condition => JsonNamingPolicy.CamelCase.ConvertName(condition.ToString())).ToArray(),
            baselineResult.Metrics, candidateResult.Metrics,
            ExtractionMetrics(baseline, baseSamples), ExtractionMetrics(candidate, candidateSamples),
            improved.ToArray(), regressed.ToArray())
        {
            BaselineDialogue = baselineResult.Dialogue,
            CandidateDialogue = candidateResult.Dialogue,
            BaselineTarget = isDialogue ? baseline.Target : null,
            CandidateTarget = isDialogue ? candidate.Target : null
        };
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
        text.AppendLine($"- E2E latency samples (successful {(status.Plan is null ? "calls" : "cases")}): {metrics.LatencySamples}");
        text.AppendLine($"- Min / max / mean (ms): {Format(metrics.MinimumMs)} / {Format(metrics.MaximumMs)} / {Format(metrics.AverageMs)}");
        text.AppendLine($"- P50 / P95 / P99 (ms): {Format(metrics.P50Ms)} / {Format(metrics.P95Ms)} / {Format(metrics.P99Ms)}");
        text.AppendLine($"- Completed {(status.Plan is null ? "calls" : "cases")} per active measurement second: {Format(metrics.ThroughputPerSecond)}");
        if (result.Dialogue is { } dialogue && status.Plan is { } plan)
        {
            WriteDialogue(text, dialogue, plan, status.Target?.RuntimeRevision);
            text.AppendLine($"- Scenario fingerprint · {MarkdownText(status.ScenarioFingerprint)}");
        }

        return text.ToString();
    }

    private static bool HasCompleteSamples(BenchmarkRunSnapshot run, BenchmarkCaseCheckpoint[] measured) =>
        run.State == BenchmarkRunState.Completed && measured.Length == run.PlannedCases
        && measured.All(item => item.Outcome is not (BenchmarkOutcome.Started or BenchmarkOutcome.Cancelled or BenchmarkOutcome.Uncertain));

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

    private static (BenchmarkDialogueMetricsDto? Metrics, BenchmarkConversationResultDto[]? Conversations) SummarizeDialogue(
        BenchmarkRunSnapshot run, IEnumerable<BenchmarkCaseCheckpoint> checkpoints)
    {
        if (run.Plan is not { } plan)
        {
            return (null, null);
        }

        var measured = checkpoints.Where(item => !item.Warmup).OrderBy(item => item.Sequence).ToArray();
        var conversations = measured.Select(item => new BenchmarkConversationResultDto(item.CaseId, item.Repetition,
            item.Outcome == BenchmarkOutcome.Started && !run.IsActive() ? BenchmarkOutcome.Uncertain : item.Outcome,
            item.Score == BenchmarkScore.Correct, item.Turns ?? [], SummarizeUsage(item.Turns ?? [], UnknownAttempt(item)))).ToArray();
        var turns = conversations.SelectMany(item => item.Turns).ToArray();
        var evaluations = turns.Select(item => item.Evaluation).OfType<BenchmarkTurnEvaluationDto>().ToArray();
        var usage = SummarizeUsage(turns, measured.Sum(UnknownAttempt));
        var correctTurns = turns.Count(item => item.Correct == true);
        var correctConversations = conversations.Count(item => item.Correct);
        var averageCost = correctConversations > 0 && usage.EstimatedCosts is { } costs
            ? costs.Select(item => new BenchmarkMeanCostDto(item.Currency, (decimal)item.AmountMicros / correctConversations)).ToArray() : null;
        var metrics = new BenchmarkDialogueMetricsDto(plan.MeasuredTurns, turns.Length, evaluations.Length, correctTurns, run.PlannedCases,
            correctConversations, Accuracies(evaluations), usage,
            correctTurns > 0 && usage.ProviderTokens?.Total is { } tokens ? (double)tokens / correctTurns : null, averageCost);
        return (metrics, conversations);
    }

    private static int UnknownAttempt(BenchmarkCaseCheckpoint item) => item.Outcome == BenchmarkOutcome.Started ? 1 : 0;

    private static BenchmarkUsageMetricsDto SummarizeUsage(BenchmarkTurnResultDto[] turns, int unknownAttempts)
    {
        var usage = turns.Select(turn => turn.Usage).OfType<BenchmarkTurnUsageDto>().ToArray();
        var unknown = turns.Length - usage.Length + unknownAttempts;
        var modelCalls = usage.Sum(item => item.ModelCalls);
        var reported = usage.Sum(item => item.ReportedCalls);
        var uncertain = usage.Sum(item => item.UncertainCalls);
        var provider = usage.Where(item => item.ModelCalls > 0).ToArray();
        ModelTokensDto? tokens = null;
        if (unknown == 0 && provider.Length > 0)
        {
            tokens = new ModelTokensDto(SumKnown(provider, item => item.Input), SumKnown(provider, item => item.Output),
                SumKnown(provider, item => item.Total), SumKnown(provider, item => item.CachedInput),
                SumKnown(provider, item => item.ReasoningOutput), SumKnown(provider, item => item.CacheWriteInput));
        }

        var costs = unknown == 0 && usage.Length > 0 && usage.All(item => item.EstimatedCosts is not null)
            ? usage.SelectMany(item => item.EstimatedCosts ?? []).GroupBy(item => item.Currency, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => new SessionMoneyDto(group.Key, group.Sum(item => item.AmountMicros))).ToArray()
            : null;
        var utilization = usage.Average(item => item.ContextWindowUtilization);
        return new BenchmarkUsageMetricsDto(tokens, costs, modelCalls, reported, uncertain, unknown,
            unknown == 0 && modelCalls > 0 ? (double)reported / modelCalls : null, utilization);
    }

    private static long? SumKnown(BenchmarkTurnUsageDto[] usage, Func<ModelTokensDto, long?> selector)
    {
        var total = 0L;
        foreach (var call in usage)
        {
            if (call.ProviderTokens is not { } tokens || selector(tokens) is not { } amount)
            {
                return null;
            }

            total += amount;
        }

        return total;
    }

    private static BenchmarkAccuracyDto[] Accuracies(BenchmarkTurnEvaluationDto[] samples) =>
    [
        Accuracy(BenchmarkAccuracyMetric.Intent, samples, item => item.Intent),
        Accuracy(BenchmarkAccuracyMetric.RequiredCondition, samples, item => item.Required),
        Accuracy(BenchmarkAccuracyMetric.PreferredCondition, samples, item => item.Preferred),
        Accuracy(BenchmarkAccuracyMetric.ExcludedCondition, samples, item => item.Excluded),
        Accuracy(BenchmarkAccuracyMetric.NumericRange, samples, item => item.NumericRange),
        Accuracy(BenchmarkAccuracyMetric.FullExtraction, samples, item => item.Extraction),
        Accuracy(BenchmarkAccuracyMetric.ProductMatch, samples, item => item.ProductMatch),
        Accuracy(BenchmarkAccuracyMetric.VariantMatch, samples, item => item.VariantMatch),
        Accuracy(BenchmarkAccuracyMetric.Ranking, samples, item => item.Ranking),
        Accuracy(BenchmarkAccuracyMetric.ContextRetention, samples, item => item.ContextRetention),
        Accuracy(BenchmarkAccuracyMetric.ConditionModification, samples, item => item.ConditionModification),
        Accuracy(BenchmarkAccuracyMetric.HistoryIsolation, samples, item => item.HistoryIsolation),
        Accuracy(BenchmarkAccuracyMetric.NoModelCall, samples, item => item.NoModelCall)
    ];

    private static BenchmarkAccuracyDto Accuracy(BenchmarkAccuracyMetric name, BenchmarkTurnEvaluationDto[] samples,
        Func<BenchmarkTurnEvaluationDto, bool?> read)
    {
        var observations = samples.Select(read).OfType<bool>().ToArray();
        return new BenchmarkAccuracyDto(name, observations.Count(result => result), observations.Length);
    }

    private static bool AssessDialogueComparison(ChatRuntimeRevisionDto? baseline, ChatRuntimeRevisionDto? candidate,
        List<BenchmarkComparisonCondition> conditions)
    {
        if (baseline?.BenchmarkPolicy is not { } first || candidate?.BenchmarkPolicy is not { } second)
        {
            return false;
        }

        var sameCatalog = baseline.Catalog == candidate.Catalog && baseline.CatalogIndexName == candidate.CatalogIndexName
            && baseline.CatalogSeedFingerprint == candidate.CatalogSeedFingerprint;
        if (!sameCatalog)
        {
            conditions.Add(BenchmarkComparisonCondition.CatalogRevisionMismatch);
        }

        if (baseline.Provider != candidate.Provider || baseline.ModelId != candidate.ModelId || baseline.ConnectionId != candidate.ConnectionId)
        {
            conditions.Add(BenchmarkComparisonCondition.ModelOrConnectionChanged);
        }

        if (first.ContextRevision != second.ContextRevision || first.ContextWindowTokens != second.ContextWindowTokens
            || first.InputLimitTokens != second.InputLimitTokens)
        {
            conditions.Add(BenchmarkComparisonCondition.ContextPolicyChanged);
        }

        if (baseline.UseChatGPT != candidate.UseChatGPT || baseline.Temperature != candidate.Temperature
            || first.MaxOutputTokens != second.MaxOutputTokens || first.Thinking != second.Thinking
            || baseline.ProviderTimeoutSeconds != candidate.ProviderTimeoutSeconds)
        {
            conditions.Add(BenchmarkComparisonCondition.GenerationSettingsChanged);
        }

        if (first.PricingRevision != second.PricingRevision)
        {
            conditions.Add(BenchmarkComparisonCondition.PricingRevisionChanged);
        }

        return sameCatalog && baseline.ModuleId == candidate.ModuleId && baseline.PromptSha256 == candidate.PromptSha256;
    }

    private static void WriteDialogue(StringBuilder text, BenchmarkDialogueMetricsDto metrics, BenchmarkPlanDto plan, ChatRuntimeRevisionDto? target)
    {
        text.AppendLine("\n## Dialogue evaluation\n");
        text.AppendLine($"- Correct / evaluated / observed / planned turns · {metrics.CorrectTurns} / {metrics.EvaluatedTurns} / {metrics.ObservedTurns} / {metrics.PlannedTurns}");
        text.AppendLine($"- Successful conversations · {metrics.CorrectConversations}/{metrics.PlannedConversations} ({Format(metrics.ConversationSuccessRate, "P1")})");
        text.AppendLine($"- Planned model calls · {plan.MeasuredModelCalls} measured and {plan.WarmupModelCalls} warmup");
        text.AppendLine($"- Catalog · {MarkdownText(plan.Catalog.IndexName)} / {MarkdownText(target?.Catalog?.IndexUuid)} / {plan.Catalog.MaximumSequenceNumber}");
        text.AppendLine($"- Evaluator · {MarkdownText(plan.EvaluatorRevision)}");
        text.AppendLine($"- Connection · {MarkdownText(target?.ConnectionId)}");
        text.AppendLine($"- Prompt · {MarkdownText(target?.PromptSha256)}");
        text.AppendLine($"- Context / pricing revision · {MarkdownText(target?.BenchmarkPolicy?.ContextRevision)} / {MarkdownText(target?.BenchmarkPolicy?.PricingRevision)}");
        text.AppendLine($"- Usage coverage · {Format(metrics.Usage.UsageCoverage, "P1")} ({metrics.Usage.ReportedCalls}/{metrics.Usage.ObservedModelCalls} observed calls)");
        text.AppendLine($"- Uncertain provider calls / turns without usage evidence · {metrics.Usage.UncertainCalls} / {metrics.Usage.UnknownUsageTurns}");
        var tokens = metrics.Usage.ProviderTokens;
        text.AppendLine($"- Provider input / output / total tokens · {TokenText(tokens?.Input)} / {TokenText(tokens?.Output)} / {TokenText(tokens?.Total)}");
        text.AppendLine($"- Provider cached input / reasoning tokens · {TokenText(tokens?.CachedInput)} / {TokenText(tokens?.ReasoningOutput)}");
        text.AppendLine($"- Average context window utilization · {Format(metrics.Usage.AverageContextWindowUtilization, "P1")}");
        text.AppendLine($"- Provider tokens per correct turn · {Format(metrics.AverageTokensPerCorrectTurn)}");
        var costs = metrics.Usage.EstimatedCosts;
        text.AppendLine($"- Estimated cost · {(costs is null ? "Unavailable" : string.Join(", ", costs.Select(cost => FormatCost(cost.Currency, cost.AmountMicros))))}");
        var average = metrics.AverageEstimatedCostPerSuccessfulConversation;
        text.AppendLine($"- Estimated cost per successful conversation · {(average is null ? "Unavailable" : string.Join(", ", average.Select(cost => FormatCost(cost.Currency, cost.AmountMicros))))}");
        text.AppendLine();
        foreach (var accuracy in metrics.Accuracy)
        {
            text.AppendLine($"- {accuracy.Metric} · {Format(accuracy.Accuracy, "P1")} ({accuracy.Correct}/{accuracy.Samples})");
        }
    }

    private static string TokenText(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "Unavailable";

    private static string FormatCost(string currency, decimal micros) =>
        MarkdownText(currency) + " " + (micros / 1_000_000m).ToString("0.000000", CultureInfo.InvariantCulture);
}
