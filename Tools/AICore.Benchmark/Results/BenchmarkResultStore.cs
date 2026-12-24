namespace AICore.Benchmark.Results;

internal sealed class BenchmarkResultStore(Lazy<LocalDataPaths> paths, Func<CancellationToken, Task>? beforeJournalRead = null,
    Func<CancellationToken, Task>? afterJournalRead = null)
{
    private const int MaxResultBytes = 1024 * 1024;
    private const int WindowsReplaceRetries = 8;
    private const int WindowsAccessDenied = unchecked((int)0x80070005);
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private const string PublishedDirectory = "published";
    private const string RunSnapshot = "run.json";
    private const string CaseJournal = "cases.jsonl";
    private const string MarkdownReport = "report.md";
    private const string JsonReport = "summary.json";
    private static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(25);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    private static readonly JsonSerializerOptions ReportOptions = new(JsonOptions) { WriteIndented = true };

    public FileStream AcquireSlot()
    {
        var root = paths.Value.BenchmarkDirectory;
        CreatePrivateDirectory(root);
        return OpenLease(Path.Combine(root, "active.lock")) ?? throw new BenchmarkRunException(BenchmarkError.Busy);
    }

    public FileStream AcquireRun(Guid runId)
    {
        var path = RunDirectory(runId);
        CreatePrivateDirectory(path);
        return OpenLease(Path.Combine(path, "run.lock")) ?? throw new BenchmarkRunException(BenchmarkError.Busy);
    }

    public bool IsRunOwned(Guid runId)
    {
        try
        {
            using var probe = OpenLease(Path.Combine(RunDirectory(runId), "run.lock"), observeOnly: true);
            return probe is null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    public async Task<BenchmarkRunSnapshot?> ReadRunAsync(Guid runId, CancellationToken cancellationToken)
    {
        var directory = RunDirectory(runId);
        var published = Path.Combine(directory, PublishedDirectory);
        LocalDataAccess.ValidateDirectory(published);
        LocalDataAccess.ValidateFile(Path.Combine(directory, MarkdownReport));
        LocalDataAccess.ValidateFile(Path.Combine(directory, JsonReport));
        LocalDataAccess.ValidateFile(Path.Combine(published, MarkdownReport));
        LocalDataAccess.ValidateFile(Path.Combine(published, JsonReport));
        var bytes = await ReadSharedAsync(Path.Combine(published, RunSnapshot), cancellationToken)
            ?? await ReadSharedAsync(Path.Combine(directory, RunSnapshot), cancellationToken);
        if (bytes is null)
        {
            return null;
        }

        var run = JsonSerializer.Deserialize<BenchmarkRunSnapshot>(bytes, JsonOptions);
        if (run is not { Request: { RequestId: var savedId } } || savedId != runId || !Enum.IsDefined(run.State))
        {
            throw new JsonException();
        }

        return run;
    }

    public Task SaveRunAsync(BenchmarkRunSnapshot run, CancellationToken cancellationToken) =>
        WriteAtomicAsync(Path.Combine(RunDirectory(run.Request.RequestId), RunSnapshot),
            JsonSerializer.SerializeToUtf8Bytes(run, ReportOptions), cancellationToken);

    public long GetJournalLength(Guid runId)
    {
        var path = Path.Combine(RunDirectory(runId), CaseJournal);
        LocalDataAccess.ValidateFile(path);
        var journal = new FileInfo(path);
        return journal.Exists ? journal.Length : 0;
    }

    public async Task<Dictionary<int, BenchmarkCaseCheckpoint>> ReadCasesAsync(Guid runId, CancellationToken cancellationToken,
        BenchmarkCaseWork[]? expectedWork = null, bool repairTail = true) =>
        (await ReadJournalAsync(runId, cancellationToken, expectedWork, repairTail)).Cases;

    public async Task<(Dictionary<int, BenchmarkCaseCheckpoint> Cases, int ByteCount)> ReadJournalAsync(Guid runId,
        CancellationToken cancellationToken, BenchmarkCaseWork[]? expectedWork = null, bool repairTail = true)
    {
        var path = Path.Combine(RunDirectory(runId), CaseJournal);
        var checkpoints = new Dictionary<int, BenchmarkCaseCheckpoint>();
        if (beforeJournalRead is not null)
        {
            await beforeJournalRead(cancellationToken);
        }

        var bytes = await ReadSharedAsync(path, cancellationToken);
        if (afterJournalRead is not null)
        {
            await afterJournalRead(cancellationToken);
        }

        if (bytes is null)
        {
            return (checkpoints, 0);
        }

        var validLength = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        foreach (var line in Encoding.UTF8.GetString(bytes, 0, validLength).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var item = JsonSerializer.Deserialize<BenchmarkCaseCheckpoint>(line, JsonOptions) ?? throw new JsonException();
            if (!Enum.IsDefined(item.Outcome) || !Enum.IsDefined(item.Score) || item.Sequence < 0)
            {
                throw new JsonException();
            }

            if (expectedWork is not null
                && (item.Sequence >= expectedWork.Length || !item.MatchesCase(expectedWork[item.Sequence].Checkpoint)))
            {
                throw new JsonException();
            }

            if (item.Outcome == BenchmarkOutcome.Started)
            {
                if (!checkpoints.TryAdd(item.Sequence, item))
                {
                    throw new JsonException();
                }
            }
            else if (checkpoints.TryGetValue(item.Sequence, out var previous)
                && previous.Outcome == BenchmarkOutcome.Started && previous.MatchesCase(item))
            {
                checkpoints[item.Sequence] = item;
            }
            else
            {
                throw new JsonException();
            }
        }

        if (repairTail && expectedWork is not null && validLength < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LocalDataAccess.ValidateFile(path);
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough);
            file.SetLength(validLength);
            await file.FlushAsync(cancellationToken);
        }

        return (checkpoints, bytes.Length);
    }

    public async Task AppendAsync(Guid runId, BenchmarkCaseCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        var path = Path.Combine(RunDirectory(runId), CaseJournal);
        LocalDataAccess.ValidateFile(path);
        await using var file = OpenPrivateFile(path, FileMode.Append, FileAccess.Write, FileShare.Read,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(checkpoint, JsonOptions) + "\n");
        if (file.Length + line.Length > MaxResultBytes)
        {
            throw new BenchmarkRunException(BenchmarkError.StorageFailure);
        }

        await file.WriteAsync(line, cancellationToken);
        await file.FlushAsync(cancellationToken);
    }

    public async Task PublishRunAsync(BenchmarkRunSnapshot run, CancellationToken cancellationToken)
    {
        var runId = run.Request.RequestId;
        var cases = await ReadCasesAsync(runId, cancellationToken);
        var result = BenchmarkReport.Create(run, cases.Values);
        var directory = RunDirectory(runId);
        var staging = Path.Combine(directory, $"report-{Guid.NewGuid():N}.tmp");
        CreatePrivateDirectory(staging);
        try
        {
            await WriteAtomicAsync(Path.Combine(staging, MarkdownReport),
                Encoding.UTF8.GetBytes(BenchmarkReport.ToMarkdown(result)), cancellationToken);
            await WriteAtomicAsync(Path.Combine(staging, JsonReport),
                JsonSerializer.SerializeToUtf8Bytes(result, ReportOptions), cancellationToken);
            await WriteAtomicAsync(Path.Combine(staging, RunSnapshot),
                JsonSerializer.SerializeToUtf8Bytes(run, ReportOptions), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // Same-volume rename commits the snapshot and both reports together.
            Directory.Move(staging, Path.Combine(directory, PublishedDirectory));
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                DeleteReportDirectory(staging);
            }
        }
    }

    public void DiscardReports(Guid runId)
    {
        var directory = RunDirectory(runId);
        var published = Path.Combine(directory, PublishedDirectory);
        LocalDataAccess.ValidateDirectory(published);
        if (Directory.Exists(published))
        {
            var retired = Path.Combine(directory, $"report-{Guid.NewGuid():N}.tmp");
            Directory.Move(published, retired);
            DeleteReportDirectory(retired);
        }

        try
        {
            DeletePrivateFile(Path.Combine(directory, MarkdownReport));
        }
        finally
        {
            DeletePrivateFile(Path.Combine(directory, JsonReport));
        }
    }

    private string RunDirectory(Guid runId)
    {
        if (runId == Guid.Empty)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        }

        var root = paths.Value.BenchmarkDirectory;
        var path = Path.Combine(root, runId.ToString("N"));
        LocalDataAccess.ValidateDirectory(root);
        LocalDataAccess.ValidateDirectory(path);
        return path;
    }

    private static void CreatePrivateDirectory(string path)
    {
        LocalDataAccess.ValidateDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(path, mode);
        }

        LocalDataAccess.ValidateDirectory(path);
    }

    private static FileStream? OpenLease(string path, bool observeOnly = false)
    {
        try
        {
            LocalDataAccess.ValidateFile(path);
            return observeOnly
                ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : OpenPrivateFile(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (LocalDataAccess.IsSharingViolation(exception))
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadSharedAsync(string path, CancellationToken cancellationToken)
    {
        LocalDataAccess.ValidateFile(path);
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.Asynchronous);
            if (file.Length > MaxResultBytes)
            {
                throw new JsonException();
            }

            var bytes = new byte[file.Length];
            var read = await file.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
            return read == bytes.Length ? bytes : bytes[..read];
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static async Task WriteAtomicAsync(string destination, byte[] bytes, CancellationToken cancellationToken)
    {
        LocalDataAccess.ValidateFile(destination);
        var temporary = $"{destination}.{Guid.NewGuid():N}.tmp";
        var temporaryCreated = false;
        try
        {
            await using (var file = OpenPrivateFile(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                temporaryCreated = true;
                await file.WriteAsync(bytes, cancellationToken);
                await file.FlushAsync(cancellationToken);
            }

            for (var attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    File.Move(temporary, destination, overwrite: true);
                    temporaryCreated = false;
                    break;
                }
                catch (Exception exception) when (OperatingSystem.IsWindows() && attempt < WindowsReplaceRetries
                    && exception.HResult is WindowsAccessDenied or WindowsSharingViolation)
                {
                    // Windows can reject replacement while a concurrent status reader has the file open.
                    await Task.Delay(ReplaceRetryDelay, cancellationToken);
                }
            }
        }
        finally
        {
            if (temporaryCreated)
            {
                File.Delete(temporary);
            }
        }
    }

    private static FileStream OpenPrivateFile(string path, FileMode mode, FileAccess access, FileShare share,
        FileOptions options = FileOptions.None)
    {
        var settings = new FileStreamOptions { Mode = mode, Access = access, Share = share, Options = options };
        if (!OperatingSystem.IsWindows())
        {
            settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, settings);
    }

    private static void DeleteReportDirectory(string directory)
    {
        DeletePrivateFile(Path.Combine(directory, MarkdownReport));
        DeletePrivateFile(Path.Combine(directory, JsonReport));
        DeletePrivateFile(Path.Combine(directory, RunSnapshot));
        Directory.Delete(directory);
    }

    private static void DeletePrivateFile(string path)
    {
        LocalDataAccess.ValidateFile(path);
        File.Delete(path);
    }
}
