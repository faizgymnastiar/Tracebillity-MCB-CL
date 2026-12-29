using System.Data.Common;
using System.Globalization;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

/// <summary>Hasil alokasi batch; Reused = kunci idempotensi sudah pernah dipakai.</summary>
public sealed class LabelAllocationResult
{
    public LabelBatchRecord Batch { get; set; } = new();
    public bool Reused { get; set; }
}

/// <summary>Digit sequence ternyata sudah tercatat sebagai label — penerbitan dihentikan.</summary>
internal sealed class SequenceReuseDetectedException : Exception
{
    public SequenceReuseDetectedException(long firstSeq, long lastSeq)
        : base($"Sequence {firstSeq}..{lastSeq} sebagian sudah tercatat sebagai label.")
    {
        FirstSeq = firstSeq;
        LastSeq = lastSeq;
    }

    public long FirstSeq { get; }
    public long LastSeq { get; }
}

/// <summary>
/// Akses data stok label QR internal terpisah per namespace (NG, INNER, OUTER).
/// Alokasi ID memakai sequence DB per namespace di dalam satu transaksi atomik.
/// </summary>
public sealed class LabelStore
{
    private const string BatchSelect =
        "SELECT b.id, b.namespace, b.quantity, b.first_seq, b.last_seq, b.note, " +
        "b.created_by_account_id, b.created_by_name, b.created_at_utc, b.idempotency_key, b.request_hash, b.pole_code, " +
        "b.production_date, b.batch_code, b.work_order_id, b.work_order_number, " +
        "(SELECT COUNT(1) FROM ng_labels l WHERE l.batch_id = b.id AND l.status = 'AVAILABLE') AS available_count, " +
        "(SELECT COUNT(1) FROM ng_labels l WHERE l.batch_id = b.id AND l.status = 'BOUND') AS bound_count, " +
        "(SELECT COUNT(1) FROM print_jobs j WHERE j.batch_id = b.id) AS print_job_count, " +
        "(SELECT COUNT(1) FROM print_jobs j WHERE j.batch_id = b.id AND j.status = 'CONFIRMED') AS confirmed_print_count, " +
        "(SELECT MAX(j.requested_at_utc) FROM print_jobs j WHERE j.batch_id = b.id) AS last_printed_at_utc " +
        "FROM label_batches b";

    private const string LabelSelect =
        "SELECT id, seq, namespace, payload, batch_id, status, bound_serial, bound_at_utc, " +
        "printed_count, last_printed_at_utc, created_at_utc FROM ng_labels";

    private const string JobSelect =
        "SELECT id, batch_id, kind, channel, status, quantity, requested_by_account_id, requested_by_name, " +
        "requested_at_utc, confirmed_at_utc, confirmed_count, export_filename, note, idempotency_key " +
        "FROM print_jobs";

    private readonly TraceDb _db;
    private readonly LabelIssuanceLedger _ledger;

    public LabelStore(TraceDb db, LabelIssuanceLedger ledger)
    {
        _db = db;
        _ledger = ledger;
    }

    public LabelIssuanceLedger Ledger => _ledger;

    /// <summary>True bila kode pole terdaftar aktif di Master Produksi (Series / Pole).</summary>
    public bool IsActivePole(string code)
    {
        using var connection = _db.OpenConnection();
        return Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM product_poles WHERE UPPER(code) = @code AND status = 'ACTIVE';",
            ("@code", code)) > 0;
    }

    // -----------------------------------------------------------------------
    // Sequence penerbitan (terpisah per namespace: NG, INNER, OUTER)
    // -----------------------------------------------------------------------

    public (long NextValue, long MaxLabelSeq) ReadSequence(string ns)
    {
        var canonical = CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        var next = Sql.ScalarLong(connection,
            "SELECT COALESCE((SELECT next_value FROM label_sequences WHERE name = @name), 1);",
            ("@name", canonical));
        var max = Sql.ScalarLong(connection,
            "SELECT COALESCE(MAX(seq), 0) FROM ng_labels WHERE namespace = @name;",
            ("@name", canonical));
        return (Math.Max(1, next), max);
    }

    /// <summary>
    /// Naikkan next_value sampai di atas batas tertinggi yang pernah diterbitkan untuk namespace tersebut.
    /// </summary>
    public long RaiseNextValue(string ns, long requiredHighWaterSeq, string nowUtc)
    {
        var canonical = CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        EnsureSequenceRowInTx(connection, canonical, nowUtc);
        var current = Sql.ScalarLong(connection,
            "SELECT next_value FROM label_sequences WHERE name = @name;", ("@name", canonical));
        var target = Math.Max(current, requiredHighWaterSeq + 1);
        if (target != current)
        {
            Sql.Execute(connection,
                "UPDATE label_sequences SET next_value = @target, updated_at_utc = @now WHERE name = @name;",
                ("@target", target), ("@now", nowUtc), ("@name", canonical));
        }

        transaction.Commit();
        return target;
    }

    /// <summary>Pastikan baris sequence tersedia untuk namespace yang diminta.</summary>
    public void EnsureSequenceRow(string ns, string nowUtc)
    {
        var canonical = CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        EnsureSequenceRowInTx(connection, canonical, nowUtc);
        transaction.Commit();
    }

    private static void EnsureSequenceRowInTx(DbConnection connection, string canonical, string nowUtc)
    {
        Sql.Execute(connection,
            "INSERT INTO label_sequences (name, next_value, updated_at_utc) VALUES (@name, 1, @now) " +
            "ON CONFLICT (name) DO NOTHING;",
            ("@name", canonical), ("@now", nowUtc));
    }

    // -----------------------------------------------------------------------
    // Batch & label
    // -----------------------------------------------------------------------

    public bool BatchExistsForDate(string ns, string productionDate, string batchCode)
    {
        var canonical = CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        return Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM label_batches WHERE namespace = @ns AND production_date = @date AND batch_code = @batch;",
            ("@ns", canonical), ("@date", productionDate), ("@batch", batchCode)) > 0;
    }

    public string NextSuggestedBatchCode(string productionDate)
    {
        using var connection = _db.OpenConnection();
        var used = Sql.ReadList(connection,
            "SELECT DISTINCT batch_code FROM (" +
            "  SELECT w.batch_code FROM work_orders w WHERE w.production_date = @date AND w.batch_code <> '' " +
            "  AND (w.inner_batch_id IS NOT NULL OR EXISTS (SELECT 1 FROM unit_ok_scans o WHERE o.wo_target_id = w.id)) " +
            "  UNION ALL " +
            "  SELECT batch_code FROM label_batches WHERE production_date = @date AND batch_code <> ''" +
            ") t;",
            reader => Sql.Text(reader, "batch_code"),
            ("@date", productionDate))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = PlnSerialRules.MinBatchNumber; i <= 999; i++)
        {
            var candidate = i >= 100 ? $"B{i:D3}" : $"B{i:D2}";
            if (!used.Contains(candidate)) return candidate;
        }

        return "B999";
    }

    public LabelAllocationResult Allocate(
        string ns,
        int quantity,
        string note,
        string idempotencyKey,
        string requestHash,
        string accountId,
        string actorName,
        string pole = "",
        string productionDate = "",
        string batchCode = "",
        string? workOrderId = null,
        string workOrderNumber = "")
    {
        var canonical = CanonicalNamespace(ns);
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);

        try
        {
            EnsureSequenceRowInTx(connection, canonical, now);
            var firstSeq = AllocateBlock(connection, canonical, quantity, now);
            var lastSeq = firstSeq + quantity - 1;

            var alreadyTaken = Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels WHERE namespace = @namespace AND seq BETWEEN @first AND @last;",
                ("@namespace", canonical), ("@first", firstSeq), ("@last", lastSeq));
            if (alreadyTaken > 0)
            {
                throw new SequenceReuseDetectedException(firstSeq, lastSeq);
            }

            var hasDatedBatch = DateOnly.TryParseExact(productionDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsedDate) && !string.IsNullOrWhiteSpace(batchCode);
            var stamp6 = hasDatedBatch ? PlnSerialRules.BuildDateStamp6(parsedDate) : string.Empty;
            var batchId = hasDatedBatch
                ? StockLabelRules.BuildDatedBatchId(canonical, stamp6, batchCode)
                : StockLabelRules.BuildBatchId(canonical, firstSeq);

            Sql.Execute(connection,
                "INSERT INTO label_batches (id, namespace, quantity, first_seq, last_seq, note, " +
                "created_by_account_id, created_by_name, created_at_utc, idempotency_key, request_hash, pole_code, " +
                "production_date, batch_code, work_order_id, work_order_number) " +
                "VALUES (@id, @namespace, @quantity, @first, @last, @note, @accountId, @actor, @created, @key, @hash, @pole, " +
                "@prodDate, @batchCode, @woId, @woNumber);",
                ("@id", batchId), ("@namespace", canonical), ("@quantity", quantity),
                ("@first", firstSeq), ("@last", lastSeq), ("@note", note),
                ("@accountId", accountId), ("@actor", actorName), ("@created", now),
                ("@key", idempotencyKey), ("@hash", requestHash), ("@pole", pole),
                ("@prodDate", productionDate), ("@batchCode", batchCode),
                ("@woId", workOrderId), ("@woNumber", workOrderNumber));

            const int chunkSize = 250;
            for (var offset = 0; offset < quantity; offset += chunkSize)
            {
                var count = Math.Min(chunkSize, quantity - offset);
                using var batchCmd = connection.CreateCommand();
                batchCmd.Transaction = transaction;
                var values = new List<string>(count);
                for (var i = 0; i < count; i++)
                {
                    var idx = offset + i;
                    var seq = firstSeq + idx;
                    var batchSeq = idx + 1L;
                    var labelId = hasDatedBatch
                        ? StockLabelRules.BuildDatedLabelId(canonical, stamp6, batchCode, batchSeq, pole)
                        : StockLabelRules.BuildLabelId(canonical, seq);
                    var payload = hasDatedBatch
                        ? StockLabelRules.BuildDatedPayload(canonical, stamp6, batchCode, batchSeq, pole)
                        : StockLabelRules.BuildPayload(canonical, seq, pole);

                    values.Add($"(@id{i}, @seq{i}, @ns, @pay{i}, @bid, 'AVAILABLE', @now)");
                    Sql.Bind(batchCmd,
                        ($"@id{i}", labelId),
                        ($"@seq{i}", seq),
                        ($"@pay{i}", payload));
                }
                Sql.Bind(batchCmd, ("@ns", canonical), ("@bid", batchId), ("@now", now));
                batchCmd.CommandText =
                    "INSERT INTO ng_labels (id, seq, namespace, payload, batch_id, status, created_at_utc) VALUES " +
                    string.Join(", ", values) + ";";
                batchCmd.ExecuteNonQuery();
            }

            _ledger.Append(batchId, firstSeq, lastSeq, actorName);

            transaction.Commit();
            var batch = ReadBatch(connection, batchId, null) ?? throw new InvalidOperationException(
                $"Batch {batchId} hilang setelah commit.");
            return new LabelAllocationResult { Batch = batch, Reused = false };
        }
        catch (DbException exception) when (IsIdempotencyCollision(exception))
        {
            SafeRollback(transaction);
            var existing = FindBatchByKey(idempotencyKey);
            if (existing is null) throw;
            return new LabelAllocationResult { Batch = existing, Reused = true };
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    public LabelBatchRecord? FindBatchByKey(string idempotencyKey)
    {
        using var connection = _db.OpenConnection();
        return ReadBatch(connection, null, idempotencyKey);
    }

    public LabelBatchRecord? FindBatch(string batchId)
    {
        using var connection = _db.OpenConnection();
        return ReadBatch(connection, batchId, null);
    }

    public NgLabelRecord? FindLabel(string labelId)
    {
        using var connection = _db.OpenConnection();
        return Sql.ReadOne(connection, $"{LabelSelect} WHERE id = @id;", MapLabel, ("@id", labelId));
    }

    public List<NgLabelRecord> LabelsOfBatch(string batchId, int limit)
    {
        using var connection = _db.OpenConnection();
        var sql = $"{LabelSelect} WHERE batch_id = @batchId ORDER BY seq";
        if (limit > 0) sql += $" LIMIT {limit}";
        return Sql.ReadList(connection, sql + ";", MapLabel, ("@batchId", batchId));
    }

    public List<NgLabelRecord> LabelsByIds(IReadOnlyList<string> labelIds)
    {
        if (labelIds.Count == 0) return new List<NgLabelRecord>();
        using var connection = _db.OpenConnection();
        var placeholders = new List<string>();
        for (var index = 0; index < labelIds.Count; index++)
        {
            placeholders.Add($"@id{index}");
        }

        var parameters = labelIds
            .Select((id, index) => (Name: $"@id{index}", Value: (object?)id))
            .ToArray();
        return Sql.ReadList(connection,
            $"{LabelSelect} WHERE id IN ({string.Join(", ", placeholders)}) ORDER BY seq;",
            MapLabel, parameters);
    }

    public (List<LabelBatchRecord> Items, int Total) QueryBatches(
        string? ns, string? search, string? fromUtc, string? toUtc, int page, int pageSize)
    {
        var canonicalNs = string.IsNullOrWhiteSpace(ns) ? null : CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        var where = BuildBatchWhere(search);
        var total = Sql.ScalarLong(connection,
            $"SELECT COUNT(1) FROM label_batches b {where}",
            ("@namespace", canonicalNs), ("@like", LikeTerm(search)), ("@from", fromUtc), ("@to", toUtc));

        var rows = Sql.ReadList(connection,
            $"{BatchSelect} {where} ORDER BY b.created_at_utc DESC, b.id DESC LIMIT @limit OFFSET @offset;",
            MapBatch,
            ("@namespace", canonicalNs), ("@like", LikeTerm(search)), ("@from", fromUtc), ("@to", toUtc),
            ("@limit", pageSize), ("@offset", (page - 1) * pageSize));

        return (rows, (int)total);
    }

    public (List<NgLabelRecord> Items, int Total) QueryLabels(
        string? ns, string? batchId, string? status, int page, int pageSize)
    {
        var canonicalNs = string.IsNullOrWhiteSpace(ns) ? null : CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        var where = "WHERE (@namespace IS NULL OR namespace = @namespace) " +
                    "AND (@batchId IS NULL OR batch_id = @batchId) " +
                    "AND (@status IS NULL OR status = @status)";
        var total = Sql.ScalarLong(connection,
            $"SELECT COUNT(1) FROM ng_labels {where}",
            ("@namespace", canonicalNs), ("@batchId", batchId), ("@status", status));
        var rows = Sql.ReadList(connection,
            $"{LabelSelect} {where} ORDER BY seq DESC LIMIT @limit OFFSET @offset;",
            MapLabel,
            ("@namespace", canonicalNs), ("@batchId", batchId), ("@status", status),
            ("@limit", pageSize), ("@offset", (page - 1) * pageSize));
        return (rows, (int)total);
    }

    public (int Total, int Available, int Bound) StockTotals(string ns)
    {
        var canonical = CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        var total = Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM ng_labels WHERE namespace = @namespace;", ("@namespace", canonical));
        var available = Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM ng_labels WHERE namespace = @namespace AND status = 'AVAILABLE';",
            ("@namespace", canonical));
        var bound = Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM ng_labels WHERE namespace = @namespace AND status = 'BOUND';",
            ("@namespace", canonical));
        return ((int)total, (int)available, (int)bound);
    }

    public int CountBatchLabels(string batchId)
    {
        using var connection = _db.OpenConnection();
        return (int)Sql.ScalarLong(connection, "SELECT COUNT(1) FROM ng_labels WHERE batch_id = @batchId;",
            ("@batchId", batchId));
    }

    // -----------------------------------------------------------------------
    // Job cetak
    // -----------------------------------------------------------------------

    public bool HasPrintedBefore(string batchId, IReadOnlyList<string> labelIds)
    {
        if (labelIds.Count == 0) return false;
        using var connection = _db.OpenConnection();
        var placeholders = string.Join(", ", labelIds.Select((_, index) => $"@id{index}"));
        var parameters = labelIds
            .Select((id, index) => (Name: $"@id{index}", Value: (object?)id))
            .ToArray();
        var found = Sql.ScalarLong(connection,
            $"SELECT COUNT(1) FROM print_job_labels jl JOIN print_jobs j ON j.id = jl.job_id " +
            $"WHERE j.batch_id = @batchId AND jl.label_id IN ({placeholders});",
            parameters.Append(("@batchId", batchId)).ToArray());
        return found > 0;
    }

    public (PrintJobRecord Job, bool Reused) InsertJob(PrintJobRecord job)
    {
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        try
        {
            Sql.Execute(connection,
                "INSERT INTO print_jobs (id, batch_id, kind, channel, status, quantity, " +
                "requested_by_account_id, requested_by_name, requested_at_utc, export_filename, note, idempotency_key) " +
                "VALUES (@id, @batchId, @kind, @channel, @status, @quantity, @accountId, @actor, @requested, " +
                "@filename, @note, @key);",
                ("@id", job.Id), ("@batchId", job.BatchId), ("@kind", job.Kind),
                ("@channel", job.Channel), ("@status", job.Status), ("@quantity", job.Quantity),
                ("@accountId", job.RequestedByAccountId), ("@actor", job.RequestedByName),
                ("@requested", job.RequestedAtUtc), ("@filename", job.ExportFilename),
                ("@note", job.Note), ("@key", job.IdempotencyKey));

            const int chunkSize = 250;
            for (var i = 0; i < job.LabelIds.Count; i += chunkSize)
            {
                var count = Math.Min(chunkSize, job.LabelIds.Count - i);
                var values = new List<string>(count);
                var args = new List<(string, object?)>(count + 1) { ("@jobId", job.Id) };
                for (var j = 0; j < count; j++)
                {
                    var paramName = $"@l{j}";
                    values.Add($"(@jobId, {paramName}, 'PENDING')");
                    args.Add((paramName, job.LabelIds[i + j]));
                }

                Sql.Execute(connection,
                    $"INSERT INTO print_job_labels (job_id, label_id, result) VALUES {string.Join(", ", values)};",
                    args.ToArray());
            }

            transaction.Commit();
            return (ReadJob(connection, job.Id) ?? job, false);
        }
        catch (DbException exception) when (Sql.UniqueViolation(exception, "print_jobs_idempotency_key_key"))
        {
            SafeRollback(transaction);
            if (job.IdempotencyKey is null) throw;
            var existing = FindJobByKey(job.IdempotencyKey);
            if (existing is null) throw;
            return (existing, true);
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    public PrintJobRecord? FindJob(string jobId)
    {
        using var connection = _db.OpenConnection();
        return ReadJob(connection, jobId);
    }

    public PrintJobRecord? FindJobByKey(string idempotencyKey)
    {
        using var connection = _db.OpenConnection();
        return Sql.ReadOne(connection,
            $"{JobSelect} WHERE idempotency_key = @key;", MapJob, ("@key", idempotencyKey));
    }

    public PrintJobRecord? FindPendingDirectJobForBatch(string batchId)
    {
        using var connection = _db.OpenConnection();
        return Sql.ReadOne(connection,
            $"{JobSelect} WHERE batch_id = @batchId AND channel = 'DIRECT_PRINTER' AND status = 'EXPORTED' " +
            "AND NOT EXISTS (SELECT 1 FROM usb_print_dispatch d WHERE d.job_id = print_jobs.id) " +
            "AND quantity = (SELECT quantity FROM label_batches WHERE id = @batchId) " +
            "ORDER BY requested_at_utc DESC LIMIT 1;",
            MapJob, ("@batchId", batchId));
    }

    public (List<PrintJobRecord> Items, int Total) QueryJobs(
        string? ns, string? batchId, string? status, string? fromUtc, string? toUtc, int page, int pageSize)
    {
        var canonicalNs = string.IsNullOrWhiteSpace(ns) ? null : CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        var where = "WHERE (@namespace IS NULL OR EXISTS (" +
                    "SELECT 1 FROM label_batches b WHERE b.id = print_jobs.batch_id AND b.namespace = @namespace)) " +
                    "AND (@batchId IS NULL OR batch_id = @batchId) " +
                    "AND (@status IS NULL OR status = @status) " +
                    "AND (@from IS NULL OR requested_at_utc >= @from) " +
                    "AND (@to IS NULL OR requested_at_utc < @to)";
        var parameters = new (string, object?)[]
        {
            ("@namespace", canonicalNs),
            ("@batchId", batchId),
            ("@status", status),
            ("@from", fromUtc),
            ("@to", toUtc),
        };
        var total = Sql.ScalarLong(connection, $"SELECT COUNT(1) FROM print_jobs {where};", parameters);
        var rows = Sql.ReadList(connection,
            $"{JobSelect} {where} ORDER BY requested_at_utc DESC, id DESC LIMIT @limit OFFSET @offset;",
            MapJob,
            parameters.Append(("@limit", pageSize)).Append(("@offset", (page - 1) * pageSize)).ToArray());

        foreach (var row in rows) row.LabelIds = JobLabelIds(connection, row.Id);
        return (rows, (int)total);
    }

    public List<string> JobLabelIds(string jobId)
    {
        using var connection = _db.OpenConnection();
        return JobLabelIds(connection, jobId);
    }

    private static List<string> JobLabelIds(DbConnection connection, string jobId) =>
        Sql.ReadList(connection,
            "SELECT label_id FROM print_job_labels WHERE job_id = @jobId ORDER BY label_id;",
            (reader) => Sql.Text(reader, "label_id"), ("@jobId", jobId));

    public List<NgLabelRecord> JobLabels(string jobId)
    {
        using var connection = _db.OpenConnection();
        return Sql.ReadList(connection,
            $"{LabelSelect} WHERE id IN (SELECT label_id FROM print_job_labels WHERE job_id = @jobId) ORDER BY seq;",
            MapLabel, ("@jobId", jobId));
    }

    public PrintJobRecord ConfirmJob(
        string jobId,
        string status,
        int? confirmedCount,
        string note,
        string nowUtc,
        IReadOnlyDictionary<string, string> results)
    {
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        try
        {
            Sql.Execute(connection,
                "UPDATE print_jobs SET status = @status, confirmed_at_utc = @now, confirmed_count = @count, " +
                "note = CASE WHEN @note = '' THEN note ELSE @note END WHERE id = @jobId;",
                ("@status", status), ("@now", nowUtc), ("@count", confirmedCount),
                ("@note", note), ("@jobId", jobId));

            foreach (var (labelId, result) in results)
            {
                Sql.Execute(connection,
                    "UPDATE print_job_labels SET result = @result, reported_at_utc = @now " +
                    "WHERE job_id = @jobId AND label_id = @labelId;",
                    ("@result", result), ("@now", nowUtc), ("@jobId", jobId), ("@labelId", labelId));
            }

            if (status == PrintJobStatus.Confirmed)
            {
                var printedIds = results.Where(pair => pair.Value == PrintLabelResult.Printed)
                    .Select(pair => pair.Key).ToArray();
                if (printedIds.Length > 0)
                {
                    var placeholders = string.Join(", ", printedIds.Select((_, index) => $"@p{index}"));
                    Sql.Execute(connection,
                        $"UPDATE ng_labels SET printed_count = printed_count + 1, last_printed_at_utc = @now " +
                        $"WHERE id IN ({placeholders});",
                        printedIds.Select((_, index) => (Name: $"@p{index}", Value: (object?)printedIds[index]))
                            .Append(("@now", nowUtc)).ToArray());
                }
            }

            transaction.Commit();
            return ReadJob(connection, jobId)
                ?? throw new InvalidOperationException($"Job cetak {jobId} tidak ditemukan setelah konfirmasi.");
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    public (int Jobs, int Pending) JobTotals(string ns)
    {
        var canonical = CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        var jobs = Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM print_jobs j JOIN label_batches b ON b.id = j.batch_id WHERE b.namespace = @namespace;",
            ("@namespace", canonical));
        var pending = Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM print_jobs j JOIN label_batches b ON b.id = j.batch_id " +
            "WHERE b.namespace = @namespace AND j.status = 'EXPORTED';",
            ("@namespace", canonical));
        return ((int)jobs, (int)pending);
    }

    public int CountBatches(string ns)
    {
        var canonical = CanonicalNamespace(ns);
        using var connection = _db.OpenConnection();
        return (int)Sql.ScalarLong(connection,
            "SELECT COUNT(1) FROM label_batches WHERE namespace = @namespace;", ("@namespace", canonical));
    }

    // -----------------------------------------------------------------------
    // Internal
    // -----------------------------------------------------------------------

    private static string CanonicalNamespace(string? ns) =>
        StockLabelRules.NormalizeNamespace(ns) ?? StockLabelRules.Ng;

    private static long AllocateBlock(DbConnection connection, string canonical, int quantity, string nowUtc)
    {
        Sql.Execute(connection,
            "UPDATE label_sequences SET next_value = next_value + @quantity, updated_at_utc = @now WHERE name = @name;",
            ("@quantity", quantity), ("@now", nowUtc), ("@name", canonical));
        return Sql.ScalarLong(connection,
            "SELECT next_value - @quantity FROM label_sequences WHERE name = @name;",
            ("@quantity", quantity), ("@name", canonical));
    }

    public static string BuildBatchId(long firstSeq) =>
        StockLabelRules.BuildBatchId(StockLabelRules.Ng, firstSeq);

    private LabelBatchRecord? ReadBatch(DbConnection connection, string? batchId, string? idempotencyKey)
    {
        var sql = batchId is not null
            ? $"{BatchSelect} WHERE b.id = @batchId;"
            : $"{BatchSelect} WHERE b.idempotency_key = @key;";
        return Sql.ReadOne(connection, sql, MapBatch,
            ("@batchId", batchId), ("@key", idempotencyKey));
    }

    private PrintJobRecord? ReadJob(DbConnection connection, string jobId)
    {
        var job = Sql.ReadOne(connection, $"{JobSelect} WHERE id = @id;", MapJob, ("@id", jobId));
        if (job is not null) job.LabelIds = JobLabelIds(connection, job.Id);
        return job;
    }

    private static string BuildBatchWhere(string? search)
    {
        var clauses = new List<string> { "(@namespace IS NULL OR b.namespace = @namespace)" };
        if (!string.IsNullOrWhiteSpace(search))
        {
            clauses.Add("(lower(b.id) LIKE lower(@like) ESCAPE '\\' OR lower(b.note) LIKE lower(@like) ESCAPE '\\' " +
                        "OR lower(b.created_by_name) LIKE lower(@like) ESCAPE '\\')");
        }

        clauses.Add("(@from IS NULL OR b.created_at_utc >= @from)");
        clauses.Add("(@to IS NULL OR b.created_at_utc < @to)");
        return "WHERE " + string.Join(" AND ", clauses);
    }

    private static string? LikeTerm(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        var escaped = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return $"%{escaped}%";
    }

    private static LabelBatchRecord MapBatch(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        Namespace = Sql.Text(reader, "namespace"),
        Quantity = Sql.Int(reader, "quantity"),
        FirstSeq = Convert.ToInt64(reader.GetValue(reader.GetOrdinal("first_seq"))),
        LastSeq = Convert.ToInt64(reader.GetValue(reader.GetOrdinal("last_seq"))),
        Note = Sql.Text(reader, "note"),
        CreatedByAccountId = Sql.Text(reader, "created_by_account_id"),
        CreatedByName = Sql.Text(reader, "created_by_name"),
        CreatedAtUtc = Sql.Text(reader, "created_at_utc"),
        IdempotencyKey = Sql.Text(reader, "idempotency_key"),
        RequestHash = Sql.Text(reader, "request_hash"),
        PoleCode = Sql.Text(reader, "pole_code"),
        ProductionDate = Sql.Text(reader, "production_date"),
        BatchCode = Sql.Text(reader, "batch_code"),
        WorkOrderId = Sql.NullableText(reader, "work_order_id"),
        WorkOrderNumber = Sql.Text(reader, "work_order_number"),
        AvailableCount = Sql.Int(reader, "available_count"),
        BoundCount = Sql.Int(reader, "bound_count"),
        PrintJobCount = Sql.Int(reader, "print_job_count"),
        ConfirmedPrintCount = Sql.Int(reader, "confirmed_print_count"),
        LastPrintedAtUtc = Sql.NullableText(reader, "last_printed_at_utc"),
    };

    private static NgLabelRecord MapLabel(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        Seq = Convert.ToInt64(reader.GetValue(reader.GetOrdinal("seq"))),
        Namespace = Sql.Text(reader, "namespace"),
        Payload = Sql.Text(reader, "payload"),
        BatchId = Sql.Text(reader, "batch_id"),
        Status = Sql.Text(reader, "status"),
        BoundSerial = Sql.NullableText(reader, "bound_serial"),
        BoundAtUtc = Sql.NullableText(reader, "bound_at_utc"),
        PrintedCount = Sql.Int(reader, "printed_count"),
        LastPrintedAtUtc = Sql.NullableText(reader, "last_printed_at_utc"),
        CreatedAtUtc = Sql.Text(reader, "created_at_utc"),
    };

    private static PrintJobRecord MapJob(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        BatchId = Sql.Text(reader, "batch_id"),
        Kind = Sql.Text(reader, "kind"),
        Channel = Sql.Text(reader, "channel"),
        Status = Sql.Text(reader, "status"),
        Quantity = Sql.Int(reader, "quantity"),
        RequestedByAccountId = Sql.Text(reader, "requested_by_account_id"),
        RequestedByName = Sql.Text(reader, "requested_by_name"),
        RequestedAtUtc = Sql.Text(reader, "requested_at_utc"),
        ConfirmedAtUtc = Sql.NullableText(reader, "confirmed_at_utc"),
        ConfirmedCount = reader.IsDBNull(reader.GetOrdinal("confirmed_count"))
            ? null
            : Convert.ToInt32(reader.GetValue(reader.GetOrdinal("confirmed_count"))),
        ExportFilename = Sql.NullableText(reader, "export_filename"),
        Note = Sql.Text(reader, "note"),
        IdempotencyKey = Sql.NullableText(reader, "idempotency_key"),
    };

    private static bool IsIdempotencyCollision(DbException exception) =>
        Sql.UniqueViolation(exception, "label_batches_idempotency_key_key");

    private static void SafeRollback(DbTransaction transaction)
    {
        try
        {
            transaction.Rollback();
        }
        catch (InvalidOperationException)
        {
            // Transaksi sudah diselesaikan.
        }
        catch (DbException)
        {
            // Koneksi sudah ditutup/di-dispose.
        }
    }
}
