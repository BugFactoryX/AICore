namespace AICore.Sessions.Persistence.Sqlite;

internal sealed class SqliteSessionStore(LocalDataPaths paths, SessionsOptions options, SessionDatabase? database = null) : ISessionStore, IDisposable
{
    private const int TokenColumnCount = 6;
    private const string CountedTokens = """
        CASE WHEN c.reported_input IS NOT NULL AND c.reported_output IS NOT NULL
            THEN max(coalesce(c.reported_total, 0), c.reported_input + c.reported_output)
            WHEN c.reported_total IS NOT NULL OR c.estimated_total IS NOT NULL
            THEN max(coalesce(c.reported_total, c.estimated_total),
                max(coalesce(c.reported_input, 0), coalesce(c.reported_cached, 0) + coalesce(c.reported_cache_write, 0))
                + max(coalesce(c.reported_output, 0), coalesce(c.reported_reasoning, 0))) END
        """;
    private const string UsageFilter = """
        FROM model_calls c JOIN turns t ON t.session_id = c.session_id AND t.request_id = c.request_id
        WHERE c.session_id = $session AND ($history IS NULL OR t.history_id = $history) AND c.status <> $skipped
        """;
    private readonly SessionDatabase _database = database ?? new(paths.GetSessionDatabaseFile(options.Scope), options.StorageTimeoutSeconds);

    public void Initialize(DateTimeOffset now, CancellationToken cancellationToken) => _database.Initialize(now, cancellationToken);

    public string CreateBackup(DateTimeOffset now, CancellationToken cancellationToken) => options.Scope == SessionDataScope.Interactive
        ? _database.CreateBackup(now, cancellationToken) : throw new SessionException(SessionErrorCode.InvalidRequest);

    public CreatedSession Create(Session session, CancellationToken cancellationToken) =>
        _database.InTransaction(true, cancellationToken, (connection, transaction) =>
        {
            Guid? existing = null;
            using (var find = SessionDatabase.Command(connection, transaction,
                "SELECT id, original_title FROM sessions WHERE create_request_id = $id;", ("$id", session.CreateRequestId)))
            using (var reader = find.ExecuteReader())
            {
                if (reader.Read())
                {
                    if (ReadString(reader, 1) != session.RequestedTitle)
                    {
                        throw new SessionException(SessionErrorCode.Conflict);
                    }

                    existing = reader.GetGuid(0);
                }
            }

            if (existing is { } id)
            {
                return new CreatedSession(ReadDetail(connection, transaction, id), Created: false);
            }

            var summary = session.Summary;
            using var insert = SessionDatabase.Command(connection, transaction, """
                INSERT INTO sessions (id, create_request_id, original_title, title, status, created_at, updated_at, version)
                VALUES ($id, $request, $original, $title, $status, $created, $updated, $version);
                """, ("$id", summary.SessionId), ("$request", session.CreateRequestId), ("$original", session.RequestedTitle),
                ("$title", summary.Title), ("$status", (int)summary.Status), ("$created", summary.CreatedAtUtc.ToUnixTimeMilliseconds()),
                ("$updated", summary.UpdatedAtUtc.ToUnixTimeMilliseconds()), ("$version", summary.Version));
            RequireOneChange(insert);
            InsertHistory(connection, transaction, session.MainHistory);
            return new CreatedSession(ReadDetail(connection, transaction, summary.SessionId), Created: true);
        });

    public SessionListDto List(SessionStatus? status, SessionListPosition? before, int limit, CancellationToken cancellationToken) =>
        _database.InTransaction(false, cancellationToken, (connection, transaction) =>
        {
            using var command = SessionDatabase.Command(connection, transaction, """
                SELECT id, title, status, created_at, updated_at, version
                FROM sessions
                WHERE ($status IS NULL OR status = $status)
                    AND ($before IS NULL OR updated_at < $before OR (updated_at = $before AND id < $id))
                ORDER BY updated_at DESC, id DESC LIMIT $limit;
                """, ("$status", (int?)status), ("$before", before?.UpdatedAtMilliseconds), ("$id", before?.SessionId), ("$limit", limit + 1));
            using var reader = command.ExecuteReader();
            var items = new List<SessionSummaryDto>(limit + 1);
            while (reader.Read())
            {
                items.Add(ReadSummary(reader));
            }

            string? next = null;
            if (items.Count > limit)
            {
                items.RemoveAt(limit);
                var last = items[^1];
                next = new SessionListPosition(last.UpdatedAtUtc.ToUnixTimeMilliseconds(), last.SessionId).Encode(status);
            }

            return new SessionListDto(items.ToArray(), next);
        });

    public SessionDetailDto Get(Guid sessionId, CancellationToken cancellationToken) =>
        _database.InTransaction(false, cancellationToken, (connection, transaction) => ReadDetail(connection, transaction, sessionId));

    public SessionDetailDto Update(Guid sessionId, UpdateSessionRequestDto request, DateTimeOffset updatedAt, CancellationToken cancellationToken) =>
        _database.InTransaction(true, cancellationToken, (connection, transaction) =>
        {
            var existing = RequireSession(connection, transaction, sessionId);
            Session.RequireVersion(existing, request.ExpectedVersion);
            var title = request.Title ?? existing.Title;
            var status = request.Status ?? existing.Status;
            if (status != existing.Status && status == SessionStatus.Archived)
            {
                RejectPending(connection, transaction, sessionId, null);
            }

            if (title != existing.Title || status != existing.Status)
            {
                using var change = SessionDatabase.Command(connection, transaction, """
                    UPDATE sessions SET title = $title, status = $status, updated_at = max(updated_at, $now), version = version + 1
                    WHERE id = $id;
                    """, ("$title", title), ("$status", (int)status), ("$now", updatedAt.ToUnixTimeMilliseconds()), ("$id", sessionId));
                RequireOneChange(change);
            }

            return ReadDetail(connection, transaction, sessionId);
        });

    public void Delete(Guid sessionId, long expectedVersion, CancellationToken cancellationToken)
    {
        var deleted = _database.InTransaction(true, cancellationToken, (connection, transaction) =>
        {
            Session.RequireVersion(RequireSession(connection, transaction, sessionId), expectedVersion);
            RejectPending(connection, transaction, sessionId, null);
            using var deletion = SessionDatabase.Command(connection, transaction, "DELETE FROM sessions WHERE id = $id;", ("$id", sessionId));
            return deletion.ExecuteNonQuery() == 1;
        });
        if (!deleted)
        {
            throw new SessionException(SessionErrorCode.Conflict);
        }
    }

    public HistorySummaryDto AddHistory(History history, CancellationToken cancellationToken) =>
        _database.InTransaction(true, cancellationToken, (connection, transaction) =>
        {
            Session.RequireActive(RequireSession(connection, transaction, history.SessionId));
            var summary = history.Summary;
            if (summary.ParentHistoryId is not { } parentId)
            {
                throw new SessionException(SessionErrorCode.InvalidRequest);
            }

            RequireHistory(connection, transaction, history.SessionId, parentId);
            if (summary.ParentAnchorEntryId is { } anchor)
            {
                using var find = SessionDatabase.Command(connection, transaction, """
                    SELECT 1 FROM history_entries WHERE session_id = $session AND history_id = $parent AND id = $entry;
                    """, ("$session", history.SessionId), ("$parent", parentId), ("$entry", anchor));
                if (find.ExecuteScalar() is null)
                {
                    throw new SessionException(SessionErrorCode.NotFound);
                }
            }

            InsertHistory(connection, transaction, history);
            TouchConversation(connection, transaction, history.SessionId, parentId, summary.UpdatedAtUtc);
            return summary;
        });

    public HistoryPageDto GetEntries(Guid sessionId, Guid historyId, long? before, int limit, CancellationToken cancellationToken) =>
        _database.InTransaction(false, cancellationToken, (connection, transaction) =>
        {
            RequireHistory(connection, transaction, sessionId, historyId);
            return ReadEntries(connection, transaction, sessionId, historyId, before, limit, null);
        });

    public HistoryPageDto GetContextPage(ChatTurnReceiptDto turn, long? before, int limit, CancellationToken cancellationToken) =>
        _database.InTransaction(false, cancellationToken, (connection, transaction) =>
            ReadEntries(connection, transaction, turn.SessionId, turn.HistoryId, before, limit, turn.Route));

    public SessionUsageDto GetUsage(Guid sessionId, Guid? historyId, CancellationToken cancellationToken) =>
        _database.InTransaction(false, cancellationToken, (connection, transaction) =>
        {
            if (historyId is { } history)
            {
                RequireHistory(connection, transaction, sessionId, history);
            }
            else
            {
                RequireSessionExists(connection, transaction, sessionId);
            }

            return ReadUsage(connection, transaction, sessionId, historyId, requestId: null);
        });

    private static SessionUsageDto ReadUsage(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid? historyId,
        Guid? requestId)
    {
        using var totals = SessionDatabase.Command(connection, transaction, $"""
            SELECT CASE WHEN $request IS NULL OR count(reported_input) = count(*) THEN sum(reported_input) END,
                   CASE WHEN $request IS NULL OR count(reported_output) = count(*) THEN sum(reported_output) END,
                   CASE WHEN $request IS NULL OR count(reported_total) = count(*) THEN sum(reported_total) END,
                   CASE WHEN $request IS NULL OR count(reported_cached) = count(*) THEN sum(reported_cached) END,
                   CASE WHEN $request IS NULL OR count(reported_reasoning) = count(*) THEN sum(reported_reasoning) END,
                   CASE WHEN $request IS NULL OR count(reported_cache_write) = count(*) THEN sum(reported_cache_write) END,
                   sum(estimated_input), sum(estimated_output), sum(estimated_total), sum(estimated_cached), sum(estimated_reasoning), sum(estimated_cache_write),
                   count(CASE WHEN reported_input IS NOT NULL OR reported_output IS NOT NULL OR reported_total IS NOT NULL
                                OR reported_cached IS NOT NULL OR reported_reasoning IS NOT NULL OR reported_cache_write IS NOT NULL THEN 1 END),
                   count(*), CASE WHEN count(*) = count({CountedTokens}) THEN sum({CountedTokens}) END,
                   count(CASE WHEN c.status = $reserved THEN 1 END), count(CASE WHEN c.status = $uncertain THEN 1 END),
                   sum(CASE WHEN c.status = $reserved THEN c.estimated_total END), count(c.cost_micros),
                   count(CASE WHEN c.status = $reserved THEN c.cost_micros END)
            {UsageFilter} AND ($request IS NULL OR c.request_id = $request);
            """, ("$session", sessionId), ("$history", historyId), ("$request", requestId), ("$skipped", (int)ModelCallStatus.NotDispatched),
            ("$reserved", (int)ModelCallStatus.Reserved), ("$uncertain", (int)ModelCallStatus.Uncertain));
        ModelTokensDto? reported;
        ModelTokensDto? estimated;
        long coverage;
        long calls;
        long? budgetedTokens;
        long reserved;
        long uncertain;
        long? reservedTokens;
        long unpriced;
        long pricedReservations;
        using (var reader = totals.ExecuteReader())
        {
            if (!reader.Read())
            {
                throw new SessionException(SessionErrorCode.StorageUnavailable);
            }

            reported = ReadTokens(reader, 0);
            estimated = ReadTokens(reader, TokenColumnCount);
            var countsStart = 2 * TokenColumnCount;
            coverage = reader.GetInt64(countsStart);
            calls = reader.GetInt64(countsStart + 1);
            budgetedTokens = reader.IsDBNull(countsStart + 2) ? null : reader.GetInt64(countsStart + 2);
            reserved = reader.GetInt64(countsStart + 3);
            uncertain = reader.GetInt64(countsStart + 4);
            reservedTokens = reserved == 0 ? 0 : ReadLong(reader, countsStart + 5);
            unpriced = calls - reader.GetInt64(countsStart + 6);
            pricedReservations = reader.GetInt64(countsStart + 7);
        }

        var costs = new List<SessionMoneyDto>();
        var reservedCosts = new List<SessionMoneyDto>();
        using var cost = SessionDatabase.Command(connection, transaction,
            $"""
            SELECT cost_currency, sum(cost_micros), sum(CASE WHEN c.status = $reserved THEN cost_micros END)
            {UsageFilter} AND ($request IS NULL OR c.request_id = $request) AND cost_currency IS NOT NULL
            GROUP BY cost_currency ORDER BY cost_currency;
            """, ("$session", sessionId), ("$history", historyId), ("$request", requestId), ("$skipped", (int)ModelCallStatus.NotDispatched),
            ("$reserved", (int)ModelCallStatus.Reserved));
        using var costReader = cost.ExecuteReader();
        while (costReader.Read())
        {
            var currency = costReader.GetString(0);
            costs.Add(new SessionMoneyDto(currency, costReader.GetInt64(1)));
            if (ReadLong(costReader, 2) is { } reservedAmount)
            {
                reservedCosts.Add(new SessionMoneyDto(currency, reservedAmount));
            }
        }

        return new SessionUsageDto(sessionId, historyId, reported, estimated, costs.ToArray(), coverage, calls - coverage - reserved)
        {
            BudgetedTokens = budgetedTokens,
            ReservedCallCount = reserved,
            UncertainCallCount = uncertain,
            ReservedTokens = reservedTokens,
            ReservedCosts = pricedReservations == reserved ? reservedCosts.ToArray() : null,
            UnpricedCallCount = unpriced
        };
    }

    public ChatTurnDetailDto GetTurn(Guid sessionId, Guid requestId, CancellationToken cancellationToken, bool includeUsage = false) =>
        _database.InTransaction(false, cancellationToken, (connection, transaction) =>
        {
            var turn = FindTurn(connection, transaction, sessionId, requestId) ?? throw new SessionException(SessionErrorCode.NotFound);
            if (includeUsage)
            {
                var usage = ReadUsage(connection, transaction, sessionId, historyId: null, requestId);
                return turn with { Usage = usage, ReportedInputTokens = usage.ReportedTokens?.Input, EstimatedInputTokens = usage.EstimatedTokens?.Input };
            }

            using var totals = SessionDatabase.Command(connection, transaction, """
                SELECT CASE WHEN count(*) = count(reported_input) THEN sum(reported_input) END, sum(estimated_input)
                FROM model_calls WHERE session_id = $session AND request_id = $request AND status <> $skipped;
                """, ("$session", sessionId), ("$request", requestId), ("$skipped", (int)ModelCallStatus.NotDispatched));
            using var reader = totals.ExecuteReader();
            return reader.Read() ? turn with { ReportedInputTokens = ReadLong(reader, 0), EstimatedInputTokens = ReadLong(reader, 1) } : turn;
        });

    public ClothingSearchPageDto? GetLatestClothingSearch(ChatTurnReceiptDto turn, CancellationToken cancellationToken) =>
        _database.InTransaction(false, cancellationToken, (connection, transaction) =>
        {
            using var query = SessionDatabase.Command(connection, transaction, """
                SELECT t.response_metadata
                FROM turns t JOIN history_entries e
                    ON e.session_id = t.session_id AND e.history_id = t.history_id AND e.request_id = t.request_id AND e.role = $user
                WHERE t.session_id = $session AND t.history_id = $history AND t.request_id <> $request
                    AND t.module_id = $module AND t.status = $completed
                    AND json_type(t.response_metadata, $property) = 'object'
                ORDER BY e.sequence DESC LIMIT 1;
                """, ("$session", turn.SessionId), ("$history", turn.HistoryId), ("$request", turn.RequestId),
                ("$module", turn.Route.ModuleId), ("$completed", (int)ChatTurnStatus.Completed), ("$user", (int)HistoryEntryRole.User),
                ("$property", "$." + nameof(ChatResponseDto.ClothingSearch)));
            using var reader = query.ExecuteReader();
            return reader.Read() ? JsonSerializer.Deserialize<ChatResponseDto>(reader.GetString(0))?.ClothingSearch
                ?? throw new InvalidDataException("The stored clothing search is invalid.") : null;
        });

    public ChatTurnAdmission AdmitTurn(ChatTurnStart request, DateTimeOffset startedAt, CancellationToken cancellationToken) =>
        _database.InTransaction(true, cancellationToken, (connection, transaction) =>
        {
            var parentId = request.HistoryId == Guid.Empty ? FindMainHistory(connection, transaction, request.SessionId) : request.HistoryId;
            if (FindTurn(connection, transaction, request.SessionId, request.RequestId) is { } existing)
            {
                using var original = SessionDatabase.Command(connection, transaction, """
                    SELECT e.content, t.requested_history_id, t.requested_branch_purpose, t.requested_branch_scope
                    FROM history_entries e JOIN turns t ON t.session_id = e.session_id AND t.request_id = e.request_id
                    WHERE e.session_id = $session AND e.request_id = $request AND e.role = $user;
                    """, ("$session", request.SessionId), ("$request", request.RequestId), ("$user", (int)HistoryEntryRole.User));
                using var replay = original.ExecuteReader();
                if (!replay.Read() || replay.GetString(0) != request.Prompt || ReadGuid(replay, 1) != parentId || existing.Receipt.Route != request.Route
                    || ReadInt(replay, 2) != (int?)request.Branch?.Purpose || ReadString(replay, 3) != request.Branch?.ScopeKey)
                {
                    throw new SessionException(SessionErrorCode.Conflict);
                }

                return new ChatTurnAdmission(existing, Created: false);
            }

            Session.RequireActive(RequireSession(connection, transaction, request.SessionId));
            RequireHistory(connection, transaction, request.SessionId, parentId);
            var route = request.Route;
            var branch = request.Branch;
            if (branch is null && HasDifferentRoute(connection, transaction, request.SessionId, parentId, route))
            {
                branch = new HistoryBranchDto(HistoryPurpose.Module, route.ModuleId);
            }

            var historyId = branch is null ? parentId : InsertBranch(connection, transaction, request.SessionId, parentId, branch, startedAt);
            RejectPending(connection, transaction, request.SessionId, historyId);
            using var turn = SessionDatabase.Command(connection, transaction, """
                INSERT INTO turns (session_id, request_id, history_id, status, module_id, connection_id, provider, model_id, started_at,
                    requested_history_id, requested_branch_purpose, requested_branch_scope)
                VALUES ($session, $request, $history, $status, $module, $connection, $provider, $model, $started, $parent, $purpose, $scope);
                """, ("$session", request.SessionId), ("$request", request.RequestId), ("$history", historyId),
                ("$status", (int)ChatTurnStatus.Pending), ("$module", route.ModuleId), ("$connection", route.ConnectionId),
                ("$provider", route.Provider), ("$model", route.ModelId), ("$started", startedAt.ToUnixTimeMilliseconds()),
                ("$parent", parentId), ("$purpose", (int?)request.Branch?.Purpose), ("$scope", request.Branch?.ScopeKey));
            RequireOneChange(turn);
            AddEntry(connection, transaction, request.SessionId, request.RequestId, historyId, HistoryEntryRole.User, request.Prompt, startedAt);
            TouchConversation(connection, transaction, request.SessionId, historyId, startedAt);
            return new ChatTurnAdmission(FindTurn(connection, transaction, request.SessionId, request.RequestId)
                ?? throw new SessionException(SessionErrorCode.StorageUnavailable), Created: true);
        });

    public ChatTurnDetailDto FinishTurn(ChatTurnFinish request, DateTimeOffset finishedAt, CancellationToken cancellationToken) =>
        _database.FinalizeTransaction(cancellationToken, (connection, transaction) =>
        {
            var current = FindTurn(connection, transaction, request.SessionId, request.RequestId)
                ?? throw new SessionException(SessionErrorCode.NotFound);
            if (current.Receipt.Status != ChatTurnStatus.Pending)
            {
                return RequireMatchingFinish(current, request);
            }

            var historyId = current.Receipt.HistoryId;
            var timestamp = finishedAt < current.Receipt.StartedAtUtc ? current.Receipt.StartedAtUtc : finishedAt;
            if (request.Response is { Text.Length: > 0 } response)
            {
                AddEntry(connection, transaction, request.SessionId, request.RequestId, historyId,
                    HistoryEntryRole.Assistant, response.Text, timestamp);
            }

            var metadata = request.Response is null ? null : JsonSerializer.Serialize(request.Response with { Text = string.Empty });
            using var finish = SessionDatabase.Command(connection, transaction, """
                UPDATE turns SET status = $status, finished_at = $now, response_metadata = $response
                WHERE session_id = $session AND request_id = $request;
                """, ("$status", (int)request.Status), ("$now", timestamp.ToUnixTimeMilliseconds()), ("$response", metadata),
                ("$session", request.SessionId), ("$request", request.RequestId));
            RequireOneChange(finish);
            TouchConversation(connection, transaction, request.SessionId, historyId, timestamp);
            return FindTurn(connection, transaction, request.SessionId, request.RequestId)
                ?? throw new SessionException(SessionErrorCode.StorageUnavailable);
        }, (connection, transaction) =>
        {
            var current = FindTurn(connection, transaction, request.SessionId, request.RequestId);
            return current is null or { Receipt.Status: ChatTurnStatus.Pending } ? null : RequireMatchingFinish(current, request);
        });

    public ModelCall RecordCall(ModelCall call, CancellationToken cancellationToken) =>
        _database.InTransaction(true, cancellationToken, (connection, transaction) =>
        {
            if (FindModelCall(connection, transaction, call.SessionId, call.CallId) is { } existing)
            {
                return existing == call ? existing : throw new SessionException(SessionErrorCode.Conflict);
            }

            var turn = FindTurn(connection, transaction, call.SessionId, call.RequestId)
                ?? throw new SessionException(SessionErrorCode.NotFound);
            if (turn.Receipt.Status != ChatTurnStatus.Pending)
            {
                throw new SessionException(SessionErrorCode.Conflict);
            }

            InsertCall(connection, transaction, call);
            return call;
        });

    public ReservedModelCall ReserveCall(ModelCallReservation reservation, DateTimeOffset now, CancellationToken cancellationToken) =>
        _database.InTransaction(true, cancellationToken, (connection, transaction) =>
        {
            var call = reservation.WithContext;
            var turn = RequirePendingTurn(connection, transaction, call.SessionId, call.RequestId);
            var historyId = turn.HistoryId;
            var rotate = !FitsBudget(connection, transaction, call, historyId, reservation.BranchBudget);
            if (rotate)
            {
                call = reservation.FreshBranch;
            }

            if (!FitsBudget(connection, transaction, call, null, reservation.SessionBudget))
            {
                throw new SessionException(SessionErrorCode.BudgetExceeded);
            }

            if (rotate)
            {
                if (!FitsNewCall(call, reservation.BranchBudget))
                {
                    throw new SessionException(SessionErrorCode.BudgetExceeded);
                }

                historyId = MoveUncalledTurnToBudgetBranch(connection, transaction, turn, now);
            }

            InsertCall(connection, transaction, call);
            return new ReservedModelCall(call, historyId);
        });

    public void SettleCall(ModelCall call, CancellationToken cancellationToken)
    {
        var stored = _database.FinalizeTransaction(cancellationToken, (connection, transaction) =>
        {
            if (ReadSettledCall(connection, transaction, call) is { } existing)
            {
                return existing;
            }

            var reported = call.ReportedTokens;
            using var command = SessionDatabase.Command(connection, transaction, """
                UPDATE model_calls SET status = $status, reported_input = $ri, reported_output = $ro, reported_total = $rt,
                    reported_cached = $rc, reported_reasoning = $rr, reported_cache_write = $rw, cost_currency = $currency,
                    cost_micros = $cost, duration_ms = $duration, reported_model_id = $model
                WHERE session_id = $session AND request_id = $request AND id = $id AND status = $reserved;
                """, ("$status", (int)call.Status), ("$ri", reported?.Input), ("$ro", reported?.Output), ("$rt", reported?.Total),
                ("$rc", reported?.CachedInput), ("$rr", reported?.ReasoningOutput), ("$rw", reported?.CacheWriteInput),
                ("$currency", call.EstimatedCost?.Currency), ("$cost", call.EstimatedCost?.AmountMicros),
                ("$duration", call.DurationMilliseconds), ("$model", call.ReportedModelId), ("$session", call.SessionId),
                ("$request", call.RequestId), ("$id", call.CallId), ("$reserved", (int)ModelCallStatus.Reserved));
            if (command.ExecuteNonQuery() != 1)
            {
                throw new SessionException(SessionErrorCode.Conflict);
            }

            return call;
        }, (connection, transaction) => ReadSettledCall(connection, transaction, call));
        if (stored != call)
        {
            throw new SessionException(SessionErrorCode.Conflict);
        }
    }

    public void Dispose() => _database.Dispose();

    private static ChatTurnDetailDto RequireMatchingFinish(ChatTurnDetailDto current, ChatTurnFinish request)
    {
        var sameResponse = current.Response == request.Response
            || (current.Response?.ClothingSearch is not null && request.Response?.ClothingSearch is not null
                && JsonElement.DeepEquals(JsonSerializer.SerializeToElement(current.Response), JsonSerializer.SerializeToElement(request.Response)));
        if (current.Receipt.Status == request.Status && sameResponse)
        {
            return current;
        }

        throw new SessionException(SessionErrorCode.Conflict);
    }

    private static ModelCall? ReadSettledCall(SqliteConnection connection, SqliteTransaction transaction, ModelCall call)
    {
        var existing = FindModelCall(connection, transaction, call.SessionId, call.CallId);
        if (existing is null || existing.RequestId != call.RequestId || existing.EstimatedTokens != call.EstimatedTokens
            || existing.PricingRevision != call.PricingRevision)
        {
            throw new SessionException(SessionErrorCode.Conflict);
        }

        return existing.Status == ModelCallStatus.Reserved ? null : existing;
    }

    private static ChatTurnReceiptDto RequirePendingTurn(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid requestId)
    {
        var turn = FindTurn(connection, transaction, sessionId, requestId) ?? throw new SessionException(SessionErrorCode.NotFound);
        return turn.Receipt.Status == ChatTurnStatus.Pending ? turn.Receipt : throw new SessionException(SessionErrorCode.Conflict);
    }

    private static bool FitsNewCall(ModelCall call, SessionBudgetDto? budget) =>
        (budget?.MaxTokens is not { } tokens || (call.EstimatedTokens?.Total is { } estimate && estimate <= tokens))
        && (budget?.CostLimit is not { } cost || (call.EstimatedCost is { } estimateCost
            && estimateCost.Currency == cost.Currency && estimateCost.AmountMicros <= cost.AmountMicros));

    private static bool FitsBudget(SqliteConnection connection, SqliteTransaction transaction, ModelCall call, Guid? historyId, SessionBudgetDto? budget)
    {
        if (budget is null)
        {
            return true;
        }

        if (!FitsNewCall(call, budget))
        {
            return false;
        }

        using var command = SessionDatabase.Command(connection, transaction, $"""
            SELECT count(*), count({CountedTokens}), coalesce(sum({CountedTokens}), 0),
                   count(CASE WHEN c.cost_currency = $currency THEN c.cost_micros END),
                   coalesce(sum(CASE WHEN c.cost_currency = $currency THEN c.cost_micros END), 0)
            {UsageFilter};
            """, ("$session", call.SessionId), ("$history", historyId), ("$currency", budget.CostLimit?.Currency),
            ("$skipped", (int)ModelCallStatus.NotDispatched));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new SessionException(SessionErrorCode.StorageUnavailable);
        }

        var calls = reader.GetInt64(0);
        return (budget.MaxTokens is not { } tokens || (reader.GetInt64(1) == calls && call.EstimatedTokens?.Total is { } estimate
                && estimate <= tokens - reader.GetInt64(2)))
            && (budget.CostLimit is not { } cost || (reader.GetInt64(3) == calls && call.EstimatedCost is { } estimateCost
                && estimateCost.AmountMicros <= cost.AmountMicros - reader.GetInt64(4)));
    }

    private static Guid MoveUncalledTurnToBudgetBranch(SqliteConnection connection, SqliteTransaction transaction, ChatTurnReceiptDto turn,
        DateTimeOffset now)
    {
        using var priorCall = SessionDatabase.Command(connection, transaction,
            "SELECT 1 FROM model_calls WHERE session_id = $session AND request_id = $request LIMIT 1;",
            ("$session", turn.SessionId), ("$request", turn.RequestId));
        if (priorCall.ExecuteScalar() is not null)
        {
            throw new SessionException(SessionErrorCode.BudgetExceeded);
        }

        var historyId = InsertBranch(connection, transaction, turn.SessionId, turn.HistoryId, new HistoryBranchDto(HistoryPurpose.BudgetSegment), now);
        using var moveTurn = SessionDatabase.Command(connection, transaction,
            "UPDATE turns SET history_id = $target WHERE session_id = $session AND request_id = $request;",
            ("$target", historyId), ("$session", turn.SessionId), ("$request", turn.RequestId));
        RequireOneChange(moveTurn);
        using var moveEntry = SessionDatabase.Command(connection, transaction, """
            UPDATE history_entries SET history_id = $target, sequence = 1
            WHERE session_id = $session AND request_id = $request AND role = $user;
            """, ("$target", historyId), ("$session", turn.SessionId), ("$request", turn.RequestId), ("$user", (int)HistoryEntryRole.User));
        RequireOneChange(moveEntry);
        TouchConversation(connection, transaction, turn.SessionId, historyId, now);
        return historyId;
    }

    private static ModelCall? FindModelCall(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid callId)
    {
        using var read = SessionDatabase.Command(connection, transaction, """
            SELECT request_id, status, reported_input, reported_output, reported_total, reported_cached, reported_reasoning, reported_cache_write,
                   estimated_input, estimated_output, estimated_total, estimated_cached, estimated_reasoning, estimated_cache_write,
                   cost_currency, cost_micros, pricing_revision, duration_ms, reported_model_id
            FROM model_calls WHERE session_id = $session AND id = $id;
            """, ("$session", sessionId), ("$id", callId));
        using var reader = read.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var costStart = 2 + 2 * TokenColumnCount;
        var currency = ReadString(reader, costStart);
        return new ModelCall(callId, sessionId, reader.GetGuid(0), (ModelCallStatus)reader.GetInt32(1),
            ReadTokens(reader, 2), ReadTokens(reader, 2 + TokenColumnCount),
            currency is null ? null : new SessionMoneyDto(currency, reader.GetInt64(costStart + 1)), ReadString(reader, costStart + 2),
            ReadLong(reader, costStart + 3), ReadString(reader, costStart + 4));
    }

    private static void InsertCall(SqliteConnection connection, SqliteTransaction transaction, ModelCall call)
    {
        var reported = call.ReportedTokens;
        var estimated = call.EstimatedTokens;
        using var insert = SessionDatabase.Command(connection, transaction, """
            INSERT INTO model_calls (session_id, id, request_id, status,
                reported_input, reported_output, reported_total, reported_cached, reported_reasoning, reported_cache_write,
                estimated_input, estimated_output, estimated_total, estimated_cached, estimated_reasoning, estimated_cache_write,
                cost_currency, cost_micros, pricing_revision, duration_ms, reported_model_id)
            VALUES ($session, $id, $request, $status, $ri, $ro, $rt, $rc, $rr, $rw, $ei, $eo, $et, $ec, $er, $ew,
                $currency, $cost, $price, $duration, $model);
            """, ("$session", call.SessionId), ("$id", call.CallId), ("$request", call.RequestId), ("$status", (int)call.Status),
            ("$ri", reported?.Input), ("$ro", reported?.Output), ("$rt", reported?.Total), ("$rc", reported?.CachedInput),
            ("$rr", reported?.ReasoningOutput), ("$rw", reported?.CacheWriteInput), ("$ei", estimated?.Input), ("$eo", estimated?.Output),
            ("$et", estimated?.Total), ("$ec", estimated?.CachedInput), ("$er", estimated?.ReasoningOutput), ("$ew", estimated?.CacheWriteInput),
            ("$currency", call.EstimatedCost?.Currency), ("$cost", call.EstimatedCost?.AmountMicros), ("$price", call.PricingRevision),
            ("$duration", call.DurationMilliseconds), ("$model", call.ReportedModelId));
        RequireOneChange(insert);
    }

    private static HistoryPageDto ReadEntries(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid historyId,
        long? before, int limit, ModelRouteDto? route)
    {
        using var command = SessionDatabase.Command(connection, transaction, """
            SELECT e.id, e.request_id, e.sequence, e.role, e.content, e.created_at
            FROM history_entries e JOIN turns t ON t.session_id = e.session_id AND t.request_id = e.request_id
            WHERE e.session_id = $session AND e.history_id = $history AND ($before IS NULL OR e.sequence < $before)
                AND ($module IS NULL OR (t.status = $completed AND t.module_id = $module AND t.connection_id = $connection
                    AND t.provider = $provider AND t.model_id = $model))
            ORDER BY e.sequence DESC LIMIT $limit;
            """, ("$session", sessionId), ("$history", historyId), ("$before", before), ("$limit", limit + 1),
            ("$completed", (int)ChatTurnStatus.Completed), ("$module", route?.ModuleId), ("$connection", route?.ConnectionId),
            ("$provider", route?.Provider), ("$model", route?.ModelId));
        using var reader = command.ExecuteReader();
        var entries = new List<HistoryEntryDto>(limit + 1);
        while (reader.Read())
        {
            entries.Add(new HistoryEntryDto(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2),
                (HistoryEntryRole)reader.GetInt32(3), reader.GetString(4), ReadTime(reader, 5)));
        }

        long? next = null;
        if (entries.Count > limit)
        {
            entries.RemoveAt(limit);
            next = entries[^1].Sequence;
        }

        entries.Reverse();
        return new HistoryPageDto(entries.ToArray(), next);
    }

    private static Guid FindMainHistory(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId)
    {
        using var command = SessionDatabase.Command(connection, transaction, """
            SELECT id FROM histories WHERE session_id = $session AND parent_id IS NULL;
            """, ("$session", sessionId));
        using var reader = command.ExecuteReader();
        return reader.Read() ? reader.GetGuid(0) : throw new SessionException(SessionErrorCode.NotFound);
    }

    private static bool HasDifferentRoute(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid historyId,
        ModelRouteDto route)
    {
        using var command = SessionDatabase.Command(connection, transaction, """
            SELECT 1 FROM turns WHERE session_id = $session AND history_id = $history
                AND (module_id <> $module OR connection_id <> $connection OR provider <> $provider OR model_id <> $model) LIMIT 1;
            """, ("$session", sessionId), ("$history", historyId), ("$module", route.ModuleId), ("$connection", route.ConnectionId),
            ("$provider", route.Provider), ("$model", route.ModelId));
        return command.ExecuteScalar() is not null;
    }

    private static Guid InsertBranch(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid parentId,
        HistoryBranchDto branch, DateTimeOffset time)
    {
        var id = Guid.NewGuid();
        InsertHistory(connection, transaction, new History(sessionId, new HistorySummaryDto(id, parentId, null, branch.Purpose, branch.ScopeKey, time)));
        return id;
    }

    private static SessionDetailDto ReadDetail(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId)
    {
        var session = RequireSession(connection, transaction, sessionId);
        var histories = new List<HistorySummaryDto>();
        using (var command = SessionDatabase.Command(connection, transaction, """
            SELECT h.id, h.parent_id, h.parent_anchor_entry_id, h.purpose, h.scope_key, h.updated_at,
                   t.module_id, t.connection_id, t.provider, t.model_id
            FROM histories h LEFT JOIN turns t ON t.session_id = h.session_id AND t.request_id = (
                SELECT latest.request_id FROM turns latest WHERE latest.session_id = h.session_id AND latest.history_id = h.id
                ORDER BY latest.started_at DESC, latest.request_id DESC LIMIT 1
            )
            WHERE h.session_id = $id ORDER BY h.purpose, h.id;
            """, ("$id", sessionId)))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                histories.Add(new HistorySummaryDto(reader.GetGuid(0), ReadGuid(reader, 1), ReadGuid(reader, 2),
                    (HistoryPurpose)reader.GetInt32(3), ReadString(reader, 4), ReadTime(reader, 5))
                {
                    LastRoute = reader.IsDBNull(6) ? null : new ModelRouteDto(reader.GetString(6), reader.GetString(7),
                        reader.GetString(8), reader.GetString(9))
                });
            }
        }

        var main = histories.Find(history => history.Purpose == HistoryPurpose.Main && history.ParentHistoryId is null)
            ?? throw new InvalidDataException("The session has no main history.");
        var routes = new List<ModelRouteDto>();
        using var routeQuery = SessionDatabase.Command(connection, transaction, """
            SELECT DISTINCT module_id, connection_id, provider, model_id FROM turns WHERE session_id = $id ORDER BY 1, 2, 3, 4;
            """, ("$id", sessionId));
        using var routeReader = routeQuery.ExecuteReader();
        while (routeReader.Read())
        {
            routes.Add(new ModelRouteDto(routeReader.GetString(0), routeReader.GetString(1), routeReader.GetString(2), routeReader.GetString(3)));
        }

        return new SessionDetailDto(session, main.HistoryId, histories.ToArray(), routes.ToArray());
    }

    private static SessionSummaryDto RequireSession(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId)
    {
        using var command = SessionDatabase.Command(connection, transaction, """
            SELECT id, title, status, created_at, updated_at, version FROM sessions WHERE id = $id;
            """, ("$id", sessionId));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSummary(reader) : throw new SessionException(SessionErrorCode.NotFound);
    }

    private static void RequireSessionExists(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId)
    {
        using var command = SessionDatabase.Command(connection, transaction, "SELECT 1 FROM sessions WHERE id = $id;", ("$id", sessionId));
        if (command.ExecuteScalar() is null)
        {
            throw new SessionException(SessionErrorCode.NotFound);
        }
    }

    private static void RequireHistory(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid historyId)
    {
        using var command = SessionDatabase.Command(connection, transaction,
            "SELECT 1 FROM histories WHERE session_id = $session AND id = $id;", ("$session", sessionId), ("$id", historyId));
        if (command.ExecuteScalar() is null)
        {
            throw new SessionException(SessionErrorCode.NotFound);
        }
    }

    private static void RejectPending(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid? historyId)
    {
        using var pending = SessionDatabase.Command(connection, transaction, """
            SELECT 1 FROM turns WHERE session_id = $session AND ($history IS NULL OR history_id = $history) AND status = $pending LIMIT 1;
            """, ("$session", sessionId), ("$history", historyId), ("$pending", (int)ChatTurnStatus.Pending));
        if (pending.ExecuteScalar() is not null)
        {
            throw new SessionException(SessionErrorCode.Conflict);
        }
    }

    private static void InsertHistory(SqliteConnection connection, SqliteTransaction transaction, History history)
    {
        var summary = history.Summary;
        using var insert = SessionDatabase.Command(connection, transaction, """
            INSERT INTO histories (session_id, id, parent_id, parent_anchor_entry_id, purpose, scope_key, updated_at)
            VALUES ($session, $id, $parent, $anchor, $purpose, $scope, $updated);
            """, ("$session", history.SessionId), ("$id", summary.HistoryId), ("$parent", summary.ParentHistoryId),
            ("$anchor", summary.ParentAnchorEntryId), ("$purpose", (int)summary.Purpose), ("$scope", summary.ScopeKey),
            ("$updated", summary.UpdatedAtUtc.ToUnixTimeMilliseconds()));
        RequireOneChange(insert);
    }

    private static void TouchConversation(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId,
        Guid historyId, DateTimeOffset time)
    {
        var now = time.ToUnixTimeMilliseconds();
        using var session = SessionDatabase.Command(connection, transaction,
            "UPDATE sessions SET updated_at = max(updated_at, $now), version = version + 1 WHERE id = $id;", ("$now", now), ("$id", sessionId));
        RequireOneChange(session);
        using var history = SessionDatabase.Command(connection, transaction,
            "UPDATE histories SET updated_at = max(updated_at, $now) WHERE session_id = $session AND id = $id;",
            ("$now", now), ("$session", sessionId), ("$id", historyId));
        RequireOneChange(history);
    }

    private static void AddEntry(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid requestId,
        Guid historyId, HistoryEntryRole role, string content, DateTimeOffset time)
    {
        using var command = SessionDatabase.Command(connection, transaction, """
            INSERT INTO history_entries (session_id, id, request_id, history_id, sequence, role, content, created_at)
            SELECT $session, $id, $request, $history, coalesce(max(sequence), 0) + 1, $role, $content, $now
                FROM history_entries WHERE session_id = $session AND history_id = $history;
            """, ("$session", sessionId), ("$id", Guid.NewGuid()), ("$request", requestId), ("$history", historyId),
            ("$role", (int)role), ("$content", content), ("$now", time.ToUnixTimeMilliseconds()));
        RequireOneChange(command);
    }

    private static ChatTurnDetailDto? FindTurn(SqliteConnection connection, SqliteTransaction transaction, Guid sessionId, Guid requestId)
    {
        using var query = SessionDatabase.Command(connection, transaction, """
            SELECT t.history_id, t.status, t.module_id, t.connection_id, t.provider, t.model_id, t.started_at, t.finished_at,
                   t.response_metadata, e.content
            FROM turns t LEFT JOIN history_entries e
                ON e.session_id = t.session_id AND e.request_id = t.request_id AND e.role = $assistant
            WHERE t.session_id = $session AND t.request_id = $request;
            """, ("$session", sessionId), ("$request", requestId), ("$assistant", (int)HistoryEntryRole.Assistant));
        using var reader = query.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var route = new ModelRouteDto(reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5));
        var receipt = new ChatTurnReceiptDto(sessionId, reader.GetGuid(0), requestId, (ChatTurnStatus)reader.GetInt32(1), route,
            ReadTime(reader, 6), reader.IsDBNull(7) ? null : ReadTime(reader, 7));
        var response = reader.IsDBNull(8) ? null : JsonSerializer.Deserialize<ChatResponseDto>(reader.GetString(8))
            ?? throw new InvalidDataException("The stored chat response is invalid.");
        return new ChatTurnDetailDto(receipt, response is null ? null : response with { Text = ReadString(reader, 9) ?? string.Empty });
    }

    private static SessionSummaryDto ReadSummary(SqliteDataReader reader) => new(reader.GetGuid(0), reader.GetString(1),
        (SessionStatus)reader.GetInt32(2), ReadTime(reader, 3), ReadTime(reader, 4), reader.GetInt64(5));

    private static ModelTokensDto? ReadTokens(SqliteDataReader reader, int index)
    {
        long? ReadCount(int column) => reader.IsDBNull(column) ? null : reader.GetInt64(column);

        var tokens = new ModelTokensDto(ReadCount(index), ReadCount(index + 1), ReadCount(index + 2), ReadCount(index + 3), ReadCount(index + 4),
            ReadCount(index + 5));
        return tokens == new ModelTokensDto() ? null : tokens;
    }

    private static string? ReadString(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);

    private static long? ReadLong(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetInt64(index);

    private static int? ReadInt(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetInt32(index);

    private static Guid? ReadGuid(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetGuid(index);

    private static DateTimeOffset ReadTime(SqliteDataReader reader, int index) => DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(index));

    private static void RequireOneChange(SqliteCommand command)
    {
        if (command.ExecuteNonQuery() != 1)
        {
            throw new SessionException(SessionErrorCode.StorageUnavailable);
        }
    }
}
