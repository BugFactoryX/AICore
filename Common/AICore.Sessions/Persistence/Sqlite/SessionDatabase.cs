namespace AICore.Sessions.Persistence.Sqlite;

internal sealed class SessionDatabase(string databasePath, int timeoutSeconds,
    Action<SqliteTransaction, CancellationToken>? commitFinalization = null) : IDisposable
{
    private const int ApplicationId = 0x41494353;
    private const int InitialSchemaVersion = 1;
    private const int SchemaVersion = 2;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int FinalizationAttempts = 3;
    private const int ReadbackAttempts = 2;
    private const string Schema = """
        CREATE TABLE sessions (
            id TEXT NOT NULL PRIMARY KEY,
            create_request_id TEXT NOT NULL UNIQUE,
            original_title TEXT,
            title TEXT NOT NULL,
            status INTEGER NOT NULL,
            created_at INTEGER NOT NULL,
            updated_at INTEGER NOT NULL,
            version INTEGER NOT NULL
        );
        CREATE INDEX sessions_updated ON sessions(updated_at DESC, id DESC);

        CREATE TABLE histories (
            session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            id TEXT NOT NULL,
            parent_id TEXT,
            parent_anchor_entry_id TEXT,
            purpose INTEGER NOT NULL,
            scope_key TEXT,
            updated_at INTEGER NOT NULL,
            PRIMARY KEY (session_id, id),
            FOREIGN KEY (session_id, parent_id) REFERENCES histories(session_id, id) ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX main_history ON histories(session_id) WHERE parent_id IS NULL;

        CREATE TABLE turns (
            session_id TEXT NOT NULL,
            request_id TEXT NOT NULL,
            history_id TEXT NOT NULL,
            status INTEGER NOT NULL,
            module_id TEXT NOT NULL,
            connection_id TEXT NOT NULL,
            provider TEXT NOT NULL,
            model_id TEXT NOT NULL,
            started_at INTEGER NOT NULL,
            finished_at INTEGER,
            response_metadata TEXT,
            PRIMARY KEY (session_id, request_id),
            FOREIGN KEY (session_id, history_id) REFERENCES histories(session_id, id) ON DELETE CASCADE
        );
        CREATE INDEX turns_history ON turns(session_id, history_id);

        CREATE TABLE history_entries (
            session_id TEXT NOT NULL,
            id TEXT NOT NULL,
            request_id TEXT NOT NULL,
            history_id TEXT NOT NULL,
            sequence INTEGER NOT NULL,
            role INTEGER NOT NULL,
            content TEXT NOT NULL,
            created_at INTEGER NOT NULL,
            PRIMARY KEY (session_id, id),
            UNIQUE (session_id, history_id, sequence),
            UNIQUE (session_id, request_id, role),
            FOREIGN KEY (session_id, request_id) REFERENCES turns(session_id, request_id) ON DELETE CASCADE,
            FOREIGN KEY (session_id, history_id) REFERENCES histories(session_id, id) ON DELETE CASCADE
        );

        CREATE TABLE model_calls (
            session_id TEXT NOT NULL,
            id TEXT NOT NULL,
            request_id TEXT NOT NULL,
            status INTEGER NOT NULL,
            reported_input INTEGER,
            reported_output INTEGER,
            reported_total INTEGER,
            reported_cached INTEGER,
            reported_reasoning INTEGER,
            estimated_input INTEGER,
            estimated_output INTEGER,
            estimated_total INTEGER,
            estimated_cached INTEGER,
            estimated_reasoning INTEGER,
            cost_currency TEXT,
            cost_micros INTEGER,
            pricing_revision TEXT,
            PRIMARY KEY (session_id, id),
            FOREIGN KEY (session_id, request_id) REFERENCES turns(session_id, request_id) ON DELETE CASCADE
        );
        CREATE INDEX model_calls_turn ON model_calls(session_id, request_id);
        """;
    private const string MigrationToVersionTwo = """
        ALTER TABLE turns ADD COLUMN requested_history_id TEXT;
        ALTER TABLE turns ADD COLUMN requested_branch_purpose INTEGER;
        ALTER TABLE turns ADD COLUMN requested_branch_scope TEXT;
        UPDATE turns SET requested_history_id = history_id;
        ALTER TABLE model_calls ADD COLUMN reported_cache_write INTEGER;
        ALTER TABLE model_calls ADD COLUMN estimated_cache_write INTEGER;
        ALTER TABLE model_calls ADD COLUMN duration_ms INTEGER;
        ALTER TABLE model_calls ADD COLUMN reported_model_id TEXT;
        """;

    private readonly string _directory = Path.GetDirectoryName(databasePath)
        ?? throw new ArgumentException("The session database requires a directory.", nameof(databasePath));
    private FileStream? _lease;
    private SqliteConnection? _ownerConnection;

    public void Initialize(DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_lease is not null)
        {
            throw new InvalidOperationException("The session database is already open.");
        }

        EnsurePrivateDirectory(Path.GetDirectoryName(_directory) ?? throw new InvalidOperationException("Session storage requires a local data root."));
        EnsurePrivateDirectory(_directory);
        var leasePath = Path.ChangeExtension(databasePath, ".lock");
        LocalDataAccess.ValidateFile(leasePath);
        var lease = OpenPrivateFile(leasePath, FileMode.OpenOrCreate);
        SqliteConnection? connection = null;
        try
        {
            ValidateDatabaseFiles();
            if (!File.Exists(databasePath))
            {
                CreateDatabase(cancellationToken);
            }

            connection = Connect(databasePath);
            PrepareSchema(connection, cancellationToken);
            using var journal = Command(connection, null, "PRAGMA journal_mode = WAL;");
            if (journal.ExecuteScalar() is not string mode || !string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The session database requires WAL journal mode.");
            }

            ValidateDatabaseFiles();
            RecoverTurns(connection, now, cancellationToken);
            _ownerConnection = connection;
            _lease = lease;
        }
        catch (SqliteException)
        {
            throw new InvalidDataException("The session database could not be opened or initialized.");
        }
        finally
        {
            if (_ownerConnection is null)
            {
                try
                {
                    connection?.Dispose();
                }
                finally
                {
                    lease.Dispose();
                }
            }
        }
    }

    public T InTransaction<T>(bool write, CancellationToken cancellationToken, Func<SqliteConnection, SqliteTransaction, T> operation)
    {
        try
        {
            return ExecuteTransaction(write, cancellationToken, operation, out _);
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new SessionException(SessionErrorCode.StorageUnavailable);
        }
    }

    public T FinalizeTransaction<T>(CancellationToken cancellationToken, Func<SqliteConnection, SqliteTransaction, T> operation,
        Func<SqliteConnection, SqliteTransaction, T?> readCommitted) where T : class
    {
        var started = Stopwatch.GetTimestamp();
        for (var attempt = 1; ; attempt++)
        {
            var commitAttempted = false;
            try
            {
                var waitSeconds = FinalizationWaitSeconds(started, FinalizationAttempts - attempt + 1);
                return ExecuteTransaction(true, cancellationToken, operation, out commitAttempted, waitSeconds);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The failed transaction is disposed. Verify the outcome through a fresh read-only connection.
                if (commitAttempted && ReadFinalization(readCommitted, started, cancellationToken) is { } stored)
                {
                    return stored;
                }

                if (attempt == FinalizationAttempts || !IsContention(exception))
                {
                    throw new SessionException(SessionErrorCode.StorageUnavailable);
                }
            }
        }
    }

    public string CreateBackup(DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInitialized();
        ValidateDatabaseFiles();
        var backups = Path.Combine(_directory, "Backups");
        EnsurePrivateDirectory(backups);
        var name = string.Create(CultureInfo.InvariantCulture, $"sessions-{now.UtcDateTime:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        var temporary = Path.Combine(backups, name + ".tmp");
        var destination = Path.Combine(backups, name + ".sqlite3");
        using (OpenPrivateFile(temporary, FileMode.CreateNew))
        {
        }

        try
        {
            using (var source = Connect(databasePath, SqliteOpenMode.ReadOnly))
            using (var target = Connect(temporary))
            {
                source.BackupDatabase(target);
                VerifySchema(target);
            }

            LocalDataAccess.ValidateFile(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            return destination;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void Dispose()
    {
        try
        {
            _ownerConnection?.Dispose();
            _ownerConnection = null;
        }
        finally
        {
            _lease?.Dispose();
            _lease = null;
        }
    }

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            var value = parameter.Value is Guid id ? id.ToString("D") : parameter.Value ?? DBNull.Value;
            command.Parameters.Add(new SqliteParameter(parameter.Name, value));
        }

        return command;
    }

    private T ExecuteTransaction<T>(bool write, CancellationToken cancellationToken, Func<SqliteConnection, SqliteTransaction, T> operation,
        out bool commitAttempted, int? finalizationWaitSeconds = null)
    {
        commitAttempted = false;
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInitialized();
        ValidateDatabaseFiles();
        var mode = finalizationWaitSeconds.HasValue && !write ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite;
        using var connection = Connect(databasePath, mode, finalizationWaitSeconds);
        cancellationToken.ThrowIfCancellationRequested();
        using var transaction = connection.BeginTransaction(deferred: !write);
        cancellationToken.ThrowIfCancellationRequested();
        var result = operation(connection, transaction);
        cancellationToken.ThrowIfCancellationRequested();
        commitAttempted = true;
        if (finalizationWaitSeconds.HasValue && commitFinalization is not null)
        {
            commitFinalization(transaction, cancellationToken);
        }
        else
        {
            transaction.Commit();
        }

        return result;
    }

    private T? ReadFinalization<T>(Func<SqliteConnection, SqliteTransaction, T?> readCommitted, long started,
        CancellationToken cancellationToken) where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var waitSeconds = FinalizationWaitSeconds(started, ReadbackAttempts - attempt + 1);
                return ExecuteTransaction(false, cancellationToken, readCommitted, out _, waitSeconds);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (attempt == ReadbackAttempts || !IsContention(exception))
                {
                    throw new SessionException(SessionErrorCode.StorageUnavailable);
                }
            }
        }
    }

    private int FinalizationWaitSeconds(long started, int attemptsLeft)
    {
        // The driver accepts whole seconds. A zero command timeout would mean an unlimited wait.
        var remainingSeconds = timeoutSeconds - Stopwatch.GetElapsedTime(started).TotalSeconds;
        return Math.Max(1, (int)Math.Ceiling(remainingSeconds / attemptsLeft));
    }

    private static bool IsContention(Exception exception) =>
        exception is SqliteException { SqliteErrorCode: SqliteBusy or SqliteLocked };

    private static bool IsStorageFailure(Exception exception) =>
        exception is SqliteException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    private void CreateDatabase(CancellationToken cancellationToken)
    {
        var temporary = Path.Combine(_directory, $".sessions-{Guid.NewGuid():N}.tmp");
        using (OpenPrivateFile(temporary, FileMode.CreateNew))
        {
        }

        try
        {
            using (var connection = Connect(temporary))
            using (var transaction = connection.BeginTransaction())
            using (var schema = Command(connection, transaction,
                $"{Schema}\n{MigrationToVersionTwo}\nPRAGMA application_id = {ApplicationId};\nPRAGMA user_version = {SchemaVersion};"))
            {
                schema.ExecuteNonQuery();
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, databasePath);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private SqliteConnection Connect(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWrite, int? commandTimeout = null)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = commandTimeout ?? timeoutSeconds
        }.ToString());

        try
        {
            connection.Open();
            if (mode != SqliteOpenMode.ReadOnly)
            {
                using var durability = Command(connection, null, "PRAGMA synchronous = FULL;");
                durability.ExecuteNonQuery();
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void EnsureInitialized()
    {
        if (_lease is null)
        {
            throw new SessionException(SessionErrorCode.StorageUnavailable);
        }
    }

    private void ValidateDatabaseFiles()
    {
        LocalDataAccess.ValidateDirectory(Path.GetDirectoryName(_directory) ?? throw new InvalidOperationException("Missing session parent directory."));
        LocalDataAccess.ValidateDirectory(_directory);
        LocalDataAccess.ValidateFile(databasePath);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            LocalDataAccess.ValidateFile(databasePath + suffix);
        }
    }

    private static void PrepareSchema(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var version = ReadSchemaVersion(connection);
        CheckIntegrity(connection);
        if (version == InitialSchemaVersion)
        {
            using var transaction = connection.BeginTransaction();
            using var migration = Command(connection, transaction, $"{MigrationToVersionTwo}\nPRAGMA user_version = {SchemaVersion};");
            migration.ExecuteNonQuery();
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
        }
        else if (version != SchemaVersion)
        {
            throw new InvalidDataException("The session database has an unsupported schema version.");
        }
    }

    private static void VerifySchema(SqliteConnection connection)
    {
        if (ReadSchemaVersion(connection) != SchemaVersion)
        {
            throw new InvalidDataException("The session database has an unsupported schema version.");
        }

        CheckIntegrity(connection);
    }

    private static long ReadSchemaVersion(SqliteConnection connection)
    {
        using var id = Command(connection, null, "PRAGMA application_id;");
        using var version = Command(connection, null, "PRAGMA user_version;");
        if (!Equals(id.ExecuteScalar(), (long)ApplicationId) || version.ExecuteScalar() is not long value)
        {
            throw new InvalidDataException("The session database has an unsupported identity or schema version.");
        }

        return value;
    }

    private static void CheckIntegrity(SqliteConnection connection)
    {
        using var check = Command(connection, null, "PRAGMA quick_check(1);");
        if (!Equals(check.ExecuteScalar(), "ok"))
        {
            throw new InvalidDataException("The session database failed its integrity check.");
        }
    }

    private static void RecoverTurns(SqliteConnection connection, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction();
        using var recovery = Command(connection, transaction, """
            UPDATE sessions SET updated_at = max(updated_at, $now), version = version + 1
                WHERE id IN (SELECT session_id FROM turns WHERE status = $pending);
            UPDATE histories SET updated_at = max(updated_at, $now)
                WHERE (session_id, id) IN (SELECT session_id, history_id FROM turns WHERE status = $pending);
            UPDATE turns SET status = $interrupted, finished_at = max(started_at, $now) WHERE status = $pending;
            UPDATE model_calls SET status = $uncertain WHERE status = $reserved;
            """, ("$now", now.ToUnixTimeMilliseconds()), ("$interrupted", (int)ChatTurnStatus.Interrupted),
            ("$pending", (int)ChatTurnStatus.Pending), ("$uncertain", (int)ModelCallStatus.Uncertain),
            ("$reserved", (int)ModelCallStatus.Reserved));
        recovery.ExecuteNonQuery();
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    private static void EnsurePrivateDirectory(string path)
    {
        LocalDataAccess.ValidateDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        LocalDataAccess.ValidateDirectory(path);
    }

    private static FileStream OpenPrivateFile(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }
}
