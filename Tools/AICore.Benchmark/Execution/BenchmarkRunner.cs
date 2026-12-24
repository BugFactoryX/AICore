namespace AICore.Benchmark.Execution;

internal sealed class BenchmarkRunner(BenchmarkApiClient client, BenchmarkResultStore store,
    IEnumerable<IBenchmarkEvaluator> evaluators)
{
    public IBenchmarkEvaluator? FindEvaluator(string moduleId) =>
        evaluators.SingleOrDefault(item => string.Equals(item.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase));

    public static void EnsureTargetMatches(ActiveModuleDto expected, ActiveModuleDto actual, bool recordedLegacy = false)
    {
        var sameRevision = recordedLegacy
            ? BenchmarkRunSnapshot.SameLegacyRevision(expected.RuntimeRevision, actual.RuntimeRevision)
            : expected.RuntimeRevision == actual.RuntimeRevision;
        if (!BenchmarkRunSnapshot.SameTarget(expected, actual) || !sameRevision)
        {
            throw new BenchmarkRunException(BenchmarkError.TargetChanged);
        }
    }

    public async Task RunCasesAsync(Guid runId, BenchmarkCaseWork[] work, int parallelism,
        BenchmarkOptions profile, ActiveModuleDto target, IBenchmarkEvaluator? evaluator, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (work.Length == 0)
        {
            return;
        }

        var pending = new ConcurrentQueue<BenchmarkCaseWork>(work);
        using var journalWriter = new SemaphoreSlim(1);
        using var stopWorkers = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workers = Enumerable.Range(0, Math.Min(parallelism, work.Length))
            .Select(_ => RunWorkerAsync(runId, pending, profile, target, evaluator, journalWriter, stopWorkers)).ToArray();
        await Task.WhenAll(workers);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public static void EnsureCatalogMatches(BenchmarkCatalogDto? expected, ActiveModuleDto actual)
    {
        if (expected is null && actual.RuntimeRevision?.CatalogIndexName != ElasticsearchOptions.LegacyClothingIndexName)
        {
            throw new BenchmarkRunException(BenchmarkError.TargetChanged);
        }

        if (expected is not null && (actual.RuntimeRevision is not { Catalog: { }, BenchmarkPolicy: { InputLimitTokens: > 0 } } revision
            || revision.CatalogIndexName != expected.IndexName || revision.Catalog.MaximumSequenceNumber != expected.MaximumSequenceNumber
            || !string.Equals(revision.CatalogSeedFingerprint, expected.SeedFingerprint, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BenchmarkRunException(BenchmarkError.TargetChanged);
        }
    }

    private async Task RunWorkerAsync(Guid runId, ConcurrentQueue<BenchmarkCaseWork> pending, BenchmarkOptions profile,
        ActiveModuleDto target, IBenchmarkEvaluator? evaluator, SemaphoreSlim journalWriter, CancellationTokenSource stopWorkers)
    {
        var cancellationToken = stopWorkers.Token;
        HubConnection? connection = null;
        try
        {
            while (pending.TryDequeue(out var work))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (connection is null && work.Case.Turns is null)
                {
                    connection = await client.ConnectAsync(profile.ConnectionTimeoutSeconds, cancellationToken);
                    var activeTarget = await client.GetActiveTargetAsync(target.ModuleId, profile.ConnectionTimeoutSeconds, cancellationToken);
                    EnsureTargetMatches(target, activeTarget);
                }

                await AppendCheckpointAsync(runId, work.Checkpoint, journalWriter, cancellationToken);

                var (result, targetChanged) = work.Case.Turns is { } turns
                    ? await MeasureDialogueAsync(work.Checkpoint, turns, profile, target, cancellationToken)
                    : await MeasureAsync(connection ?? throw new InvalidOperationException("The legacy benchmark connection is missing."),
                        work, evaluator, target, profile.CaseTimeoutSeconds, cancellationToken);
                // Once attempted, persist the outcome independently of the caller's cancellation.
                using var finalization = new CancellationTokenSource(BenchmarkLimits.FinalizationTimeout);
                try
                {
                    await AppendCheckpointAsync(runId, result, journalWriter, finalization.Token);
                }
                catch (OperationCanceledException) when (finalization.IsCancellationRequested)
                {
                    throw new BenchmarkRunException(BenchmarkError.StorageFailure);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (targetChanged)
                {
                    throw new BenchmarkRunException(BenchmarkError.TargetChanged);
                }

                if (connection is not null && (result.Outcome == BenchmarkOutcome.ClientTimeout || connection.State != HubConnectionState.Connected))
                {
                    await connection.DisposeAsync();
                    connection = null;
                }
            }
        }
        catch
        {
            stopWorkers.Cancel();
            throw;
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
    }

    private async Task AppendCheckpointAsync(Guid runId, BenchmarkCaseCheckpoint checkpoint, SemaphoreSlim journalWriter,
        CancellationToken cancellationToken)
    {
        await journalWriter.WaitAsync(cancellationToken);
        try
        {
            await store.AppendAsync(runId, checkpoint, cancellationToken);
        }
        finally
        {
            journalWriter.Release();
        }
    }

    private async Task<(BenchmarkCaseCheckpoint Checkpoint, bool TargetChanged)> MeasureAsync(HubConnection connection, BenchmarkCaseWork work,
        IBenchmarkEvaluator? evaluator, ActiveModuleDto target, int timeoutSeconds, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var request = work.Case.ExpectedExtraction is null && evaluator is not null
            ? evaluator.CreateRequest(work.Case) : new ChatRequestDto(work.Case.Prompt);
        var started = Stopwatch.GetTimestamp();
        ChatResponseDto response;
        try
        {
            response = await client.ChatAsync(connection, request with { ModuleId = target.ModuleId }, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return (work.Checkpoint with
            {
                Outcome = cancellationToken.IsCancellationRequested ? BenchmarkOutcome.Cancelled : BenchmarkOutcome.ClientTimeout,
                DurationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds
            }, false);
        }
        catch (TimeoutException)
        {
            return (work.Checkpoint with
            {
                Outcome = cancellationToken.IsCancellationRequested ? BenchmarkOutcome.Cancelled : BenchmarkOutcome.ClientTimeout,
                DurationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds
            }, false);
        }
        catch (BenchmarkRunException exception) when (exception.Error == BenchmarkError.TargetUnavailable)
        {
            return (work.Checkpoint with
            {
                Outcome = BenchmarkOutcome.Uncertain,
                DurationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds
            }, false);
        }

        var sample = work.Checkpoint with { DurationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds };
        if (response.ErrorCode is null && response.RuntimeRevision != target.RuntimeRevision)
        {
            return (sample with { Outcome = BenchmarkOutcome.Failed }, true);
        }

        if (response.ErrorCode is not null || string.IsNullOrWhiteSpace(response.Text))
        {
            return (sample with
            {
                Outcome = response.ErrorCode == ChatErrorCode.ProviderTimeout
                ? BenchmarkOutcome.ProviderTimeout : BenchmarkOutcome.Failed
            }, false);
        }

        sample = sample with { Outcome = BenchmarkOutcome.Succeeded };
        if (sample.Warmup)
        {
            return (sample, false);
        }

        if (work.Case.ExpectedExtraction is not { } expected)
        {
            return (sample with { Score = evaluator?.Evaluate(work.Case, response.Text) ?? BenchmarkScore.Unscored }, false);
        }

        var extraction = StructuredExtractionEvaluator.Evaluate(expected, response.Text);
        return (sample with
        {
            Score = extraction.StructuredExact && extraction.MatchesCorrect ? BenchmarkScore.Correct : BenchmarkScore.Incorrect,
            Extraction = extraction
        }, false);
    }

    private async Task<(BenchmarkCaseCheckpoint Checkpoint, bool TargetChanged)> MeasureDialogueAsync(BenchmarkCaseCheckpoint checkpoint,
        BenchmarkDialogueTurnDto[] turns, BenchmarkOptions profile, ActiveModuleDto target, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(profile.CaseTimeoutSeconds));
        var token = deadline.Token;
        var started = Stopwatch.GetTimestamp();
        var observations = new List<BenchmarkTurnResultDto>(turns.Length);
        var outcome = BenchmarkOutcome.Succeeded;
        var targetChanged = false;
        HubConnection? connection = null;
        try
        {
            EnsureTargetMatches(target, await client.GetActiveTargetAsync(target.ModuleId, profile.ConnectionTimeoutSeconds, token));
            var session = await client.CreateSessionAsync(profile.ConnectionTimeoutSeconds, token);
            var sessionId = session.Session.SessionId;
            var main = session.MainHistoryId;
            var history = main;
            ClothingSearchCriteriaDto? mainCriteria = null;
            ClothingSearchCriteriaDto? criteria = null;
            connection = await client.ConnectAsync(profile.ConnectionTimeoutSeconds, token, useSession: true);
            for (var index = 0; index < turns.Length; index++)
            {
                var fixture = turns[index];
                if (fixture.History == BenchmarkHistoryAction.Main)
                {
                    history = main;
                    criteria = mainCriteria;
                }

                if (fixture.Reopen)
                {
                    await connection.DisposeAsync();
                    connection = null;
                    var reopened = await client.ReopenSessionAsync(sessionId, profile.ConnectionTimeoutSeconds, token);
                    if (reopened.Session.SessionId != sessionId || !reopened.Histories.Any(item => item.HistoryId == history))
                    {
                        throw new BenchmarkRunException(BenchmarkError.TargetUnavailable);
                    }

                    EnsureTargetMatches(target, await client.GetActiveTargetAsync(target.ModuleId, profile.ConnectionTimeoutSeconds, token));
                    connection = await client.ConnectAsync(profile.ConnectionTimeoutSeconds, token, useSession: true);
                }

                var branch = fixture.History == BenchmarkHistoryAction.Branch;
                var request = new ChatRequestDto(fixture.Prompt)
                {
                    SessionId = sessionId,
                    HistoryId = history,
                    RequestId = Guid.NewGuid(),
                    ModuleId = target.ModuleId,
                    Branch = branch ? new HistoryBranchDto(HistoryPurpose.Task, $"benchmark-{index + 1}") : null
                };
                var (measured, receipt, changed) = await MeasureTurnAsync(connection, request, fixture, index + 1, branch ? null : criteria,
                    target, profile.ConnectionTimeoutSeconds, token, cancellationToken);
                observations.Add(measured);
                if (measured.Outcome != BenchmarkOutcome.Succeeded || receipt is null || changed)
                {
                    outcome = measured.Outcome;
                    targetChanged = changed;
                    break;
                }

                history = receipt.HistoryId;
                criteria = fixture.Expected.Criteria ?? (branch ? null : criteria);
                if (history == main)
                {
                    mainCriteria = criteria;
                }
            }
        }
        catch (BenchmarkRunException exception) when (exception.Error is BenchmarkError.TargetUnavailable or BenchmarkError.TargetChanged)
        {
            outcome = BenchmarkOutcome.Failed;
            targetChanged = exception.Error == BenchmarkError.TargetChanged;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = cancellationToken.IsCancellationRequested ? BenchmarkOutcome.Cancelled : BenchmarkOutcome.ClientTimeout;
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }

        var score = outcome != BenchmarkOutcome.Succeeded || checkpoint.Warmup || observations.Count != turns.Length
            || observations.Any(turn => turn.Correct is null) ? BenchmarkScore.Unscored
            : observations.All(turn => turn.Correct == true) ? BenchmarkScore.Correct : BenchmarkScore.Incorrect;
        return (checkpoint with
        {
            Outcome = outcome,
            Score = score,
            DurationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            Turns = observations.ToArray()
        }, targetChanged);
    }

    private async Task<(BenchmarkTurnResultDto Result, ChatTurnReceiptDto? Receipt, bool TargetChanged)> MeasureTurnAsync(HubConnection connection,
        ChatRequestDto request, BenchmarkDialogueTurnDto fixture, int number, ClothingSearchCriteriaDto? previous, ActiveModuleDto target,
        int timeoutSeconds, CancellationToken deadline, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        ChatResponseDto? response = null;
        var outcome = BenchmarkOutcome.Succeeded;
        try
        {
            response = await client.ChatAsync(connection, request, deadline);
            outcome = response.ErrorCode switch
            {
                null => BenchmarkOutcome.Succeeded,
                ChatErrorCode.ProviderTimeout => BenchmarkOutcome.ProviderTimeout,
                _ => BenchmarkOutcome.Failed
            };
        }
        catch (Exception exception) when (exception is TimeoutException || exception is OperationCanceledException && deadline.IsCancellationRequested)
        {
            outcome = cancellationToken.IsCancellationRequested ? BenchmarkOutcome.Cancelled : BenchmarkOutcome.ClientTimeout;
        }
        catch (BenchmarkRunException exception) when (exception.Error == BenchmarkError.TargetUnavailable)
        {
            outcome = BenchmarkOutcome.Uncertain;
        }

        var duration = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // After an interrupted or failed dispatch, observe the same request without issuing another chat request.
        using var reconciliation = outcome == BenchmarkOutcome.Succeeded ? null : new CancellationTokenSource(BenchmarkLimits.FinalizationTimeout);
        var details = await InspectTurnAsync(request, timeoutSeconds, reconciliation?.Token ?? deadline);
        if (outcome == BenchmarkOutcome.Succeeded && details is null && deadline.IsCancellationRequested)
        {
            outcome = cancellationToken.IsCancellationRequested ? BenchmarkOutcome.Cancelled : BenchmarkOutcome.ClientTimeout;
        }

        var usage = ReadUsage(details?.Usage, target.RuntimeRevision?.BenchmarkPolicy?.ContextWindowTokens);
        if (outcome != BenchmarkOutcome.Succeeded || response is null)
        {
            return (new(number, outcome, duration, null, null, usage, null), details?.Receipt, false);
        }

        var changed = !MatchesExecution(target.RuntimeRevision, response, fixture.IsPageRequest);
        var receipt = details?.Receipt;
        if (changed || receipt != response.Turn || details?.Response?.CorrelationId != response.CorrelationId
            || receipt is not { Status: ChatTurnStatus.Completed } || receipt.RequestId != request.RequestId || receipt.SessionId != request.SessionId
            || usage is null || details?.Usage?.SessionId != request.SessionId)
        {
            return (new(number, changed ? BenchmarkOutcome.Failed : BenchmarkOutcome.Uncertain, duration, null, null, usage, null), receipt, changed);
        }

        var sameHistory = receipt.HistoryId == request.HistoryId;
        bool? isolated = request.Branch is not null ? !sameHistory
            : fixture.History == BenchmarkHistoryAction.Main || fixture.Reopen || !sameHistory ? sameHistory : null;
        var evaluation = AdvancedClothingEvaluator.Evaluate(fixture.Expected, previous, response, isolated,
            fixture.IsPageRequest ? usage.ModelCalls == 0 && usage.ProviderTokens is null : null);
        return (new(number, outcome, duration, evaluation?.Correct, evaluation, usage, response.RuntimeRevision?.PromptSha256), receipt, false);
    }

    private async Task<ChatTurnDetailDto?> InspectTurnAsync(ChatRequestDto request, int timeoutSeconds, CancellationToken cancellationToken)
    {
        if (request.SessionId is not { } sessionId || request.RequestId is not { } requestId)
        {
            throw new InvalidOperationException("The benchmark turn has no request identity.");
        }

        try
        {
            return await client.GetTurnAsync(sessionId, requestId, timeoutSeconds, cancellationToken);
        }
        catch (BenchmarkRunException exception) when (exception.Error == BenchmarkError.TargetUnavailable)
        {
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static bool MatchesExecution(ChatRuntimeRevisionDto? planned, ChatResponseDto response, bool pageRequest)
    {
        if (planned?.BenchmarkPolicy is not { } policy || response.ClothingSearchOutcome == ClothingSearchOutcome.StalePage
            || (response.ClothingSearch is { } page && page.CatalogRevision != planned.Catalog))
        {
            return false;
        }

        if (pageRequest)
        {
            return response.RuntimeRevision is null;
        }

        var actual = response.RuntimeRevision;
        return actual is { PromptSha256.Length: BenchmarkLimits.Sha256HexLength }
            && actual.ContextWindowTokens == policy.ContextWindowTokens && actual.MaxTokens == policy.MaxOutputTokens
            && (actual with
            {
                PromptSha256 = actual.PromptTemplateSha256,
                PromptTemplateSha256 = null,
                ContextWindowTokens = planned.ContextWindowTokens,
                MaxTokens = planned.MaxTokens,
                CatalogSeedFingerprint = planned.CatalogSeedFingerprint
            }) == planned;
    }

    private static BenchmarkTurnUsageDto? ReadUsage(SessionUsageDto? usage, int? contextWindow)
    {
        if (usage is null)
        {
            return null;
        }

        var calls = usage.ReportedCallCount + usage.UnreportedCallCount + usage.ReservedCallCount;
        double? utilization = contextWindow is > 0 && usage.ReportedTokens?.Input is { } input ? (double)input / contextWindow.Value : null;
        return new BenchmarkTurnUsageDto(usage.ReportedTokens, usage.UnpricedCallCount == 0 && usage.ReservedCallCount == 0 ? usage.EstimatedCosts : null,
            usage.ReportedCallCount, calls, usage.UncertainCallCount + usage.ReservedCallCount, utilization);
    }
}
