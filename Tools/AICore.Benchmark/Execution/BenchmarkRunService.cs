namespace AICore.Benchmark.Execution;

public sealed class BenchmarkRunService : IHostedService
{
    private const string UnscoredRevision = "unscored";
    // A resumed run can move from Cancelled through Starting and Running to a terminal state.
    private const int MaxObservationAttempts = 4;

    private readonly BenchmarkScenarioLoader _scenarios;
    private readonly BenchmarkResultStore _store;
    private readonly BenchmarkApiClient _client;
    private readonly BenchmarkRunner _runner;
    private readonly ILogger<BenchmarkRunService> _logger;
    private readonly Lock _lifecycle = new();

    private TaskCompletionSource? _admission;
    private (Guid Id, CancellationTokenSource Cancellation, Task Completion)? _active;
    private BenchmarkRunSnapshot? _unpersistedFailure;
    private bool _stopping;

    internal BenchmarkRunService(BenchmarkScenarioLoader scenarios, BenchmarkResultStore store, BenchmarkApiClient client,
        BenchmarkRunner runner, ILogger<BenchmarkRunService> logger)
    {
        _scenarios = scenarios;
        _store = store;
        _client = client;
        _runner = runner;
        _logger = logger;
    }

    public Task<BenchmarkOptions[]> ListBenchmarksAsync(CancellationToken cancellationToken) => _scenarios.ListAsync(cancellationToken);

    public async Task<BenchmarkPlanDto?> GetProfilePlanAsync(string profileId, CancellationToken cancellationToken)
    {
        var scenario = await _scenarios.LoadAsync(profileId, cancellationToken);
        return scenario.Catalog is null ? null : CreateDialoguePlan(scenario,
            CreateWork(new BenchmarkRunRequestDto(Guid.Empty, profileId, CaseId: null, Parallelism: 1), scenario), AdvancedClothingEvaluator.Revision);
    }

    public Task<BenchmarkTestCaseDto> GetTestCaseAsync(string datasetId, string caseId, string? datasetFingerprint,
        CancellationToken cancellationToken) => _scenarios.GetTestCaseAsync(datasetId, caseId, datasetFingerprint, cancellationToken);

    public async Task<BenchmarkFailedCasesDto> GetFailedCasesAsync(Guid runId, string? caseId, int offset, int limit,
        CancellationToken cancellationToken)
    {
        if (offset < 0 || limit is < 1 or > BenchmarkLimits.MaxResultPageSize)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        }

        var (run, cases) = await ObserveAsync(runId, cancellationToken);
        return BenchmarkReport.FailedCases(run, cases, caseId, offset, limit);
    }

    public async Task<BenchmarkComparisonDto> CompareBenchmarksAsync(Guid baselineRunId, Guid candidateRunId,
        CancellationToken cancellationToken)
    {
        var (baseline, baselineCases) = await ObserveAsync(baselineRunId, cancellationToken);
        var (candidate, candidateCases) = await ObserveAsync(candidateRunId, cancellationToken);
        return BenchmarkReport.Compare(baseline, baselineCases, candidate, candidateCases);
    }

    public async Task<BenchmarkRunStatusDto> StartBenchmarkAsync(BenchmarkRunRequestDto request, CancellationToken cancellationToken)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProfileId)
            || request.Parallelism is < 1 or > BenchmarkLimits.MaxParallelism
            || (request.CaseId is not null && (string.IsNullOrWhiteSpace(request.CaseId) || request.CaseId.Length > BenchmarkLimits.MaxCaseIdLength)))
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        }

        return await BeginAsync(request.RequestId, request, cancellationToken);
    }

    public Task<BenchmarkRunStatusDto> ResumeBenchmarkAsync(Guid runId, CancellationToken cancellationToken) =>
        BeginAsync(runId, null, cancellationToken);

    public Task<BenchmarkRunStatusDto> GetStatusAsync(Guid runId, CancellationToken cancellationToken) =>
        ReadStatusAsync(runId, cancellationToken);

    public async Task<BenchmarkResultDto> GetResultsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var (run, cases) = await ObserveAsync(runId, cancellationToken);
        return BenchmarkReport.Create(run, cases);
    }

    public async Task<BenchmarkRunStatusDto> CancelBenchmarkAsync(Guid runId, CancellationToken cancellationToken)
    {
        bool cancelledHere;
        lock (_lifecycle)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cancelledHere = _active is { } active && active.Id == runId;
            if (cancelledHere)
            {
                _active?.Cancellation.Cancel();
            }
        }

        var status = await GetStatusAsync(runId, cancellationToken);
        return !cancelledHere && status.State is BenchmarkRunState.Starting or BenchmarkRunState.Running or BenchmarkRunState.Cancelling
            ? throw new BenchmarkRunException(BenchmarkError.NotLocalRun)
            : status;
    }

    public async Task<BenchmarkResultDto> WaitForResultAsync(Guid runId, CancellationToken cancellationToken)
    {
        Task? completion;
        lock (_lifecycle)
        {
            completion = _active is { } active && active.Id == runId ? active.Completion : null;
        }

        if (completion is not null)
        {
            await completion.WaitAsync(cancellationToken);
        }

        return await GetResultsAsync(runId, cancellationToken);
    }

    Task IHostedService.StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    async Task IHostedService.StopAsync(CancellationToken cancellationToken)
    {
        Task? admission;
        lock (_lifecycle)
        {
            _stopping = true;
            _active?.Cancellation.Cancel();
            admission = _admission?.Task;
        }

        if (admission is not null)
        {
            await admission.WaitAsync(cancellationToken);
        }

        Task? completion;
        lock (_lifecycle)
        {
            completion = _active?.Completion;
        }

        if (completion is not null)
        {
            await completion.WaitAsync(cancellationToken);
        }
    }

    private async Task<BenchmarkRunStatusDto> BeginAsync(Guid runId, BenchmarkRunRequestDto? request, CancellationToken cancellationToken)
    {
        var admission = await EnterAdmissionAsync(cancellationToken);
        try
        {
            if (request is not null && await ReadSnapshotAsync(runId, cancellationToken) is { } known)
            {
                return await GetExistingStatusAsync(known, request, cancellationToken);
            }

            var slot = _store.AcquireSlot();
            FileStream? lease = null;
            var transferred = false;
            try
            {
                // Check the ID again once competing writers are excluded.
                var existing = await ReadSnapshotAsync(runId, cancellationToken);
                if (existing is not null && request is not null)
                {
                    return await GetExistingStatusAsync(existing, request, cancellationToken);
                }

                var runRequest = request ?? existing?.Request ?? throw new BenchmarkRunException(BenchmarkError.RunNotFound);
                if (existing is not null && !existing.IsActive()
                    && existing.State is not (BenchmarkRunState.Cancelled or BenchmarkRunState.Interrupted)
                    && existing.Error != BenchmarkError.StorageFailure)
                {
                    throw new BenchmarkRunException(BenchmarkError.RunNotResumable);
                }

                var scenario = await _scenarios.LoadAsync(runRequest.ProfileId, cancellationToken);
                var work = CreateWork(runRequest, scenario);
                var plannedCases = work.Length - scenario.Profile.WarmupRequests;
                var evaluator = _runner.FindEvaluator(scenario.Profile.ModuleId);
                var evaluatorRevision = scenario.Catalog is not null ? AdvancedClothingEvaluator.Revision
                    : scenario.Cases[0].ExpectedExtraction is not null ? StructuredExtractionEvaluator.Revision : evaluator?.Revision ?? UnscoredRevision;
                var plan = CreateDialoguePlan(scenario, work, evaluatorRevision);
                var previousEvaluator = plan is not null && existing?.EvaluatorRevision == AdvancedClothingEvaluator.PreviousRevision
                    && existing.Plan == (plan with { EvaluatorRevision = AdvancedClothingEvaluator.PreviousRevision });
                if (existing is not null && (existing.Fingerprint != scenario.Fingerprint || existing.PlannedCases != plannedCases
                    || (existing.Plan != plan && !previousEvaluator)))
                {
                    throw new BenchmarkRunException(BenchmarkError.IncompatibleRun);
                }

                lease = _store.AcquireRun(runId);
                var cases = await _store.ReadCasesAsync(runId, cancellationToken, work, repairTail: !previousEvaluator);
                if (previousEvaluator && (cases.Count != work.Length || cases.Values.Any(item => item.Outcome == BenchmarkOutcome.Started)))
                {
                    throw new BenchmarkRunException(BenchmarkError.IncompatibleRun);
                }

                if (cases.Count != 0)
                {
                    if (existing is null)
                    {
                        throw new BenchmarkRunException(BenchmarkError.StorageFailure);
                    }

                    if (cases.Count < work.Length)
                    {
                        if (existing.EvaluatorRevision != evaluatorRevision || existing.Target is not { RuntimeRevision: not null } recorded)
                        {
                            throw new BenchmarkRunException(BenchmarkError.IncompatibleRun);
                        }

                        var current = await _client.GetActiveTargetAsync(scenario.Profile.ModuleId,
                            scenario.Profile.ConnectionTimeoutSeconds, cancellationToken);
                        BenchmarkRunner.EnsureCatalogMatches(plan?.Catalog, current);
                        BenchmarkRunner.EnsureTargetMatches(recorded, current, recordedLegacy: plan is null);
                    }
                }

                var run = existing is null
                    ? new BenchmarkRunSnapshot(runRequest, scenario.Fingerprint, DateTimeOffset.UtcNow, plannedCases,
                        BenchmarkRunState.Starting, EvaluatorRevision: evaluatorRevision, Plan: plan)
                    : existing with
                    {
                        State = BenchmarkRunState.Starting,
                        MeasuredSeconds = cases.Count == 0 ? 0 : existing.IsActive() ? null : existing.MeasuredSeconds,
                        EvaluatorRevision = cases.Count == 0 ? evaluatorRevision : existing.EvaluatorRevision,
                        Error = null
                    };
                var remaining = work.Where(item => !cases.ContainsKey(item.Checkpoint.Sequence)).ToArray();
                var status = run.ToDto(BenchmarkReport.Count(run, cases.Values));
                cancellationToken.ThrowIfCancellationRequested();
                await _store.SaveRunAsync(run, cancellationToken);
                _store.DiscardReports(runId);

                lock (_lifecycle)
                {
                    if (_unpersistedFailure?.Request.RequestId == runId)
                    {
                        _unpersistedFailure = null;
                    }

                    var cancellation = new CancellationTokenSource();
                    if (_stopping)
                    {
                        cancellation.Cancel();
                    }

                    var completion = ExecuteAsync(run, scenario.Profile, remaining, evaluator, slot, lease, cancellation, admission.Task);
                    _active = (runId, cancellation, completion);
                    transferred = true;
                }

                return status;
            }
            finally
            {
                if (!transferred)
                {
                    lease?.Dispose();
                    slot.Dispose();
                }
            }
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            throw new BenchmarkRunException(BenchmarkError.StorageFailure);
        }
        finally
        {
            lock (_lifecycle)
            {
                _admission = null;
                admission.SetResult();
            }
        }
    }

    private async Task<TaskCompletionSource> EnterAdmissionAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task currentAdmission;
            lock (_lifecycle)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_stopping)
                {
                    throw new BenchmarkRunException(BenchmarkError.Busy);
                }

                if (_admission is null)
                {
                    _admission = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    return _admission;
                }

                currentAdmission = _admission.Task;
            }

            await currentAdmission.WaitAsync(cancellationToken);
        }
    }

    private Task<BenchmarkRunStatusDto> GetExistingStatusAsync(BenchmarkRunSnapshot existing, BenchmarkRunRequestDto request,
        CancellationToken cancellationToken)
    {
        if (existing.Request != request)
        {
            throw new BenchmarkRunException(BenchmarkError.RequestConflict);
        }

        return ReadStatusAsync(request.RequestId, cancellationToken, existing);
    }

    private async Task ExecuteAsync(BenchmarkRunSnapshot run, BenchmarkOptions profile, BenchmarkCaseWork[] work,
        IBenchmarkEvaluator? evaluator, FileStream slot, FileStream lease, CancellationTokenSource cancellation, Task admission)
    {
        // Wait until the host can observe and cancel the task that owns these leases.
        await admission;
        var runId = run.Request.RequestId;
        try
        {
            if (work.Length == 0)
            {
                var state = cancellation.IsCancellationRequested ? BenchmarkRunState.Cancelled : BenchmarkRunState.Completed;
                await FinalizeAsync(run with { State = state });
                return;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(profile.RunTimeoutSeconds));
            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                var target = await _client.GetActiveTargetAsync(profile.ModuleId, profile.ConnectionTimeoutSeconds, deadline.Token);
                BenchmarkRunner.EnsureCatalogMatches(run.Plan?.Catalog, target);

                if (run.Target is { RuntimeRevision: not null } previous)
                {
                    BenchmarkRunner.EnsureTargetMatches(previous, target, recordedLegacy: run.Plan is null);
                }

                run = run with { Target = target, State = BenchmarkRunState.Running };
                await _store.SaveRunAsync(run, deadline.Token);
                var warmup = work.Where(item => item.Checkpoint.Warmup).ToArray();
                await _runner.RunCasesAsync(runId, warmup, 1, profile, target, evaluator, deadline.Token);

                var measured = work.Where(item => !item.Checkpoint.Warmup).ToArray();
                if (measured.Length > 0)
                {
                    var started = Stopwatch.GetTimestamp();
                    try
                    {
                        await _runner.RunCasesAsync(runId, measured, run.Request.Parallelism, profile, target, evaluator, deadline.Token);
                    }
                    finally
                    {
                        run = run with { MeasuredSeconds = run.MeasuredSeconds + Stopwatch.GetElapsedTime(started).TotalSeconds };
                    }
                }

                run = run with { State = BenchmarkRunState.Completed };
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                run = run with { State = BenchmarkRunState.Cancelled };
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                run = run with { State = BenchmarkRunState.Interrupted, Error = BenchmarkError.RunTimeout };
            }
            catch (BenchmarkRunException exception)
            {
                run = run with { State = BenchmarkRunState.Failed, Error = exception.Error };
            }
            catch (Exception)
            {
                _logger.LogError("Benchmark {RunId} did not finish its measurements.", runId);
                run = run with { State = BenchmarkRunState.Failed, Error = BenchmarkError.StorageFailure };
            }

            await FinalizeAsync(run);
        }
        finally
        {
            lock (_lifecycle)
            {
                lease.Dispose();
                slot.Dispose();
                _active = null;
                cancellation.Dispose();
            }
        }
    }

    private async Task FinalizeAsync(BenchmarkRunSnapshot run)
    {
        var runId = run.Request.RequestId;
        // Publish the terminal snapshot only after both reports have been written.
        using (var publishDeadline = new CancellationTokenSource(BenchmarkLimits.FinalizationTimeout))
        {
            try
            {
                await _store.PublishRunAsync(run, publishDeadline.Token);
                return;
            }
            catch (Exception exception) when (IsFinalizationFailure(exception))
            {
                _logger.LogError("Benchmark {RunId} could not publish its final results.", runId);
            }
        }

        try
        {
            _store.DiscardReports(runId);
        }
        catch (Exception exception) when (IsFinalizationFailure(exception))
        {
            _logger.LogError("Benchmark {RunId} could not discard its incomplete report files.", runId);
        }

        var failed = run with { State = BenchmarkRunState.Failed, Error = BenchmarkError.StorageFailure };
        using var snapshotDeadline = new CancellationTokenSource(BenchmarkLimits.FinalizationTimeout);
        try
        {
            await _store.SaveRunAsync(failed, snapshotDeadline.Token);
        }
        catch (Exception exception) when (IsFinalizationFailure(exception))
        {
            _logger.LogError("Benchmark {RunId} could not save its final state.", runId);
            lock (_lifecycle)
            {
                _unpersistedFailure = failed;
            }
        }
    }

    private async Task<BenchmarkRunStatusDto> ReadStatusAsync(Guid runId, CancellationToken cancellationToken,
        BenchmarkRunSnapshot? knownRun = null)
    {
        var (run, cases) = await ObserveAsync(runId, cancellationToken, knownRun);
        return run.ToDto(BenchmarkReport.Count(run, cases));
    }

    private async Task<(BenchmarkRunSnapshot Run, IReadOnlyCollection<BenchmarkCaseCheckpoint> Cases)> ObserveAsync(Guid runId,
        CancellationToken cancellationToken, BenchmarkRunSnapshot? knownRun = null)
    {
        try
        {
            var run = knownRun ?? await ReadSnapshotAsync(runId, cancellationToken) ?? throw new BenchmarkRunException(BenchmarkError.RunNotFound);
            for (var attempt = 0; attempt < MaxObservationAttempts; attempt++)
            {
                var journal = await _store.ReadJournalAsync(runId, cancellationToken);
                bool cancelling;
                lock (_lifecycle)
                {
                    cancelling = run.IsActive() && _active is { } active && active.Id == runId && active.Cancellation.IsCancellationRequested;
                }

                var interrupted = run.IsActive() && !_store.IsRunOwned(runId);
                // A publication or resume can change the state while the journal is being read.
                var latest = await ReadSnapshotAsync(runId, cancellationToken) ?? throw new BenchmarkRunException(BenchmarkError.RunNotFound);
                // A resumed run can publish an identical snapshot, or an owner can exit without publishing.
                var checkLength = interrupted || (!run.IsActive() && run.State != BenchmarkRunState.Completed);
                if (latest != run || (checkLength && _store.GetJournalLength(runId) != journal.ByteCount))
                {
                    run = latest;
                    continue;
                }

                if (interrupted)
                {
                    run = run with { State = BenchmarkRunState.Interrupted, MeasuredSeconds = null };
                }
                else if (cancelling)
                {
                    run = run with { State = BenchmarkRunState.Cancelling };
                }

                return (run, journal.Cases.Values);
            }

            throw new BenchmarkRunException(BenchmarkError.Busy);
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            throw new BenchmarkRunException(BenchmarkError.StorageFailure);
        }
    }

    private async Task<BenchmarkRunSnapshot?> ReadSnapshotAsync(Guid runId, CancellationToken cancellationToken)
    {
        BenchmarkRunSnapshot? fallback;
        bool ownedLocally;
        lock (_lifecycle)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fallback = _unpersistedFailure is { } failed && failed.Request.RequestId == runId ? failed : null;
            ownedLocally = _active is { } active && active.Id == runId;
        }

        try
        {
            var saved = await _store.ReadRunAsync(runId, cancellationToken);
            if (fallback is null || (saved is not null && (!saved.IsActive() || (!ownedLocally && _store.IsRunOwned(runId)))))
            {
                return saved;
            }
        }
        catch (Exception exception) when (fallback is not null && exception is (IOException or UnauthorizedAccessException))
        {
            // The host can still report a finalization failure while the file remains inaccessible.
        }

        return fallback;
    }

    private static bool IsStorageException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    private static bool IsFinalizationFailure(Exception exception) =>
        IsStorageException(exception) || exception is OperationCanceledException or BenchmarkRunException;

    private static BenchmarkCaseWork[] CreateWork(BenchmarkRunRequestDto request, BenchmarkScenario scenario)
    {
        var cases = request.CaseId is null
            ? scenario.Cases
            : scenario.Cases.Where(item => string.Equals(item.Id, request.CaseId, StringComparison.Ordinal)).ToArray();
        if (cases.Length == 0 || request.Parallelism < 1 || request.Parallelism > scenario.Profile.MaxParallelism)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        }

        var work = new List<BenchmarkCaseWork>();
        for (var index = 0; index < scenario.Profile.WarmupRequests; index++)
        {
            var testCase = cases[index % cases.Length];
            work.Add(new BenchmarkCaseWork(testCase, new BenchmarkCaseCheckpoint(work.Count, testCase.Id, index + 1, Warmup: true)));
        }

        for (var repetition = 1; repetition <= scenario.Profile.Repetitions; repetition++)
        {
            foreach (var testCase in cases)
            {
                work.Add(new BenchmarkCaseWork(testCase, new BenchmarkCaseCheckpoint(work.Count, testCase.Id, repetition, Warmup: false)));
            }
        }

        return work.ToArray();
    }

    private static BenchmarkPlanDto? CreateDialoguePlan(BenchmarkScenario scenario, BenchmarkCaseWork[] work, string evaluatorRevision)
    {
        if (scenario.Catalog is not { } catalog)
        {
            return null;
        }

        var measured = work.Where(item => !item.Checkpoint.Warmup).SelectMany(item => item.Case.Turns ?? []).ToArray();
        var warmup = work.Where(item => item.Checkpoint.Warmup).SelectMany(item => item.Case.Turns ?? []).ToArray();
        return new BenchmarkPlanDto(catalog, evaluatorRevision, measured.Length, measured.Count(turn => !turn.IsPageRequest),
            warmup.Length, warmup.Count(turn => !turn.IsPageRequest), scenario.Profile.Repetitions);
    }
}
