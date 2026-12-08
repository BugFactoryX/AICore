namespace AICore.Benchmark.Execution;

internal sealed class BenchmarkRunner(BenchmarkApiClient client, BenchmarkResultStore store,
    IEnumerable<IBenchmarkEvaluator> evaluators)
{
    public IBenchmarkEvaluator? FindEvaluator(string moduleId) =>
        evaluators.SingleOrDefault(item => string.Equals(item.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase));

    public static void EnsureTargetMatches(ActiveModuleDto expected, ActiveModuleDto actual)
    {
        if (!BenchmarkRunSnapshot.SameTarget(expected, actual))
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
                if (connection is null)
                {
                    connection = await client.ConnectAsync(profile.ConnectionTimeoutSeconds, cancellationToken);
                    var activeTarget = await client.GetActiveTargetAsync(target.ModuleId, profile.ConnectionTimeoutSeconds, cancellationToken);
                    EnsureTargetMatches(target, activeTarget);
                }

                await AppendCheckpointAsync(runId, work.Checkpoint, journalWriter, cancellationToken);

                var result = await MeasureAsync(connection, work, evaluator, target.ModuleId, profile.CaseTimeoutSeconds, cancellationToken);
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
                if (result.Outcome == BenchmarkOutcome.ClientTimeout || connection.State != HubConnectionState.Connected)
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

    private async Task<BenchmarkCaseCheckpoint> MeasureAsync(HubConnection connection, BenchmarkCaseWork work,
        IBenchmarkEvaluator? evaluator, string moduleId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var request = work.Case.ExpectedExtraction is null && evaluator is not null
            ? evaluator.CreateRequest(work.Case) : new ChatRequestDto(work.Case.Prompt);
        var started = Stopwatch.GetTimestamp();
        ChatResponseDto? response;
        try
        {
            response = await client.ChatAsync(connection, request with { ModuleId = moduleId }, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return work.Checkpoint with
            {
                Outcome = cancellationToken.IsCancellationRequested ? BenchmarkOutcome.Cancelled : BenchmarkOutcome.ClientTimeout,
                DurationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds
            };
        }
        catch (BenchmarkRunException exception) when (exception.Error == BenchmarkError.TargetUnavailable)
        {
            response = null;
        }

        var sample = work.Checkpoint with { DurationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds };
        if (response is not { ErrorCode: null } || string.IsNullOrWhiteSpace(response.Text))
        {
            return sample with { Outcome = response?.ErrorCode == ChatErrorCode.ProviderTimeout
                ? BenchmarkOutcome.ProviderTimeout : BenchmarkOutcome.Failed };
        }

        sample = sample with { Outcome = BenchmarkOutcome.Succeeded };
        if (sample.Warmup)
        {
            return sample;
        }

        if (work.Case.ExpectedExtraction is not { } expected)
        {
            return sample with { Score = evaluator?.Evaluate(work.Case, response.Text) ?? BenchmarkScore.Unscored };
        }

        var extraction = StructuredExtractionEvaluator.Evaluate(expected, response.Text);
        return sample with
        {
            Score = extraction.StructuredExact && extraction.MatchesCorrect ? BenchmarkScore.Correct : BenchmarkScore.Incorrect,
            Extraction = extraction
        };
    }
}
