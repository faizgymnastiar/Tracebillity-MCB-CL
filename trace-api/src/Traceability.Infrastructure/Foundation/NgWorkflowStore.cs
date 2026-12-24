using System.Data.Common;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

/// <summary>Hasil satu operasi tulis NG/rework/OK; Reused = retry memakai kunci idempotensi lama.</summary>
public sealed class NgWriteOutcome
{
    public bool Reused { get; set; }
    public string UnitId { get; set; } = string.Empty;
    /// <summary>ID record yang dibuat: kejadian NG, catatan rework, atau hasil OK.</summary>
    public string RecordId { get; set; } = string.Empty;
}

/// <summary>
/// Perintah tulis yang sudah divalidasi service: snapshot master, konteks sesi, dan
/// kunci idempotensi. Store hanya menegakkan invariant transisi di dalam transaksi.
/// </summary>
public sealed class NgWriteCommand
{
    public string Operation { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Hash { get; set; } = string.Empty;
    public string NowUtc { get; set; } = string.Empty;
    public string ActorAccountId { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public string ShiftCode { get; set; } = string.Empty;
    public string LineCode { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string SkuCode { get; set; } = string.Empty;
    public string FamilyCode { get; set; } = string.Empty;
    public int MaxAttempts { get; set; } = NgAttemptRules.DefaultMaxAttempts;
    public string Note { get; set; } = string.Empty;

    /// <summary>ID label internal (INT-000123 / NG-000123) untuk operasi station/repair/pairing.</summary>
    public string LabelId { get; set; } = string.Empty;
    public string LabelPayload { get; set; } = string.Empty;
    /// <summary>Serial hasil ketik/scan operator; null pada NG pertama.</summary>
    public string? Serial { get; set; }
    /// <summary>ID unit, serial, atau label untuk operasi repair.</summary>
    public string UnitRef { get; set; } = string.Empty;
    /// <summary>Aksi perbaikan singkat yang disimpan pada catatan repair.</summary>
    public string ReworkAction { get; set; } = string.Empty;

    public string StageId { get; set; } = string.Empty;
    public string StageCode { get; set; } = string.Empty;
    public string StageName { get; set; } = string.Empty;
    public int StageSeq { get; set; }
    public string FirstStageLabel { get; set; } = string.Empty;
    public string DefectId { get; set; } = string.Empty;
    public string DefectGroup { get; set; } = string.Empty;
    public string DefectName { get; set; } = string.Empty;

    /// <summary>WO aktif pelaku saat transaksi; menjadi tujuan pada OK akhir.</summary>
    public string? WorkOrderId { get; set; }
    public string? WorkOrderNumber { get; set; }
    public string? WorkOrderClient { get; set; }
    public string? SnPattern { get; set; }
}

/// <summary>Hitungan layar karantina/station: antrean status, OK hari ini, dan volume kejadian.</summary>
public sealed class NgWorkloadCounts
{
    public int InProgress { get; set; }
    public int ReadyPairing { get; set; }
    public int StationWaiting { get; set; }
    public int StationOkToday { get; set; }
    public int StationNgToday { get; set; }
    public int Quarantine { get; set; }
    public int Retest { get; set; }
    public int QcHold { get; set; }
    public int OkFinalToday { get; set; }
    public int NgEventsToday { get; set; }
    public int ReworkToday { get; set; }
}

/// <summary>
/// Akses data alur NG → rework → OK akhir (Fase 3). Setiap operasi tulis berjalan
/// dalam satu transaksi: kunci idempotensi ditulis lebih dulu, label diikat lewat
/// UPDATE bersyarat, dan perpindahan status dijaga WHERE status/attempts sehingga dua
/// operator yang memindai bersamaan hanya menghasilkan satu hasil sah.
/// </summary>
public sealed class NgWorkflowStore
{
    private const string UnitSelect =
        "SELECT u.id AS id, u.serial AS serial, u.label_id AS label_id, u.status AS status, " +
        "u.attempts AS attempts, u.family_code AS family_code, u.sku_code AS sku_code, u.stage_code AS stage_code, " +
        "u.next_stage_code AS next_stage_code, " +
        "u.origin_wo_id AS origin_wo_id, u.origin_wo_number AS origin_wo_number, " +
        "u.origin_client AS origin_client, u.origin_session_id AS origin_session_id, " +
        "u.target_wo_id AS target_wo_id, u.target_wo_number AS target_wo_number, " +
        "u.target_client AS target_client, u.target_session_id AS target_session_id, " +
        "u.first_ng_at_utc AS first_ng_at_utc, u.last_event_at_utc AS last_event_at_utc, " +
        "u.ok_at_utc AS ok_at_utc, u.ok_actor_name AS ok_actor_name, " +
        "u.created_at_utc AS created_at_utc, u.updated_at_utc AS updated_at_utc, " +
        "(SELECT l.payload FROM ng_labels l WHERE l.id = u.label_id) AS label_payload " +
        "FROM units u";

    private const string StationScanSelect =
        "SELECT id, unit_id, seq, label_id, stage_id, stage_code, stage_name, stage_seq, attempt_no, " +
        "wo_id, wo_number, actor_account_id, actor_name, shift_code, line_code, sku_code, family_code, " +
        "session_id, note, occurred_at_utc FROM unit_station_scans";

    private const string NgEventSelect =
        "SELECT id, unit_id, seq, label_id, stage_id, stage_code, stage_name, defect_id, defect_group, defect_name, " +
        "attempt_no, disposition, wo_origin_id, wo_origin_number, actor_account_id, actor_name, shift_code, " +
        "line_code, sku_code, family_code, session_id, note, occurred_at_utc FROM unit_ng_events";

    private const string ReworkSelect =
        "SELECT id, unit_id, attempt_no, ng_event_id, action, actor_account_id, actor_name, shift_code, " +
        "line_code, session_id, note, performed_at_utc FROM unit_rework_events";

    private const string OkSelect =
        "SELECT id, unit_id, serial, label_id, mode, wo_target_id, wo_target_number, client, actor_account_id, " +
        "actor_name, shift_code, line_code, sku_code, session_id, occurred_at_utc FROM unit_ok_scans";

    private readonly TraceDb _db;

    public NgWorkflowStore(TraceDb db) => _db = db;

    // -----------------------------------------------------------------------
    // Baca
    // -----------------------------------------------------------------------

    public ScanRequestKeyRecord? FindKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        using var connection = _db.OpenConnection();
        return FindKeyCore(connection, key);
    }

    /// <summary>Unit berdasarkan ID, serial, atau label internal ("NG:000123"/"NG-000123").</summary>
    public UnitRecord? ResolveUnit(string reference)
    {
        using var connection = _db.OpenConnection();
        return ResolveUnitCore(connection, reference);
    }

    public UnitRecord? FindUnit(string unitId)
    {
        if (string.IsNullOrWhiteSpace(unitId)) return null;
        using var connection = _db.OpenConnection();
        return Sql.ReadOne(connection, $"{UnitSelect} WHERE u.id = @id;", MapUnit, ("@id", unitId));
    }

    public UnitRecord? FindUnitByLabel(string labelId)
    {
        using var connection = _db.OpenConnection();
        return FindUnitByLabelCore(connection, labelId);
    }

    public UnitRecord? FindUnitBySerial(string serial)
    {
        using var connection = _db.OpenConnection();
        return FindUnitBySerialCore(connection, serial);
    }

    public StationScanRecord? FindStationScan(string scanId)
    {
        if (string.IsNullOrWhiteSpace(scanId)) return null;
        using var connection = _db.OpenConnection();
        return Sql.ReadOne(connection, $"{StationScanSelect} WHERE id = @id;", MapStationScan, ("@id", scanId));
    }

    public List<StationScanRecord> StationScans(string unitId)
    {
        using var connection = _db.OpenConnection();
        return Sql.ReadList(connection, $"{StationScanSelect} WHERE unit_id = @unitId ORDER BY seq;",
            MapStationScan, ("@unitId", unitId));
    }

    public List<UnitRecord> StationWaitingUnits(string stageCode, string? skuCode, bool isFirstStage, int limit)
    {
        if (isFirstStage)
        {
            using var connection = _db.OpenConnection();
            var sql = $"{UnitSelect} WHERE u.status = 'REWORK_RETEST' AND upper(u.next_stage_code) = upper(@stage) " +
                      "AND (@sku IS NULL OR u.sku_code = @sku) ORDER BY u.last_event_at_utc DESC, u.id DESC";
            if (limit > 0) sql += $" LIMIT {limit}";
            return Sql.ReadList(connection, sql + ";", MapUnit, ("@stage", stageCode), ("@sku", skuCode));
        }

        using var conn = _db.OpenConnection();
        var q = $"{UnitSelect} WHERE u.status IN ('IN_PROGRESS', 'REWORK_RETEST') " +
                "AND upper(u.next_stage_code) = upper(@stage) AND (@sku IS NULL OR u.sku_code = @sku) " +
                "ORDER BY u.last_event_at_utc ASC, u.id ASC";
        if (limit > 0) q += $" LIMIT {limit}";
        return Sql.ReadList(conn, q + ";", MapUnit, ("@stage", stageCode), ("@sku", skuCode));
    }

    public List<RecentStationScanDto> RecentStationActivity(string stageCode, string fromUtc, string toUtc, int limit)
    {
        using var connection = _db.OpenConnection();
        return Sql.ReadList(connection, """
            SELECT id, label_payload, result, stage_code, defect_name, actor_name, occurred_at_utc
            FROM (
                SELECT s.id, COALESCE(l.payload, s.label_id) AS label_payload, 'OK' AS result,
                       s.stage_code, '' AS defect_name, s.actor_name, s.occurred_at_utc
                FROM unit_station_scans s
                LEFT JOIN ng_labels l ON l.id = s.label_id
                WHERE upper(s.stage_code) = upper(@stage) AND s.occurred_at_utc >= @from AND s.occurred_at_utc < @to
                UNION ALL
                SELECT e.id, COALESCE(l.payload, e.label_id) AS label_payload, 'NG' AS result,
                       e.stage_code, e.defect_name, e.actor_name, e.occurred_at_utc
                FROM unit_ng_events e
                LEFT JOIN ng_labels l ON l.id = e.label_id
                WHERE upper(e.stage_code) = upper(@stage) AND e.occurred_at_utc >= @from AND e.occurred_at_utc < @to
            ) t
            ORDER BY occurred_at_utc DESC
            LIMIT @limit;
            """,
            reader => new RecentStationScanDto
            {
                Id = Sql.Text(reader, "id"),
                LabelPayload = Sql.Text(reader, "label_payload"),
                Result = Sql.Text(reader, "result"),
                StageCode = Sql.Text(reader, "stage_code"),
                DefectName = Sql.Text(reader, "defect_name"),
                ActorName = Sql.Text(reader, "actor_name"),
                OccurredAtUtc = Sql.Text(reader, "occurred_at_utc"),
            },
            ("@stage", stageCode), ("@from", fromUtc), ("@to", toUtc), ("@limit", limit));
    }

    public NgEventRecord? FindNgEvent(string eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId)) return null;
        using var connection = _db.OpenConnection();
        return Sql.ReadOne(connection, $"{NgEventSelect} WHERE id = @id;", MapNgEvent, ("@id", eventId));
    }

    public ReworkEventRecord? FindReworkEvent(string eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId)) return null;
        using var connection = _db.OpenConnection();
        return Sql.ReadOne(connection, $"{ReworkSelect} WHERE id = @id;", MapRework, ("@id", eventId));
    }

    public OkScanRecord? FindOkScan(string unitId)
    {
        using var connection = _db.OpenConnection();
        return FindOkScanCore(connection, unitId);
    }

    public List<NgEventRecord> NgEvents(string unitId)
    {
        using var connection = _db.OpenConnection();
        return NgEventsCore(connection, unitId);
    }

    public List<ReworkEventRecord> ReworkEvents(string unitId)
    {
        using var connection = _db.OpenConnection();
        return ReworkEventsCore(connection, unitId);
    }

    /// <summary>Antrean unit per status untuk layar karantina (terbaru lebih dulu).</summary>
    public List<UnitRecord> UnitsByStatus(string status, int limit)
    {
        using var connection = _db.OpenConnection();
        var sql = $"{UnitSelect} WHERE u.status = @status ORDER BY u.last_event_at_utc DESC, u.id DESC";
        if (limit > 0) sql += $" LIMIT {limit}";
        return Sql.ReadList(connection, sql + ";", MapUnit, ("@status", status));
    }

    public (List<UnitRecord> Items, int Total) QueryUnits(string? search, string? status, int page, int pageSize)
    {
        using var connection = _db.OpenConnection();
        var where = "WHERE (@status IS NULL OR u.status = @status)";
        var like = LikeTerm(search);
        if (like is not null)
        {
            where += " AND (lower(u.serial) LIKE lower(@like) ESCAPE '\\' OR lower(u.label_id) LIKE lower(@like) ESCAPE '\\' " +
                     "OR lower(u.origin_wo_number) LIKE lower(@like) ESCAPE '\\' OR lower(u.target_wo_number) LIKE lower(@like) ESCAPE '\\' " +
                     "OR lower(u.id) LIKE lower(@like) ESCAPE '\\')";
        }

        var parameters = new (string, object?)[] { ("@status", status), ("@like", like) };
        var total = Sql.ScalarLong(connection, $"SELECT COUNT(1) FROM units u {where};", parameters);
        var rows = Sql.ReadList(connection,
            $"{UnitSelect} {where} ORDER BY u.last_event_at_utc DESC, u.id DESC LIMIT @limit OFFSET @offset;",
            MapUnit, parameters
                .Append(("@limit", pageSize))
                .Append(("@offset", (page - 1) * pageSize))
                .ToArray());
        return (rows, (int)total);
    }

    /// <summary>Hitungan layar; rentang UTC sudah dihitung service dari hari WIB.</summary>
    public NgWorkloadCounts Counts(string fromUtc, string toUtc, string? stationCode = null, string? skuCode = null)
    {
        using var connection = _db.OpenConnection();
        var stageFilter = string.IsNullOrWhiteSpace(stationCode) ? null : stationCode.Trim().ToUpperInvariant();
        var skuFilter = string.IsNullOrWhiteSpace(skuCode) ? null : skuCode.Trim();
        return new NgWorkloadCounts
        {
            InProgress = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM units WHERE status = 'IN_PROGRESS';"),
            ReadyPairing = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM units WHERE status = 'READY_PAIRING';"),
            StationWaiting = stageFilter is null
                ? 0
                : (int)Sql.ScalarLong(connection,
                    "SELECT COUNT(1) FROM units WHERE status IN ('IN_PROGRESS', 'REWORK_RETEST') " +
                    "AND upper(next_stage_code) = @stage AND (@sku IS NULL OR sku_code = @sku);",
                    ("@stage", stageFilter), ("@sku", skuFilter)),
            StationOkToday = stageFilter is null
                ? 0
                : (int)Sql.ScalarLong(connection,
                    "SELECT COUNT(1) FROM unit_station_scans WHERE upper(stage_code) = @stage " +
                    "AND occurred_at_utc >= @from AND occurred_at_utc < @to;",
                    ("@stage", stageFilter), ("@from", fromUtc), ("@to", toUtc)),
            StationNgToday = stageFilter is null
                ? 0
                : (int)Sql.ScalarLong(connection,
                    "SELECT COUNT(1) FROM unit_ng_events WHERE upper(stage_code) = @stage " +
                    "AND occurred_at_utc >= @from AND occurred_at_utc < @to;",
                    ("@stage", stageFilter), ("@from", fromUtc), ("@to", toUtc)),
            Quarantine = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM units WHERE status = 'NG_QUARANTINE';"),
            Retest = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM units WHERE status = 'REWORK_RETEST';"),
            QcHold = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM units WHERE status = 'QC_HOLD';"),
            OkFinalToday = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM unit_ok_scans WHERE occurred_at_utc >= @from AND occurred_at_utc < @to;",
                ("@from", fromUtc), ("@to", toUtc)),
            NgEventsToday = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM unit_ng_events WHERE occurred_at_utc >= @from AND occurred_at_utc < @to;",
                ("@from", fromUtc), ("@to", toUtc)),
            ReworkToday = (int)Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM unit_rework_events WHERE performed_at_utc >= @from AND performed_at_utc < @to;",
                ("@from", fromUtc), ("@to", toUtc)),
        };
    }

    // -----------------------------------------------------------------------
    // Tulis transaksional
    // -----------------------------------------------------------------------

    /// <summary>
    /// Scan OK pada satu station inspeksi (ST-01 .. ST-08).
    /// Di station pertama, ID Internal stok AVAILABLE terkecil wajib dipakai urut (+1) dan diikat ke unit baru.
    /// </summary>
    public NgWriteOutcome RecordStationOk(NgWriteCommand cmd, bool isFirstStage, string? nextStageCode)
    {
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        try
        {
            InsertKey(connection, cmd);

            var labelRow = Sql.ReadOne(connection,
                "SELECT l.id, l.status, l.payload, COALESCE(b.work_order_id, '') AS batch_wo_id " +
                "FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id " +
                "WHERE l.id = @id AND l.namespace IN ('INT', 'NG');",
                reader => new
                {
                    Id = Sql.Text(reader, "id"),
                    Status = Sql.Text(reader, "status"),
                    Payload = Sql.Text(reader, "payload"),
                    BatchWoId = Sql.Text(reader, "batch_wo_id"),
                },
                ("@id", cmd.LabelId))
                ?? throw FoundationErrors.Conflict("LABEL_UNKNOWN",
                    $"ID Internal {cmd.LabelId} belum pernah diterbitkan.");

            if (string.Equals(labelRow.Status, LabelStatus.Void, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("LABEL_VOID", $"ID Internal {cmd.LabelId} sudah dibatalkan.");
            }

            if (!string.IsNullOrWhiteSpace(cmd.WorkOrderId) &&
                !string.IsNullOrWhiteSpace(labelRow.BatchWoId) &&
                !string.Equals(labelRow.BatchWoId, cmd.WorkOrderId, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("LABEL_WRONG_WO",
                    $"ID Internal {labelRow.Payload} diterbitkan untuk WO lain, bukan WO {cmd.WorkOrderNumber}.");
            }

            var unit = FindUnitByLabelCore(connection, cmd.LabelId);
            var nextStatus = string.IsNullOrWhiteSpace(nextStageCode) ? UnitStatus.ReadyPairing : UnitStatus.InProgress;
            string unitId;
            int attemptNo;
            int scanSeq;

            if (unit is null)
            {
                if (!isFirstStage)
                {
                    throw FoundationErrors.Conflict("STATION_OUT_OF_ORDER",
                        $"ID Internal {labelRow.Payload} belum dipindai di station pertama ({cmd.FirstStageLabel}).");
                }

                if (!string.Equals(labelRow.Status, LabelStatus.Available, StringComparison.Ordinal))
                {
                    throw FoundationErrors.Conflict("LABEL_ALREADY_BOUND",
                        $"ID Internal {cmd.LabelId} sudah terikat ke unit lain.");
                }

                var bound = Sql.ExecuteCount(connection,
                    "UPDATE ng_labels SET status = 'BOUND', bound_serial = @boundRef, bound_at_utc = @now " +
                    "WHERE id = @id AND namespace IN ('INT', 'NG') AND status = 'AVAILABLE';",
                    ("@boundRef", cmd.WorkOrderNumber is { Length: > 0 } ? $"WO {cmd.WorkOrderNumber}" : null),
                    ("@now", cmd.NowUtc), ("@id", cmd.LabelId));
                if (bound != 1)
                {
                    throw FoundationErrors.Conflict("LABEL_ALREADY_BOUND",
                        $"ID Internal {cmd.LabelId} baru saja dipakai operator lain; pindai label berikutnya.");
                }

                unitId = NewId();
                attemptNo = 0;
                scanSeq = 1;
                Sql.Execute(connection,
                    "INSERT INTO units (id, serial, label_id, status, attempts, family_code, sku_code, stage_code, next_stage_code, " +
                    "origin_wo_id, origin_wo_number, origin_client, origin_session_id, " +
                    "first_ng_at_utc, last_event_at_utc, created_at_utc, updated_at_utc) " +
                    "VALUES (@id, NULL, @labelId, @status, 0, @family, @sku, @stage, @nextStage, " +
                    "@woId, @woNumber, @client, @session, NULL, @now, @now, @now);",
                    ("@id", unitId), ("@labelId", cmd.LabelId), ("@status", nextStatus),
                    ("@family", cmd.FamilyCode), ("@sku", cmd.SkuCode), ("@stage", cmd.StageCode),
                    ("@nextStage", nextStageCode), ("@woId", cmd.WorkOrderId), ("@woNumber", cmd.WorkOrderNumber),
                    ("@client", cmd.WorkOrderClient), ("@session", cmd.SessionId), ("@now", cmd.NowUtc));
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(unit.SkuCode) &&
                    !string.Equals(unit.SkuCode, cmd.SkuCode, StringComparison.OrdinalIgnoreCase))
                {
                    throw FoundationErrors.Conflict("SKU_MISMATCH",
                        $"Unit {labelRow.Payload} tercatat untuk SKU {unit.SkuCode}, bukan {cmd.SkuCode}.");
                }

                switch (unit.Status)
                {
                    case UnitStatus.OkFinal:
                        throw FoundationErrors.Conflict("UNIT_FINISHED",
                            "Unit ini sudah lulus Pairing ID & SN; tidak dapat dipindai di station lagi.");
                    case UnitStatus.QcHold:
                        throw FoundationErrors.Conflict("QC_HOLD",
                            "Unit ini dalam status Tahan QC; menunggu disposisi QC.");
                    case UnitStatus.Quarantine:
                        throw FoundationErrors.Conflict("UNIT_IN_REPAIR",
                            $"Unit {labelRow.Payload} sedang menunggu Repair (NG di {unit.StageCode}). Selesaikan Repair terlebih dahulu.");
                    case UnitStatus.ReadyPairing:
                        throw FoundationErrors.Conflict("STATION_ALREADY_COMPLETED",
                            $"Unit {labelRow.Payload} sudah lulus semua station dan siap Pairing ID Internal + SN PLN.");
                }

                if (!string.Equals(unit.NextStageCode, cmd.StageCode, StringComparison.OrdinalIgnoreCase))
                {
                    var expected = string.IsNullOrWhiteSpace(unit.NextStageCode) ? "station berikutnya" : unit.NextStageCode;
                    throw FoundationErrors.Conflict("STATION_OUT_OF_ORDER",
                        $"Unit {labelRow.Payload} wajib dipindai di station {expected} terlebih dahulu (bukan {cmd.StageCode}).");
                }

                unitId = unit.Id;
                attemptNo = unit.Attempts;
                scanSeq = (int)Sql.ScalarLong(connection,
                    "SELECT COALESCE(MAX(seq), 0) + 1 FROM unit_station_scans WHERE unit_id = @unitId;",
                    ("@unitId", unitId));

                var changed = Sql.ExecuteCount(connection,
                    "UPDATE units SET status = @status, stage_code = @stage, next_stage_code = @nextStage, " +
                    "last_event_at_utc = @now, updated_at_utc = @now " +
                    "WHERE id = @id AND status IN ('IN_PROGRESS', 'REWORK_RETEST') AND upper(next_stage_code) = upper(@stage);",
                    ("@status", nextStatus), ("@stage", cmd.StageCode), ("@nextStage", nextStageCode),
                    ("@now", cmd.NowUtc), ("@id", unitId));
                if (changed != 1)
                {
                    throw FoundationErrors.Conflict("STATE_CHANGED",
                        "Status unit berubah saat transaksi berjalan; pindai ulang sekali lagi.");
                }
            }

            var scanId = NewId();
            Sql.Execute(connection,
                "INSERT INTO unit_station_scans (id, unit_id, seq, label_id, stage_id, stage_code, stage_name, stage_seq, " +
                "attempt_no, wo_id, wo_number, actor_account_id, actor_name, shift_code, line_code, sku_code, family_code, " +
                "session_id, note, occurred_at_utc) " +
                "VALUES (@id, @unitId, @seq, @labelId, @stageId, @stageCode, @stageName, @stageSeq, @attempt, @woId, @woNumber, " +
                "@accountId, @actor, @shift, @line, @sku, @family, @session, @note, @now);",
                ("@id", scanId), ("@unitId", unitId), ("@seq", scanSeq), ("@labelId", cmd.LabelId),
                ("@stageId", cmd.StageId), ("@stageCode", cmd.StageCode), ("@stageName", cmd.StageName),
                ("@stageSeq", cmd.StageSeq), ("@attempt", attemptNo), ("@woId", cmd.WorkOrderId),
                ("@woNumber", cmd.WorkOrderNumber), ("@accountId", cmd.ActorAccountId), ("@actor", cmd.ActorName),
                ("@shift", cmd.ShiftCode), ("@line", cmd.LineCode), ("@sku", cmd.SkuCode),
                ("@family", cmd.FamilyCode), ("@session", cmd.SessionId), ("@note", cmd.Note), ("@now", cmd.NowUtc));

            SealKey(connection, cmd.Key, unitId, scanId);
            transaction.Commit();
            return new NgWriteOutcome { UnitId = unitId, RecordId = scanId };
        }
        catch (DbException exception) when (IsKeyCollision(exception))
        {
            SafeRollback(transaction);
            return Replay(connection, cmd);
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    /// <summary>
    /// Catat NG di Pos Scan NG (bisa sebelum ST-01 OK, pada station yang sedang ditunggu,
    /// atau pada station yang sudah dilewati sebelum unit masuk Pairing SN).
    /// </summary>
    public NgWriteOutcome RecordStationNg(NgWriteCommand cmd, bool isFirstStage, IReadOnlyList<string> orderedStageCodes)
    {
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        try
        {
            InsertKey(connection, cmd);

            var labelRow = Sql.ReadOne(connection,
                "SELECT l.id, l.status, l.payload, COALESCE(b.work_order_id, '') AS batch_wo_id " +
                "FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id " +
                "WHERE l.id = @id AND l.namespace IN ('INT', 'NG');",
                reader => new
                {
                    Id = Sql.Text(reader, "id"),
                    Status = Sql.Text(reader, "status"),
                    Payload = Sql.Text(reader, "payload"),
                    BatchWoId = Sql.Text(reader, "batch_wo_id"),
                },
                ("@id", cmd.LabelId))
                ?? throw FoundationErrors.Conflict("LABEL_UNKNOWN",
                    $"ID Internal {cmd.LabelId} belum pernah diterbitkan.");

            if (string.Equals(labelRow.Status, LabelStatus.Void, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("LABEL_VOID", $"ID Internal {cmd.LabelId} sudah dibatalkan.");
            }

            if (!string.IsNullOrWhiteSpace(cmd.WorkOrderId) &&
                !string.IsNullOrWhiteSpace(labelRow.BatchWoId) &&
                !string.Equals(labelRow.BatchWoId, cmd.WorkOrderId, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("LABEL_WRONG_WO",
                    $"ID Internal {labelRow.Payload} diterbitkan untuk WO lain, bukan WO {cmd.WorkOrderNumber}.");
            }

            var unit = FindUnitByLabelCore(connection, cmd.LabelId);
            string unitId;
            string eventId = NewId();

            if (unit is null)
            {
                if (!isFirstStage)
                {
                    throw FoundationErrors.Conflict("STATION_OUT_OF_ORDER",
                        $"ID Internal {labelRow.Payload} belum pernah scan OK di {cmd.FirstStageLabel}; NG awal hanya bisa dicatat pada station pertama ({cmd.FirstStageLabel}).");
                }

                if (!string.Equals(labelRow.Status, LabelStatus.Available, StringComparison.Ordinal))
                {
                    throw FoundationErrors.Conflict("LABEL_ALREADY_BOUND",
                        $"ID Internal {cmd.LabelId} sudah terikat ke unit lain.");
                }

                var bound = Sql.ExecuteCount(connection,
                    "UPDATE ng_labels SET status = 'BOUND', bound_serial = @boundRef, bound_at_utc = @now " +
                    "WHERE id = @id AND namespace IN ('INT', 'NG') AND status = 'AVAILABLE';",
                    ("@boundRef", cmd.WorkOrderNumber is { Length: > 0 } ? $"WO {cmd.WorkOrderNumber}" : null),
                    ("@now", cmd.NowUtc), ("@id", cmd.LabelId));
                if (bound != 1)
                {
                    throw FoundationErrors.Conflict("LABEL_ALREADY_BOUND",
                        $"ID Internal {cmd.LabelId} baru saja dipakai operator lain; pindai label berikutnya.");
                }

                unitId = NewId();
                Sql.Execute(connection,
                    "INSERT INTO units (id, serial, label_id, status, attempts, family_code, sku_code, stage_code, next_stage_code, " +
                    "origin_wo_id, origin_wo_number, origin_client, origin_session_id, " +
                    "first_ng_at_utc, last_event_at_utc, created_at_utc, updated_at_utc) " +
                    "VALUES (@id, NULL, @labelId, @status, 0, @family, @sku, @stage, @stage, " +
                    "@woId, @woNumber, @client, @session, @now, @now, @now, @now);",
                    ("@id", unitId), ("@labelId", cmd.LabelId), ("@status", UnitStatus.Quarantine),
                    ("@family", cmd.FamilyCode), ("@sku", cmd.SkuCode), ("@stage", cmd.StageCode),
                    ("@woId", cmd.WorkOrderId), ("@woNumber", cmd.WorkOrderNumber),
                    ("@client", cmd.WorkOrderClient), ("@session", cmd.SessionId), ("@now", cmd.NowUtc));

                InsertNgEvent(connection, eventId, unitId, 1, 0, NgDisposition.ReworkRequired, cmd.LabelId, cmd);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(unit.SkuCode) &&
                    !string.Equals(unit.SkuCode, cmd.SkuCode, StringComparison.OrdinalIgnoreCase))
                {
                    throw FoundationErrors.Conflict("SKU_MISMATCH",
                        $"Unit {labelRow.Payload} tercatat untuk SKU {unit.SkuCode}, bukan {cmd.SkuCode}.");
                }

                switch (unit.Status)
                {
                    case UnitStatus.OkFinal:
                        throw FoundationErrors.Conflict("UNIT_FINISHED",
                            "Unit ini sudah lulus Pairing ID & SN; tidak dapat dicatat NG di Pos Scan NG.");
                    case UnitStatus.QcHold:
                        throw FoundationErrors.Conflict("QC_HOLD",
                            "Unit ini dalam status Tahan QC; kejadian NG baru menunggu disposisi QC.");
                    case UnitStatus.Quarantine:
                        throw FoundationErrors.Conflict("NG_DUPLICATE",
                            $"Unit {labelRow.Payload} sedang menunggu Repair; selesaikan Repair sebelum uji ulang.");
                }

                var selectedIdx = FindStageIndex(orderedStageCodes, cmd.StageCode);
                var maxAllowedIdx = unit.Status == UnitStatus.ReadyPairing
                    ? orderedStageCodes.Count - 1
                    : FindStageIndex(orderedStageCodes, unit.NextStageCode);
                if (selectedIdx < 0 || (maxAllowedIdx >= 0 && selectedIdx > maxAllowedIdx))
                {
                    var expected = string.IsNullOrWhiteSpace(unit.NextStageCode) ? "station berikutnya" : unit.NextStageCode;
                    throw FoundationErrors.Conflict("STATION_OUT_OF_ORDER",
                        $"Unit {labelRow.Payload} belum mencapai {cmd.StageCode} (baru sampai {expected}).");
                }

                unitId = unit.Id;
                var newStatus = NgAttemptRules.StatusAfterNg(unit.Attempts, cmd.MaxAttempts);
                var disposition = NgAttemptRules.DispositionAfterNg(unit.Attempts, cmd.MaxAttempts);
                var nextStageAfterNg = newStatus == UnitStatus.QcHold ? null : cmd.StageCode;
                var seq = (int)Sql.ScalarLong(connection,
                    "SELECT COALESCE(MAX(seq), 0) + 1 FROM unit_ng_events WHERE unit_id = @unitId;",
                    ("@unitId", unitId));

                InsertNgEvent(connection, eventId, unitId, seq, unit.Attempts, disposition,
                    unit.LabelId ?? cmd.LabelId, cmd);

                var changed = Sql.ExecuteCount(connection,
                    "UPDATE units SET status = @status, stage_code = @stage, next_stage_code = @nextStage, " +
                    "first_ng_at_utc = COALESCE(first_ng_at_utc, @now), last_event_at_utc = @now, updated_at_utc = @now " +
                    "WHERE id = @id AND status IN ('IN_PROGRESS', 'REWORK_RETEST', 'READY_PAIRING');",
                    ("@status", newStatus), ("@stage", cmd.StageCode), ("@nextStage", nextStageAfterNg),
                    ("@now", cmd.NowUtc), ("@id", unitId));
                if (changed != 1)
                {
                    throw FoundationErrors.Conflict("STATE_CHANGED",
                        "Status unit berubah saat transaksi berjalan; pindai ulang sekali lagi.");
                }
            }

            SealKey(connection, cmd.Key, unitId, eventId);
            transaction.Commit();
            return new NgWriteOutcome { UnitId = unitId, RecordId = eventId };
        }
        catch (DbException exception) when (IsKeyCollision(exception))
        {
            SafeRollback(transaction);
            return Replay(connection, cmd);
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    private static int FindStageIndex(IReadOnlyList<string> orderedStageCodes, string? stageCode)
    {
        if (string.IsNullOrWhiteSpace(stageCode)) return -1;
        for (var i = 0; i < orderedStageCodes.Count; i++)
        {
            if (string.Equals(orderedStageCodes[i], stageCode, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    /// <summary>
    /// Rework selesai: satu percobaan ditambahkan, unit kembali ke Uji ulang. Percobaan
    /// yang sudah habis (batas tiga) ditolak — unit tetap Tahan QC.
    /// </summary>
    public NgWriteOutcome RecordRework(NgWriteCommand cmd)
    {
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        try
        {
            InsertKey(connection, cmd);

            var unit = ResolveUnitCore(connection, cmd.UnitRef)
                ?? throw FoundationErrors.Conflict("UNIT_UNKNOWN",
                    $"Unit {cmd.UnitRef} tidak ditemukan.");

            if (string.Equals(unit.Status, UnitStatus.OkFinal, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("UNIT_FINISHED",
                    "Unit ini sudah lulus OK akhir; tidak ada rework yang perlu dicatat.");
            }

            if (string.Equals(unit.Status, UnitStatus.QcHold, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("QC_HOLD",
                    "Unit ini dalam Tahan QC; percobaan rework sudah habis.");
            }

            if (string.Equals(unit.Status, UnitStatus.Retest, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("REWORK_ALREADY",
                    "Perbaikan unit ini sudah tercatat dan menunggu scan OK.");
            }

            if (!NgAttemptRules.CanRecordRework(unit.Attempts, cmd.MaxAttempts))
            {
                throw FoundationErrors.Conflict("QC_HOLD",
                    $"Percobaan rework sudah {unit.Attempts} dari batas {cmd.MaxAttempts}; unit menunggu disposisi QC.");
            }

            var lastNg = LastNgEventCore(connection, unit.Id)
                ?? throw FoundationErrors.Conflict("NG_EVENT_MISSING",
                    "Unit ini belum memiliki kejadian NG; catat NG terlebih dahulu.");

            var attemptNo = unit.Attempts + 1;
            var reworkId = NewId();
            Sql.Execute(connection,
                "INSERT INTO unit_rework_events (id, unit_id, attempt_no, ng_event_id, action, " +
                "actor_account_id, actor_name, shift_code, line_code, session_id, note, performed_at_utc) " +
                "VALUES (@id, @unitId, @attempt, @ngEventId, @action, @accountId, @actor, @shift, @line, " +
                "@session, @note, @now);",
                ("@id", reworkId), ("@unitId", unit.Id), ("@attempt", attemptNo),
                ("@ngEventId", lastNg.Id), ("@action", cmd.ReworkAction),
                ("@accountId", cmd.ActorAccountId), ("@actor", cmd.ActorName),
                ("@shift", cmd.ShiftCode), ("@line", cmd.LineCode), ("@session", cmd.SessionId),
                ("@note", cmd.Note), ("@now", cmd.NowUtc));

            var changed = Sql.ExecuteCount(connection,
                "UPDATE units SET attempts = @attempt, status = 'REWORK_RETEST', " +
                "next_stage_code = COALESCE(NULLIF(stage_code, ''), next_stage_code), " +
                "last_event_at_utc = @now, updated_at_utc = @now " +
                "WHERE id = @id AND status = 'NG_QUARANTINE' AND attempts = @current;",
                ("@attempt", attemptNo), ("@now", cmd.NowUtc), ("@id", unit.Id),
                ("@current", unit.Attempts));
            if (changed != 1)
            {
                throw FoundationErrors.Conflict("STATE_CHANGED",
                    "Status unit berubah saat transaksi berjalan; pindai ulang sekali lagi.");
            }

            SealKey(connection, cmd.Key, unit.Id, reworkId);
            transaction.Commit();
            return new NgWriteOutcome { UnitId = unit.Id, RecordId = reworkId };
        }
        catch (DbException exception) when (IsKeyCollision(exception))
        {
            SafeRollback(transaction);
            return Replay(connection, cmd);
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    /// <summary>
    /// Scan OK biasa: serial baru, belum dikenal sebagai unit NG dan belum pernah OK.
    /// Unit langsung tercatat OK akhir tanpa label karantina.
    /// </summary>
    public NgWriteOutcome RecordOkSerial(NgWriteCommand cmd)
    {
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        try
        {
            InsertKey(connection, cmd);

            var serial = cmd.Serial ?? string.Empty;
            var existing = FindUnitBySerialCore(connection, serial);
            if (existing is not null)
            {
                if (string.Equals(existing.Status, UnitStatus.OkFinal, StringComparison.Ordinal))
                {
                    throw FoundationErrors.Conflict("SERIAL_FINISHED",
                        $"Serial {serial} sudah lulus OK akhir; tidak dapat dipindai ulang.");
                }

                throw FoundationErrors.Conflict("SERIAL_NG_UNIT",
                    $"Serial {serial} sudah tercatat sebagai unit NG; selesaikan lewat mode rework.");
            }

            if (FindOkScanBySerialCore(connection, serial) is not null)
            {
                throw FoundationErrors.Conflict("SERIAL_FINISHED",
                    $"Serial {serial} sudah pernah tercatat OK akhir.");
            }

            EnforceSequentialOkCore(connection, cmd, serial);

            var unitId = NewId();
            var okId = NewId();
            Sql.Execute(connection,
                "INSERT INTO units (id, serial, label_id, status, attempts, family_code, sku_code, stage_code, " +
                "target_wo_id, target_wo_number, target_client, target_session_id, " +
                "first_ng_at_utc, last_event_at_utc, ok_at_utc, ok_actor_name, created_at_utc, updated_at_utc) " +
                "VALUES (@id, @serial, NULL, 'OK_FINAL', 0, @family, @sku, '', " +
                "@woId, @woNumber, @client, @session, NULL, @now, @now, @actor, @now, @now);",
                ("@id", unitId), ("@serial", serial), ("@family", cmd.FamilyCode), ("@sku", cmd.SkuCode),
                ("@woId", cmd.WorkOrderId), ("@woNumber", cmd.WorkOrderNumber),
                ("@client", cmd.WorkOrderClient), ("@session", cmd.SessionId),
                ("@now", cmd.NowUtc), ("@actor", cmd.ActorName));

            Sql.Execute(connection,
                "INSERT INTO unit_ok_scans (id, unit_id, serial, label_id, mode, wo_target_id, wo_target_number, " +
                "client, actor_account_id, actor_name, shift_code, line_code, sku_code, session_id, occurred_at_utc) " +
                "VALUES (@id, @unitId, @serial, NULL, @mode, @woId, @woNumber, @client, @accountId, @actor, " +
                "@shift, @line, @sku, @session, @now);",
                ("@id", okId), ("@unitId", unitId), ("@serial", serial),
                ("@mode", OkScanMode.SerialOnly), ("@woId", cmd.WorkOrderId),
                ("@woNumber", cmd.WorkOrderNumber), ("@client", cmd.WorkOrderClient),
                ("@accountId", cmd.ActorAccountId), ("@actor", cmd.ActorName),
                ("@shift", cmd.ShiftCode), ("@line", cmd.LineCode), ("@sku", cmd.SkuCode),
                ("@session", cmd.SessionId), ("@now", cmd.NowUtc));

            SealKey(connection, cmd.Key, unitId, okId);
            transaction.Commit();
            return new NgWriteOutcome { UnitId = unitId, RecordId = okId };
        }
        catch (DbException exception) when (IsKeyCollision(exception))
        {
            SafeRollback(transaction);
            return Replay(connection, cmd);
        }
        catch (DbException exception) when (IsSerialCollision(exception))
        {
            SafeRollback(transaction);
            throw FoundationErrors.Conflict("SERIAL_FINISHED",
                $"Serial {cmd.Serial} baru saja tercatat pada transaksi lain.");
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    /// <summary>
    /// Pairing ID Internal + Serial Number PLN pada tahap akhir setelah lulus seluruh station.
    /// Hasil Repair diizinkan masuk ke WO yang sama maupun WO berbeda.
    /// </summary>
    public NgWriteOutcome RecordOkPairing(NgWriteCommand cmd)
    {
        using var connection = _db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        try
        {
            InsertKey(connection, cmd);

            if (cmd.LabelId.Length == 0)
            {
                throw FoundationErrors.Conflict("LABEL_REQUIRED",
                    "Pairing akhir wajib memindai QR ID Internal dan Serial Number PLN.");
            }

            var labelStatus = Sql.ScalarText(connection,
                "SELECT status FROM ng_labels WHERE id = @id AND namespace IN ('INT', 'NG');", ("@id", cmd.LabelId));
            if (labelStatus is null)
            {
                throw FoundationErrors.Conflict("LABEL_UNKNOWN",
                    $"ID Internal {cmd.LabelId} belum pernah diterbitkan.");
            }

            if (string.Equals(labelStatus, LabelStatus.Void, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("LABEL_VOID", $"ID Internal {cmd.LabelId} sudah dibatalkan.");
            }

            var unit = FindUnitByLabelCore(connection, cmd.LabelId)
                ?? throw FoundationErrors.Conflict("LABEL_UNBOUND",
                    $"ID Internal {cmd.LabelId} belum pernah dipindai di station inspeksi.");

            if (!string.IsNullOrWhiteSpace(unit.SkuCode) &&
                !string.Equals(unit.SkuCode, cmd.SkuCode, StringComparison.OrdinalIgnoreCase))
            {
                throw FoundationErrors.Conflict("SKU_MISMATCH",
                    $"Unit {unit.LabelPayload ?? cmd.LabelId} tercatat untuk SKU {unit.SkuCode}, bukan {cmd.SkuCode}.");
            }

            switch (unit.Status)
            {
                case UnitStatus.OkFinal:
                    throw FoundationErrors.Conflict("UNIT_FINISHED",
                        "Unit ini sudah lulus Pairing ID & SN; tidak dapat dipindai ulang.");
                case UnitStatus.QcHold:
                    throw FoundationErrors.Conflict("QC_HOLD",
                        "Unit ini dalam status Tahan QC; Pairing menunggu disposisi QC.");
                case UnitStatus.Quarantine:
                    throw FoundationErrors.Conflict("OK_NOT_READY",
                        $"Unit masih menunggu Repair (NG di {unit.StageCode}); selesaikan Repair dan uji ulang station dulu.");
                case UnitStatus.InProgress:
                case UnitStatus.Retest:
                    throw FoundationErrors.Conflict("OK_NOT_READY",
                        $"Unit belum menyelesaikan semua station inspeksi (menunggu station {unit.NextStageCode ?? "berikutnya"}).");
                case var s when !string.Equals(s, UnitStatus.ReadyPairing, StringComparison.Ordinal):
                    throw FoundationErrors.Conflict("OK_NOT_READY",
                        "Unit belum siap Pairing ID Internal & SN PLN.");
            }

            if (unit.Serial is not null)
            {
                throw FoundationErrors.Conflict("UNIT_FINISHED",
                    $"Unit ini sudah memiliki serial {unit.Serial}.");
            }

            var serial = cmd.Serial ?? string.Empty;
            var other = FindUnitBySerialCore(connection, serial);
            if (other is not null && !string.Equals(other.Id, unit.Id, StringComparison.Ordinal))
            {
                throw FoundationErrors.Conflict("SERIAL_BOUND_OTHER",
                    $"Serial {serial} sudah terikat ke unit lain.");
            }

            if (FindOkScanBySerialCore(connection, serial) is not null)
            {
                throw FoundationErrors.Conflict("SERIAL_FINISHED",
                    $"Serial {serial} sudah pernah tercatat OK akhir.");
            }

            EnforceSequentialOkCore(connection, cmd, serial);

            var changed = Sql.ExecuteCount(connection,
                "UPDATE units SET serial = @serial, status = 'OK_FINAL', next_stage_code = NULL, target_wo_id = @woId, " +
                "target_wo_number = @woNumber, target_client = @client, target_session_id = @session, " +
                "ok_at_utc = @now, ok_actor_name = @actor, last_event_at_utc = @now, updated_at_utc = @now " +
                "WHERE id = @id AND status = 'READY_PAIRING' AND serial IS NULL;",
                ("@serial", serial), ("@woId", cmd.WorkOrderId), ("@woNumber", cmd.WorkOrderNumber),
                ("@client", cmd.WorkOrderClient), ("@session", cmd.SessionId), ("@now", cmd.NowUtc),
                ("@actor", cmd.ActorName), ("@id", unit.Id));
            if (changed != 1)
            {
                throw FoundationErrors.Conflict("STATE_CHANGED",
                    "Status unit berubah saat transaksi berjalan; pindai ulang sekali lagi.");
            }

            Sql.Execute(connection,
                "UPDATE ng_labels SET bound_serial = @serial WHERE id = @labelId;",
                ("@serial", serial), ("@labelId", cmd.LabelId));

            var okId = NewId();
            var mode = unit.Attempts > 0 ? OkScanMode.RepairPair : OkScanMode.InternalPair;
            Sql.Execute(connection,
                "INSERT INTO unit_ok_scans (id, unit_id, serial, label_id, mode, wo_target_id, wo_target_number, " +
                "client, actor_account_id, actor_name, shift_code, line_code, sku_code, session_id, occurred_at_utc) " +
                "VALUES (@id, @unitId, @serial, @labelId, @mode, @woId, @woNumber, @client, @accountId, @actor, " +
                "@shift, @line, @sku, @session, @now);",
                ("@id", okId), ("@unitId", unit.Id), ("@serial", serial), ("@labelId", cmd.LabelId),
                ("@mode", mode), ("@woId", cmd.WorkOrderId),
                ("@woNumber", cmd.WorkOrderNumber), ("@client", cmd.WorkOrderClient),
                ("@accountId", cmd.ActorAccountId), ("@actor", cmd.ActorName),
                ("@shift", cmd.ShiftCode), ("@line", cmd.LineCode), ("@sku", cmd.SkuCode),
                ("@session", cmd.SessionId), ("@now", cmd.NowUtc));

            SealKey(connection, cmd.Key, unit.Id, okId);
            transaction.Commit();
            return new NgWriteOutcome { UnitId = unit.Id, RecordId = okId };
        }
        catch (DbException exception) when (IsKeyCollision(exception))
        {
            SafeRollback(transaction);
            return Replay(connection, cmd);
        }
        catch (DbException exception) when (IsSerialCollision(exception))
        {
            SafeRollback(transaction);
            throw FoundationErrors.Conflict("SERIAL_BOUND_OTHER",
                $"Serial {cmd.Serial} baru saja terikat ke unit lain.");
        }
        catch
        {
            SafeRollback(transaction);
            throw;
        }
    }

    // -----------------------------------------------------------------------
    // Internal
    // -----------------------------------------------------------------------

    private static void InsertNgEvent(
        DbConnection connection, string eventId, string unitId, int seq, int attemptNo,
        string disposition, string labelId, NgWriteCommand cmd)
    {
        Sql.Execute(connection,
            "INSERT INTO unit_ng_events (id, unit_id, seq, label_id, stage_id, stage_code, stage_name, " +
            "defect_id, defect_group, defect_name, attempt_no, disposition, wo_origin_id, wo_origin_number, " +
            "actor_account_id, actor_name, shift_code, line_code, sku_code, family_code, session_id, note, " +
            "occurred_at_utc) " +
            "VALUES (@id, @unitId, @seq, @labelId, @stageId, @stageCode, @stageName, " +
            "@defectId, @defectGroup, @defectName, @attempt, @disposition, @woId, @woNumber, " +
            "@accountId, @actor, @shift, @line, @sku, @family, @session, @note, @now);",
            ("@id", eventId), ("@unitId", unitId), ("@seq", seq), ("@labelId", labelId),
            ("@stageId", cmd.StageId), ("@stageCode", cmd.StageCode), ("@stageName", cmd.StageName),
            ("@defectId", cmd.DefectId), ("@defectGroup", cmd.DefectGroup), ("@defectName", cmd.DefectName),
            ("@attempt", attemptNo), ("@disposition", disposition),
            ("@woId", cmd.WorkOrderId), ("@woNumber", cmd.WorkOrderNumber),
            ("@accountId", cmd.ActorAccountId), ("@actor", cmd.ActorName),
            ("@shift", cmd.ShiftCode), ("@line", cmd.LineCode), ("@sku", cmd.SkuCode),
            ("@family", cmd.FamilyCode), ("@session", cmd.SessionId), ("@note", cmd.Note),
            ("@now", cmd.NowUtc));
    }

    /// <summary>Kunci ditulis paling awal supaya duplikat paralel gagal sebelum menyentuh stok.</summary>
    private static void InsertKey(DbConnection connection, NgWriteCommand cmd)
    {
        Sql.Execute(connection,
            "INSERT INTO scan_request_keys (key, operation, request_hash, unit_id, result_ref, created_at_utc) " +
            "VALUES (@key, @op, @hash, NULL, NULL, @now);",
            ("@key", cmd.Key), ("@op", cmd.Operation), ("@hash", cmd.Hash), ("@now", cmd.NowUtc));
    }

    private static void SealKey(DbConnection connection, string key, string unitId, string resultRef)
    {
        Sql.Execute(connection,
            "UPDATE scan_request_keys SET unit_id = @unitId, result_ref = @ref WHERE key = @key;",
            ("@unitId", unitId), ("@ref", resultRef), ("@key", key));
    }

    private static ScanRequestKeyRecord? FindKeyCore(DbConnection connection, string key) =>
        Sql.ReadOne(connection,
            "SELECT key, operation, request_hash, unit_id, result_ref, created_at_utc " +
            "FROM scan_request_keys WHERE key = @key;",
            (reader) => new ScanRequestKeyRecord
            {
                Key = Sql.Text(reader, "key"),
                Operation = Sql.Text(reader, "operation"),
                RequestHash = Sql.Text(reader, "request_hash"),
                UnitId = Sql.NullableText(reader, "unit_id"),
                ResultRef = Sql.NullableText(reader, "result_ref"),
                CreatedAtUtc = Sql.Text(reader, "created_at_utc"),
            },
            ("@key", key));

    /// <summary>Tabrakan kunci = permintaan yang sama sedang/sudah diproses; hasilnya diputar ulang.</summary>
    private static NgWriteOutcome Replay(DbConnection connection, NgWriteCommand cmd)
    {
        var row = FindKeyCore(connection, cmd.Key)
            ?? throw FoundationErrors.Conflict("DB_BUSY",
                "Permintaan tidak dapat disimpan karena transaksi lain berjalan; ulangi sekali lagi.");

        if (!string.Equals(row.Operation, cmd.Operation, StringComparison.Ordinal) ||
            !string.Equals(row.RequestHash, cmd.Hash, StringComparison.Ordinal))
        {
            throw FoundationErrors.Conflict("IDEMPOTENCY_CONFLICT",
                "Kunci idempotensi ini sudah dipakai untuk permintaan yang berbeda.");
        }

        return new NgWriteOutcome
        {
            Reused = true,
            UnitId = row.UnitId ?? string.Empty,
            RecordId = row.ResultRef ?? string.Empty,
        };
    }

    private static UnitRecord? ResolveUnitCore(DbConnection connection, string reference)
    {
        var text = (reference ?? string.Empty).Trim();
        if (text.Length == 0) return null;
        var labelId = NgLabelRules.NormalizeLabelId(text) ?? text;
        return Sql.ReadOne(connection,
            $"{UnitSelect} WHERE u.id = @ref OR u.label_id = @labelId " +
            "OR (u.serial IS NOT NULL AND lower(u.serial) = lower(@ref)) LIMIT 1;",
            MapUnit, ("@ref", text), ("@labelId", labelId));
    }

    private static UnitRecord? FindUnitByLabelCore(DbConnection connection, string labelId) =>
        string.IsNullOrWhiteSpace(labelId)
            ? null
            : Sql.ReadOne(connection, $"{UnitSelect} WHERE u.label_id = @labelId;", MapUnit,
                ("@labelId", labelId));

    private static UnitRecord? FindUnitBySerialCore(DbConnection connection, string serial) =>
        string.IsNullOrWhiteSpace(serial)
            ? null
            : Sql.ReadOne(connection, $"{UnitSelect} WHERE lower(u.serial) = lower(@serial);", MapUnit,
                ("@serial", serial));

    private static NgEventRecord? LastNgEventCore(DbConnection connection, string unitId) =>
        Sql.ReadOne(connection, $"{NgEventSelect} WHERE unit_id = @unitId ORDER BY seq DESC LIMIT 1;",
            MapNgEvent, ("@unitId", unitId));

    private static List<NgEventRecord> NgEventsCore(DbConnection connection, string unitId) =>
        Sql.ReadList(connection, $"{NgEventSelect} WHERE unit_id = @unitId ORDER BY seq;",
            MapNgEvent, ("@unitId", unitId));

    private static List<ReworkEventRecord> ReworkEventsCore(DbConnection connection, string unitId) =>
        Sql.ReadList(connection, $"{ReworkSelect} WHERE unit_id = @unitId ORDER BY attempt_no;",
            MapRework, ("@unitId", unitId));

    private static OkScanRecord? FindOkScanCore(DbConnection connection, string unitId) =>
        Sql.ReadOne(connection, $"{OkSelect} WHERE unit_id = @unitId;", MapOk, ("@unitId", unitId));

    private static OkScanRecord? FindOkScanBySerialCore(DbConnection connection, string serial) =>
        string.IsNullOrWhiteSpace(serial)
            ? null
            : Sql.ReadOne(connection, $"{OkSelect} WHERE lower(serial) = lower(@serial);", MapOk,
                ("@serial", serial));

    private static string? LikeTerm(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        var escaped = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return $"%{escaped}%";
    }

    private static bool IsKeyCollision(DbException exception) =>
        Sql.UniqueViolation(exception, "scan_request_keys_pkey");

    private static bool IsSerialCollision(DbException exception) =>
        Sql.UniqueViolation(exception, "ux_units_serial") ||
        Sql.UniqueViolation(exception, "ux_ok_scans_serial");

    private static void SafeRollback(DbTransaction transaction)
    {
        try
        {
            transaction.Rollback();
        }
        catch (InvalidOperationException)
        {
            // Transaksi sudah diselesaikan (auto-rollback).
        }
        catch (DbException)
        {
            // Koneksi sudah ditutup; rollback tidak dapat dilakukan lagi.
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static UnitRecord MapUnit(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        Serial = Sql.NullableText(reader, "serial"),
        LabelId = Sql.NullableText(reader, "label_id"),
        LabelPayload = Sql.NullableText(reader, "label_payload"),
        Status = Sql.Text(reader, "status"),
        Attempts = Sql.Int(reader, "attempts"),
        FamilyCode = Sql.Text(reader, "family_code"),
        SkuCode = Sql.Text(reader, "sku_code"),
        StageCode = Sql.Text(reader, "stage_code"),
        NextStageCode = Sql.NullableText(reader, "next_stage_code"),
        OriginWorkOrderId = Sql.NullableText(reader, "origin_wo_id"),
        OriginWorkOrderNumber = Sql.NullableText(reader, "origin_wo_number"),
        OriginClient = Sql.NullableText(reader, "origin_client"),
        OriginSessionId = Sql.NullableText(reader, "origin_session_id"),
        TargetWorkOrderId = Sql.NullableText(reader, "target_wo_id"),
        TargetWorkOrderNumber = Sql.NullableText(reader, "target_wo_number"),
        TargetClient = Sql.NullableText(reader, "target_client"),
        TargetSessionId = Sql.NullableText(reader, "target_session_id"),
        FirstNgAtUtc = Sql.NullableText(reader, "first_ng_at_utc") ?? string.Empty,
        LastEventAtUtc = Sql.Text(reader, "last_event_at_utc"),
        OkAtUtc = Sql.NullableText(reader, "ok_at_utc"),
        OkActorName = Sql.NullableText(reader, "ok_actor_name"),
        CreatedAtUtc = Sql.Text(reader, "created_at_utc"),
        UpdatedAtUtc = Sql.Text(reader, "updated_at_utc"),
    };

    private static NgEventRecord MapNgEvent(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        UnitId = Sql.Text(reader, "unit_id"),
        Seq = Sql.Int(reader, "seq"),
        LabelId = Sql.Text(reader, "label_id"),
        StageId = Sql.Text(reader, "stage_id"),
        StageCode = Sql.Text(reader, "stage_code"),
        StageName = Sql.Text(reader, "stage_name"),
        DefectId = Sql.Text(reader, "defect_id"),
        DefectGroup = Sql.Text(reader, "defect_group"),
        DefectName = Sql.Text(reader, "defect_name"),
        AttemptNo = Sql.Int(reader, "attempt_no"),
        Disposition = Sql.Text(reader, "disposition"),
        WorkOrderOriginId = Sql.NullableText(reader, "wo_origin_id"),
        WorkOrderOriginNumber = Sql.NullableText(reader, "wo_origin_number"),
        ActorAccountId = Sql.Text(reader, "actor_account_id"),
        ActorName = Sql.Text(reader, "actor_name"),
        ShiftCode = Sql.Text(reader, "shift_code"),
        LineCode = Sql.Text(reader, "line_code"),
        SkuCode = Sql.Text(reader, "sku_code"),
        FamilyCode = Sql.Text(reader, "family_code"),
        SessionId = Sql.Text(reader, "session_id"),
        Note = Sql.Text(reader, "note"),
        OccurredAtUtc = Sql.Text(reader, "occurred_at_utc"),
    };

    private static ReworkEventRecord MapRework(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        UnitId = Sql.Text(reader, "unit_id"),
        AttemptNo = Sql.Int(reader, "attempt_no"),
        NgEventId = Sql.Text(reader, "ng_event_id"),
        Action = Sql.Text(reader, "action"),
        ActorAccountId = Sql.Text(reader, "actor_account_id"),
        ActorName = Sql.Text(reader, "actor_name"),
        ShiftCode = Sql.Text(reader, "shift_code"),
        LineCode = Sql.Text(reader, "line_code"),
        SessionId = Sql.Text(reader, "session_id"),
        Note = Sql.Text(reader, "note"),
        PerformedAtUtc = Sql.Text(reader, "performed_at_utc"),
    };

    private static OkScanRecord MapOk(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        UnitId = Sql.Text(reader, "unit_id"),
        Serial = Sql.Text(reader, "serial"),
        LabelId = Sql.NullableText(reader, "label_id"),
        Mode = Sql.Text(reader, "mode"),
        WorkOrderTargetId = Sql.NullableText(reader, "wo_target_id"),
        WorkOrderTargetNumber = Sql.NullableText(reader, "wo_target_number"),
        Client = Sql.NullableText(reader, "client"),
        ActorAccountId = Sql.Text(reader, "actor_account_id"),
        ActorName = Sql.Text(reader, "actor_name"),
        ShiftCode = Sql.Text(reader, "shift_code"),
        LineCode = Sql.Text(reader, "line_code"),
        SkuCode = Sql.Text(reader, "sku_code"),
        SessionId = Sql.Text(reader, "session_id"),
        OccurredAtUtc = Sql.Text(reader, "occurred_at_utc"),
    };

    private static StationScanRecord MapStationScan(DbDataReader reader) => new()
    {
        Id = Sql.Text(reader, "id"),
        UnitId = Sql.Text(reader, "unit_id"),
        Seq = Sql.Int(reader, "seq"),
        LabelId = Sql.Text(reader, "label_id"),
        StageId = Sql.Text(reader, "stage_id"),
        StageCode = Sql.Text(reader, "stage_code"),
        StageName = Sql.Text(reader, "stage_name"),
        StageSeq = Sql.Int(reader, "stage_seq"),
        AttemptNo = Sql.Int(reader, "attempt_no"),
        WorkOrderId = Sql.NullableText(reader, "wo_id"),
        WorkOrderNumber = Sql.NullableText(reader, "wo_number"),
        ActorAccountId = Sql.Text(reader, "actor_account_id"),
        ActorName = Sql.Text(reader, "actor_name"),
        ShiftCode = Sql.Text(reader, "shift_code"),
        LineCode = Sql.Text(reader, "line_code"),
        SkuCode = Sql.Text(reader, "sku_code"),
        FamilyCode = Sql.Text(reader, "family_code"),
        SessionId = Sql.Text(reader, "session_id"),
        Note = Sql.Text(reader, "note"),
        OccurredAtUtc = Sql.Text(reader, "occurred_at_utc"),
    };

    private static void EnforceSequentialOkCore(DbConnection connection, NgWriteCommand cmd, string serial)
    {
        if (string.IsNullOrWhiteSpace(cmd.WorkOrderId))
        {
            return;
        }

        var wo = Sql.ReadOne(connection,
            "SELECT serial_prefix, start_seq, seq_digits, target_qty FROM work_orders WHERE id = @woId;",
            (reader) => new
            {
                Prefix = Sql.Text(reader, "serial_prefix"),
                StartSeq = reader.GetInt64(reader.GetOrdinal("start_seq")),
                SeqDigits = Sql.Int(reader, "seq_digits"),
                TargetQty = Sql.Int(reader, "target_qty"),
            },
            ("@woId", cmd.WorkOrderId));
        if (wo is null)
        {
            return;
        }

        var okCount = checked((int)Sql.ScalarLong(connection,
            "SELECT COUNT(*) FROM units WHERE target_wo_id = @woId AND status = 'OK_FINAL';",
            ("@woId", cmd.WorkOrderId)));
        if (wo.TargetQty > 0 && okCount >= wo.TargetQty)
        {
            throw FoundationErrors.Conflict("WO_TARGET_REACHED",
                $"Target WO {cmd.WorkOrderNumber} ({wo.TargetQty} pcs) sudah terpenuhi.");
        }

        if (wo.StartSeq <= 0)
        {
            return;
        }

        var expectedSeq = wo.StartSeq + okCount;
        if (string.IsNullOrWhiteSpace(wo.Prefix))
        {
            if (!SerialSequenceRules.TryExtractPrefixForSeq(serial, expectedSeq, wo.SeqDigits,
                    out var derivedPrefix, out var expectedSuffix))
            {
                throw FoundationErrors.Conflict("SEQ_OUT_OF_ORDER",
                    $"Scan OK Akhir pertama pada WO {cmd.WorkOrderNumber} wajib berakhiran running number {expectedSuffix} (diterima: {serial}).");
            }

            var snPattern = cmd.SnPattern?.Trim() ?? string.Empty;
            if (snPattern.Length > 0 && wo.TargetQty > 1)
            {
                var lastSn = SerialSequenceRules.FormatSerial(derivedPrefix, wo.StartSeq + wo.TargetQty - 1, wo.SeqDigits);
                if (!System.Text.RegularExpressions.Regex.IsMatch(lastSn, $@"\A(?:{snPattern})\z"))
                {
                    throw FoundationErrors.BadRequest("WO_SERIAL_PATTERN",
                        $"Serial terakhir WO ({lastSn}) dengan prefix {derivedPrefix} tidak sesuai pola SN aktif ({snPattern}).");
                }
            }

            Sql.Execute(connection,
                "UPDATE work_orders SET serial_prefix = @prefix WHERE id = @woId AND serial_prefix = '';",
                ("@prefix", derivedPrefix), ("@woId", cmd.WorkOrderId));
            return;
        }

        var expectedSerial = SerialSequenceRules.FormatSerial(wo.Prefix, expectedSeq, wo.SeqDigits);
        if (!string.Equals(serial, expectedSerial, StringComparison.Ordinal))
        {
            throw FoundationErrors.Conflict("SEQ_OUT_OF_ORDER",
                $"Scan OK Akhir harus urut tanpa lompat. Serial berikutnya untuk WO {cmd.WorkOrderNumber}: {expectedSerial} (diterima: {serial}).");
        }
    }

    public (string? NextNgLabel, string? NextOkSerial, int WoOkCount, int WoTargetQty) GetSequentialHints(string? activeWoId)
    {
        using var connection = _db.OpenConnection();
        var nextNg = string.IsNullOrWhiteSpace(activeWoId)
            ? Sql.ScalarText(connection,
                "SELECT payload FROM ng_labels WHERE namespace = 'INT' AND status = 'AVAILABLE' ORDER BY seq ASC LIMIT 1;")
            : Sql.ScalarText(connection,
                "SELECT l.payload FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id " +
                "WHERE l.namespace = 'INT' AND l.status = 'AVAILABLE' AND b.work_order_id = @woId " +
                "ORDER BY l.seq ASC LIMIT 1;", ("@woId", activeWoId))
              ?? Sql.ScalarText(connection,
                "SELECT payload FROM ng_labels WHERE namespace = 'INT' AND status = 'AVAILABLE' ORDER BY seq ASC LIMIT 1;");

        string? nextOk = null;
        var okCount = 0;
        var targetQty = 0;
        if (!string.IsNullOrWhiteSpace(activeWoId))
        {
            var wo = Sql.ReadOne(connection,
                "SELECT serial_prefix, start_seq, seq_digits, target_qty FROM work_orders WHERE id = @woId;",
                (reader) => new
                {
                    Prefix = Sql.Text(reader, "serial_prefix"),
                    StartSeq = reader.GetInt64(reader.GetOrdinal("start_seq")),
                    SeqDigits = Sql.Int(reader, "seq_digits"),
                    TargetQty = Sql.Int(reader, "target_qty"),
                },
                ("@woId", activeWoId));
            targetQty = wo?.TargetQty ?? 0;
            okCount = checked((int)Sql.ScalarLong(connection,
                "SELECT COUNT(*) FROM units WHERE target_wo_id = @woId AND status = 'OK_FINAL';",
                ("@woId", activeWoId)));
            if (wo is not null && wo.StartSeq > 0 && okCount < targetQty)
            {
                nextOk = !string.IsNullOrWhiteSpace(wo.Prefix)
                    ? SerialSequenceRules.FormatSerial(wo.Prefix, wo.StartSeq + okCount, wo.SeqDigits)
                    : $"*{SerialSequenceRules.FormatSeq(wo.StartSeq + okCount, wo.SeqDigits)}";
            }
        }

        return (nextNg, nextOk, okCount, targetQty);
    }
}
