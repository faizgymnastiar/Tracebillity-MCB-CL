using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

/// <summary>
/// Alur karantina NG → rework → OK akhir (Fase 3). Service menegakkan aturan bisnis
/// (jenis QR, pos/defect, WO asal vs tujuan, batas percobaan) dan menyerahkan invariant
/// transisi ke <see cref="NgWorkflowStore"/> yang berjalan satu transaksi per operasi.
/// </summary>
public sealed class NgWorkflowService : INgWorkflowService
{
    private const string OperationStationOk = "STATION_OK";
    private const string OperationNgFirst = "NG_FIRST";
    private const string OperationNgRepeat = "NG_REPEAT";
    private const string OperationRework = "REWORK";
    private const string OperationOkSerial = "OK_SERIAL";
    private const string OperationOkRework = "OK_REWORK";

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    private readonly NgWorkflowStore _store;
    private readonly LabelStore _labels;
    private readonly MasterCatalogStore _catalog;
    private readonly IConfigService _config;
    private readonly TraceDbOptions _options;

    public NgWorkflowService(NgWorkflowStore store, LabelStore labels, MasterCatalogStore catalog,
        IConfigService config, TraceDbOptions options)
    {
        _store = store;
        _labels = labels;
        _catalog = catalog;
        _config = config;
        _options = options;
    }

    private int MaxAttempts => NgAttemptRules.NormalizeMaxAttempts(_options.NgMaxAttempts);

    // -----------------------------------------------------------------------
    // Ringkasan layar
    // -----------------------------------------------------------------------

    public NgWorkspaceSummaryDto GetSummary(CallerPrincipal caller, string? stationCode = null)
    {
        if (!caller.HasAnyStationPermission()
            && !caller.CanRecordNg()
            && !caller.CanRecordRepair()
            && !caller.Has(PermissionCatalog.ScanUnit)
            && !caller.Has(PermissionCatalog.HistoryRead))
        {
            throw FoundationErrors.Forbidden(PermissionCatalog.ScanUnit);
        }

        Wib.TryWibDayRangeUtc(Wib.IsoDate(), out var dayStart, out var dayEnd);
        var fromUtc = dayStart.ToString("O", CultureInfo.InvariantCulture);
        var toUtc = dayEnd.ToString("O", CultureInfo.InvariantCulture);
        var normalizedStation = string.IsNullOrWhiteSpace(stationCode) ? null : stationCode.Trim().ToUpperInvariant();
        var counts = _store.Counts(fromUtc, toUtc, normalizedStation, caller.Production?.SkuCode);
        var hints = _store.GetSequentialHints(caller.Production?.ActiveWorkOrderId);

        var orderedStages = ActiveStages(caller.Production?.FamilyCode);
        var isFirstStage = normalizedStation is not null
            && orderedStages.Count > 0
            && string.Equals(orderedStages[0].Code, normalizedStation, StringComparison.OrdinalIgnoreCase);

        var stationWaiting = normalizedStation is null
            ? new List<NgUnitDto>()
            : _store.StationWaitingUnits(normalizedStation, caller.Production?.SkuCode, isFirstStage, 50)
                .Select(ToUnitDto)
                .ToList();
        var recentStationScans = normalizedStation is null
            ? new List<RecentStationScanDto>()
            : _store.RecentStationActivity(normalizedStation, fromUtc, toUtc, 25);

        return new NgWorkspaceSummaryDto
        {
            Counts = new NgWorkspaceCountsDto
            {
                InProgress = counts.InProgress,
                ReadyPairing = counts.ReadyPairing,
                StationWaiting = counts.StationWaiting,
                StationOkToday = counts.StationOkToday,
                StationNgToday = counts.StationNgToday,
                Quarantine = counts.Quarantine,
                Retest = counts.Retest,
                QcHold = counts.QcHold,
                OkFinalToday = counts.OkFinalToday,
                NgEventsToday = counts.NgEventsToday,
                ReworkToday = counts.ReworkToday,
            },
            MaxAttempts = MaxAttempts,
            Permissions = caller.Permissions.ToList(),
            ReadyPairing = _store.UnitsByStatus(UnitStatus.ReadyPairing, 50).Select(ToUnitDto).ToList(),
            StationWaiting = stationWaiting,
            RecentStationScans = recentStationScans,
            Quarantine = _store.UnitsByStatus(UnitStatus.Quarantine, 50).Select(ToUnitDto).ToList(),
            Retest = _store.UnitsByStatus(UnitStatus.Retest, 50).Select(ToUnitDto).ToList(),
            QcHold = _store.UnitsByStatus(UnitStatus.QcHold, 50).Select(ToUnitDto).ToList(),
            NextAvailableInternalLabel = hints.NextNgLabel,
            NextAvailableNgLabel = hints.NextNgLabel,
            NextExpectedOkSerial = hints.NextOkSerial,
            ActiveWoOkCount = hints.WoOkCount,
            ActiveWoTargetQty = hints.WoTargetQty,
        };
    }

    private List<StageRecord> ActiveStages(string? familyCode)
    {
        var family = string.IsNullOrWhiteSpace(familyCode)
            ? _catalog.Families(true).FirstOrDefault()
            : _catalog.Families(true)
                .FirstOrDefault(item => string.Equals(item.Code, familyCode, StringComparison.OrdinalIgnoreCase));
        if (family is null) return new List<StageRecord>();
        return _catalog.Stages(family.Id, false)
            .OrderBy(stage => stage.Seq)
            .ThenBy(stage => stage.Code, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Pos QC keluarga SKU pelaku; defect difilter per pos saat diseleksi.</summary>
    public IReadOnlyList<NgStationDto> ListStations(CallerPrincipal caller) => StationsOf(caller.Production);

    private List<NgStationDto> StationsOf(ProductionContextDto? context)
    {
        var familyCode = context?.FamilyCode;
        if (string.IsNullOrWhiteSpace(familyCode)) return new List<NgStationDto>();

        var family = _catalog.Families(true)
            .FirstOrDefault(item => string.Equals(item.Code, familyCode, StringComparison.OrdinalIgnoreCase));
        if (family is null) return new List<NgStationDto>();

        return _catalog.Stages(family.Id, false)
            .Select(stage => new NgStationDto
            {
                Id = stage.Id,
                Code = stage.Code,
                Name = stage.Name,
                Seq = stage.Seq,
                Defects = stage.Defects
                    .Where(defect => string.Equals(defect.Status, EntityStatus.Active, StringComparison.Ordinal))
                    .Select(defect => new NgDefectOptionDto
                    {
                        Id = defect.Id,
                        GroupCode = defect.GroupCode,
                        Name = defect.Name,
                    })
                    .ToList(),
            })
            .ToList();
    }

    // -----------------------------------------------------------------------
    // Scan OK per Station
    // -----------------------------------------------------------------------

    public RecordStationOkResultDto RecordStationOk(CallerPrincipal caller, RecordStationOkInput input)
    {
        var context = RequireContext(caller);
        var key = NormalizeKey(input.IdempotencyKey);
        var note = (input.Note ?? string.Empty).Trim();
        if (note.Length > 300) throw FoundationErrors.BadRequest("NOTE_LENGTH", "Catatan maksimal 300 karakter.");

        var labelId = NormalizeLabel(input.Label);
        var stationCode = (input.StationCode ?? string.Empty).Trim().ToUpperInvariant();
        if (stationCode.Length == 0)
        {
            throw FoundationErrors.BadRequest("STATION_REQUIRED", "Pilih station inspeksi.");
        }

        if (!caller.CanOperateStation(stationCode))
        {
            throw FoundationErrors.Forbidden(PermissionCatalog.StationPermission(stationCode));
        }

        var stages = ActiveStages(context.FamilyCode);
        var index = stages.FindIndex(s => string.Equals(s.Code, stationCode, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw FoundationErrors.BadRequest("STATION_UNKNOWN",
                $"Station {stationCode} tidak aktif pada keluarga produk {context.FamilyCode}.");
        }

        var stage = stages[index];
        var isFirstStage = index == 0;
        var nextStage = index + 1 < stages.Count ? stages[index + 1] : null;
        var hash = Hash(OperationStationOk, labelId, stage.Code, context.SkuCode, note);

        var replay = TryReplay(key, hash, OperationStationOk);
        if (replay is not null)
        {
            var replayedUnit = _store.FindUnit(replay.UnitId)
                ?? throw FoundationErrors.NotFound("Unit hasil sebelumnya tidak ditemukan.");
            var replayedScan = _store.FindStationScan(replay.RecordId)
                ?? throw FoundationErrors.NotFound("Catatan scan station sebelumnya tidak ditemukan.");
            return new RecordStationOkResultDto
            {
                Unit = ToUnitDto(replayedUnit),
                StationScan = ToStationScanDto(replayedScan),
                LabelPayload = replayedUnit.LabelPayload ?? labelId,
                NextStageCode = nextStage?.Code,
                NextStageName = nextStage?.Name,
                ReadyForPairing = string.Equals(replayedUnit.Status, UnitStatus.ReadyPairing, StringComparison.Ordinal),
                Reused = true,
                Message = $"Permintaan ini sudah tercatat sebelumnya pada station {stage.Code}.",
            };
        }

        var label = FindLabel(labelId);
        if (string.Equals(label.Status, LabelStatus.Void, StringComparison.Ordinal))
        {
            throw FoundationErrors.Conflict("LABEL_VOID", $"ID Internal {label.Id} sudah dibatalkan.");
        }

        var command = new NgWriteCommand
        {
            Operation = OperationStationOk,
            Key = key,
            Hash = hash,
            NowUtc = DateTimeOffset.UtcNow.ToString("O"),
            ActorAccountId = caller.AccountId,
            ActorName = caller.FullName,
            ShiftCode = context.ShiftCode,
            LineCode = context.LineCode,
            SessionId = context.ProductionSessionId,
            SkuCode = context.SkuCode,
            FamilyCode = context.FamilyCode,
            MaxAttempts = MaxAttempts,
            Note = note,
            LabelId = labelId,
            LabelPayload = label.Payload,
            StageId = stage.Id,
            StageCode = stage.Code,
            StageName = stage.Name,
            StageSeq = stage.Seq,
            FirstStageLabel = $"{stages[0].Code} ({stages[0].Name})",
            WorkOrderId = context.ActiveWorkOrderId,
            WorkOrderNumber = context.ActiveWorkOrderNumber,
            WorkOrderClient = context.WorkOrderClient,
        };

        var outcome = _store.RecordStationOk(command, isFirstStage, nextStage?.Code);
        var savedUnit = _store.FindUnit(outcome.UnitId)
            ?? throw FoundationErrors.NotFound("Unit hasil pencatatan tidak ditemukan.");
        var savedScan = _store.FindStationScan(outcome.RecordId)
            ?? throw FoundationErrors.NotFound("Catatan scan station tidak ditemukan.");

        var ready = nextStage is null;
        var msg = ready
            ? $"Unit {savedUnit.LabelPayload ?? label.Payload} lulus station akhir {stage.Code} ({stage.Name}). Siap Pairing ID Internal + SN PLN."
            : $"Unit {savedUnit.LabelPayload ?? label.Payload} OK di {stage.Code} ({stage.Name}). Lanjut ke {nextStage!.Code} ({nextStage.Name}).";

        return new RecordStationOkResultDto
        {
            Unit = ToUnitDto(savedUnit),
            StationScan = ToStationScanDto(savedScan),
            LabelPayload = savedUnit.LabelPayload ?? label.Payload,
            NextStageCode = nextStage?.Code,
            NextStageName = nextStage?.Name,
            ReadyForPairing = ready,
            Reused = outcome.Reused,
            Message = msg,
        };
    }

    // -----------------------------------------------------------------------
    // Pos Scan NG (Terpisah dari Station OK)
    // -----------------------------------------------------------------------

    public RecordNgResultDto RecordNg(CallerPrincipal caller, RecordNgInput input)
    {
        if (!caller.CanRecordNg())
        {
            throw FoundationErrors.Forbidden(PermissionCatalog.NgRecord);
        }
        var context = RequireContext(caller);

        var key = NormalizeKey(input.IdempotencyKey);
        var note = (input.Note ?? string.Empty).Trim();
        if (note.Length > 300) throw FoundationErrors.BadRequest("NOTE_LENGTH", "Catatan maksimal 300 karakter.");

        var labelId = NormalizeLabel(input.Label);
        var station = ResolveStation(context, input.StationCode, input.DefectId, out var defect);

        var stages = ActiveStages(context.FamilyCode);
        var index = stages.FindIndex(s => string.Equals(s.Code, station.Code, StringComparison.OrdinalIgnoreCase));
        var isFirstStage = index == 0;
        var firstLabel = stages.Count > 0 ? $"{stages[0].Code} ({stages[0].Name})" : station.Code;
        var orderedStageCodes = stages.Select(s => s.Code).ToList();

        var hash = Hash("NG", labelId, station.Code, defect.Id, note);

        // Retry permintaan yang sudah berhasil selalu mengembalikan hasil lama — dicek
        // sebelum validasi status supaya label yang kini BOUND tidak memicu konflik palsu.
        var replay = TryReplay(key, hash, OperationNgFirst, OperationNgRepeat);
        if (replay is not null) return BuildNgReplay(replay);

        var label = FindLabel(labelId);
        if (string.Equals(label.Status, LabelStatus.Void, StringComparison.Ordinal))
        {
            throw FoundationErrors.Conflict("LABEL_VOID", $"ID Internal {label.Id} sudah dibatalkan.");
        }

        var existingUnit = _store.FindUnitByLabel(labelId);
        var operation = existingUnit is null ? OperationNgFirst : OperationNgRepeat;

        var command = new NgWriteCommand
        {
            Operation = operation,
            Key = key,
            Hash = hash,
            NowUtc = DateTimeOffset.UtcNow.ToString("O"),
            ActorAccountId = caller.AccountId,
            ActorName = caller.FullName,
            ShiftCode = context.ShiftCode,
            LineCode = context.LineCode,
            SessionId = context.ProductionSessionId,
            SkuCode = context.SkuCode,
            FamilyCode = context.FamilyCode,
            MaxAttempts = MaxAttempts,
            Note = note,
            LabelId = labelId,
            LabelPayload = label.Payload,
            StageId = station.Id,
            StageCode = station.Code,
            StageName = station.Name,
            StageSeq = station.Seq,
            FirstStageLabel = firstLabel,
            DefectId = defect.Id,
            DefectGroup = defect.GroupCode,
            DefectName = defect.Name,
            WorkOrderId = context.ActiveWorkOrderId,
            WorkOrderNumber = context.ActiveWorkOrderNumber,
            WorkOrderClient = context.WorkOrderClient,
        };

        var outcome = _store.RecordStationNg(command, isFirstStage, orderedStageCodes);
        return BuildNgResult(outcome, labelId);
    }

    private RecordNgResultDto BuildNgResult(NgWriteOutcome outcome, string labelId)
    {
        var unit = _store.FindUnit(outcome.UnitId)
            ?? throw FoundationErrors.NotFound("Unit hasil pencatatan tidak ditemukan.");
        var ngEvent = _store.FindNgEvent(outcome.RecordId)
            ?? throw FoundationErrors.NotFound("Kejadian NG hasil pencatatan tidak ditemukan.");

        var unitDto = ToUnitDto(unit);
        var message = unit.Status switch
        {
            UnitStatus.QcHold =>
                $"Kejadian NG ke-{ngEvent.Seq} di {ngEvent.StageCode} tercatat. Percobaan repair habis ({MaxAttempts}); unit masuk Tahan QC.",
            _ when ngEvent.Seq == 1 =>
                $"Unit {unit.LabelPayload ?? labelId} dicatat NG di {ngEvent.StageCode} dan dikirim ke Repair.",
            _ =>
                $"Kejadian NG ke-{ngEvent.Seq} di {ngEvent.StageCode} tercatat. Sisa percobaan repair {unitDto.AttemptsRemaining} dari {MaxAttempts}.",
        };

        return new RecordNgResultDto
        {
            Unit = unitDto,
            Event = ToNgEventDto(ngEvent),
            LabelPayload = unit.LabelPayload ?? labelId,
            Reused = outcome.Reused,
            Message = message,
        };
    }

    private RecordNgResultDto BuildNgReplay(NgWriteOutcome outcome)
    {
        var unit = _store.FindUnit(outcome.UnitId)
            ?? throw FoundationErrors.NotFound("Unit hasil sebelumnya tidak ditemukan.");
        var ngEvent = _store.FindNgEvent(outcome.RecordId)
            ?? throw FoundationErrors.NotFound("Kejadian NG hasil sebelumnya tidak ditemukan.");
        return new RecordNgResultDto
        {
            Unit = ToUnitDto(unit),
            Event = ToNgEventDto(ngEvent),
            LabelPayload = unit.LabelPayload ?? unit.LabelId ?? string.Empty,
            Reused = true,
            Message = $"Permintaan ini sudah tercatat sebelumnya (kejadian NG ke-{ngEvent.Seq}); tidak ada record baru.",
        };
    }

    // -----------------------------------------------------------------------
    // Repair selesai
    // -----------------------------------------------------------------------

    public RecordReworkResultDto RecordRework(CallerPrincipal caller, RecordReworkInput input)
    {
        if (!caller.CanRecordRepair())
        {
            throw FoundationErrors.Forbidden(PermissionCatalog.RepairRecord);
        }
        var context = RequireContext(caller);

        var key = NormalizeKey(input.IdempotencyKey);
        var unitRef = (input.UnitRef ?? string.Empty).Trim();
        if (unitRef.Length == 0)
        {
            throw FoundationErrors.BadRequest("UNIT_REQUIRED",
                "Pindai label NG atau serial unit yang selesai diperbaiki.");
        }

        var action = (input.Action ?? string.Empty).Trim();
        if (action.Length == 0) action = "REWORK";
        if (action.Length > 60) throw FoundationErrors.BadRequest("ACTION_LENGTH", "Aksi perbaikan maksimal 60 karakter.");
        var note = (input.Note ?? string.Empty).Trim();
        if (note.Length > 300) throw FoundationErrors.BadRequest("NOTE_LENGTH", "Catatan maksimal 300 karakter.");

        var hash = Hash(OperationRework, unitRef, action, note);
        var replay = TryReplay(key, hash, OperationRework);
        if (replay is not null)
        {
            var replayed = _store.ResolveUnit(replay.UnitId)
                ?? throw FoundationErrors.NotFound("Unit hasil sebelumnya tidak ditemukan.");
            var reworkEvent = _store.FindReworkEvent(replay.RecordId)
                ?? throw FoundationErrors.NotFound("Catatan rework hasil sebelumnya tidak ditemukan.");
            return new RecordReworkResultDto
            {
                Unit = ToUnitDto(replayed),
                ReworkEvent = ToReworkDto(reworkEvent),
                Reused = true,
                Message = "Permintaan ini sudah tercatat sebelumnya; tidak ada percobaan tambahan.",
            };
        }

        var unit = _store.ResolveUnit(unitRef)
            ?? throw FoundationErrors.Conflict("UNIT_UNKNOWN", $"Unit {unitRef} tidak ditemukan.");

        switch (unit.Status)
        {
            case UnitStatus.OkFinal:
                throw FoundationErrors.Conflict("UNIT_FINISHED",
                    "Unit ini sudah lulus OK akhir; tidak ada rework yang perlu dicatat.");
            case UnitStatus.QcHold:
                throw FoundationErrors.Conflict("QC_HOLD",
                    "Unit ini dalam Tahan QC; percobaan rework sudah habis.");
            case UnitStatus.Retest:
                throw FoundationErrors.Conflict("REWORK_ALREADY",
                    "Perbaikan unit ini sudah tercatat dan menunggu scan OK.");
        }

        if (!NgAttemptRules.CanRecordRework(unit.Attempts, MaxAttempts))
        {
            throw FoundationErrors.Conflict("QC_HOLD",
                $"Percobaan rework sudah {unit.Attempts} dari batas {MaxAttempts}; unit menunggu disposisi QC.");
        }

        var command = new NgWriteCommand
        {
            Operation = OperationRework,
            Key = key,
            Hash = hash,
            NowUtc = DateTimeOffset.UtcNow.ToString("O"),
            ActorAccountId = caller.AccountId,
            ActorName = caller.FullName,
            ShiftCode = context.ShiftCode,
            LineCode = context.LineCode,
            SessionId = context.ProductionSessionId,
            SkuCode = context.SkuCode,
            FamilyCode = context.FamilyCode,
            MaxAttempts = MaxAttempts,
            Note = note,
            UnitRef = unitRef,
            ReworkAction = action,
        };

        var outcome = _store.RecordRework(command);
        var saved = _store.FindUnit(outcome.UnitId)
            ?? throw FoundationErrors.NotFound("Unit hasil pencatatan tidak ditemukan.");
        var savedEvent = _store.FindReworkEvent(outcome.RecordId)
            ?? throw FoundationErrors.NotFound("Catatan rework hasil pencatatan tidak ditemukan.");

        var returnStage = saved.NextStageCode ?? saved.StageCode;
        return new RecordReworkResultDto
        {
            Unit = ToUnitDto(saved),
            ReworkEvent = ToReworkDto(savedEvent),
            Reused = outcome.Reused,
            Message = $"Repair selesai dicatat (percobaan {savedEvent.AttemptNo} dari {MaxAttempts}). " +
                      $"Unit dikembalikan ke station {returnStage} untuk uji ulang di WO yang sama.",
        };
    }

    // -----------------------------------------------------------------------
    // Pairing akhir: ID Internal + Serial Number PLN
    // -----------------------------------------------------------------------

    public OkScanResultDto RecordOk(CallerPrincipal caller, OkScanInput input)
    {
        caller.Require(PermissionCatalog.ScanUnit);
        var context = RequireContext(caller);

        var key = NormalizeKey(input.IdempotencyKey);
        var serial = NormalizeSerial(input.Serial);
        var note = (input.Note ?? string.Empty).Trim();
        if (note.Length > 300) throw FoundationErrors.BadRequest("NOTE_LENGTH", "Catatan maksimal 300 karakter.");

        ValidateSerial(serial);

        var labelId = NormalizeLabel(input.Label);
        if (string.Equals(serial, labelId, StringComparison.OrdinalIgnoreCase))
        {
            throw FoundationErrors.BadRequest("PAIR_CONFLICT",
                "Pasangan tidak valid: ID Internal dan Serial Number PLN tidak boleh sama.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveWorkOrderNumber))
        {
            throw FoundationErrors.Conflict("NO_ACTIVE_WO",
                "Pilih WO aktif pada sesi produksi sebelum melakukan Pairing ID & SN.");
        }

        var operation = OperationOkRework;
        var hash = Hash(operation, serial, labelId, context.ActiveWorkOrderNumber, note);

        var replay = TryReplay(key, hash, operation);
        if (replay is not null)
        {
            var unit = _store.FindUnit(replay.UnitId)
                ?? throw FoundationErrors.NotFound("Unit hasil sebelumnya tidak ditemukan.");
            var okScan = _store.FindOkScan(unit.Id)
                ?? throw FoundationErrors.NotFound("Hasil pairing sebelumnya tidak ditemukan.");
            return new OkScanResultDto
            {
                Unit = ToUnitDto(unit),
                OkScan = ToOkDto(okScan),
                Reused = true,
                RemoveLabel = false,
                Message = $"Permintaan ini sudah tercatat sebelumnya; serial {okScan.Serial} tidak ditambahkan ulang.",
            };
        }

        var command = new NgWriteCommand
        {
            Operation = operation,
            Key = key,
            Hash = hash,
            NowUtc = DateTimeOffset.UtcNow.ToString("O"),
            ActorAccountId = caller.AccountId,
            ActorName = caller.FullName,
            ShiftCode = context.ShiftCode,
            LineCode = context.LineCode,
            SessionId = context.ProductionSessionId,
            SkuCode = context.SkuCode,
            FamilyCode = context.FamilyCode,
            MaxAttempts = MaxAttempts,
            Note = note,
            LabelId = labelId,
            Serial = serial,
            SnPattern = _config.GetConfig().SnPattern?.Trim() ?? string.Empty,
            WorkOrderId = context.ActiveWorkOrderId,
            WorkOrderNumber = context.ActiveWorkOrderNumber,
            WorkOrderClient = context.WorkOrderClient,
        };

        var outcome = _store.RecordOkPairing(command);
        var savedUnit = _store.FindUnit(outcome.UnitId)
            ?? throw FoundationErrors.NotFound("Unit hasil pencatatan tidak ditemukan.");
        var savedOk = _store.FindOkScan(outcome.UnitId)
            ?? throw FoundationErrors.NotFound("Hasil OK pencatatan tidak ditemukan.");

        var wo = savedOk.WorkOrderTargetNumber ?? context.ActiveWorkOrderNumber;
        return new OkScanResultDto
        {
            Unit = ToUnitDto(savedUnit),
            OkScan = ToOkDto(savedOk),
            Reused = outcome.Reused,
            RemoveLabel = false,
            Message = $"Pairing berhasil: {savedUnit.LabelPayload ?? labelId} ↔ {savedOk.Serial} pada WO {wo}.",
        };
    }

    // -----------------------------------------------------------------------
    // Riwayat unit
    // -----------------------------------------------------------------------

    public PagedResult<NgUnitDto> ListUnits(NgUnitQuery query)
    {
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToUpperInvariant();
        if (status is not null && !UnitStatus.IsKnown(status))
        {
            throw FoundationErrors.BadRequest("UNIT_STATUS", $"Status unit \"{query.Status}\" tidak dikenal.");
        }

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize <= 0 ? 25 : query.PageSize, 1, 200);
        var (items, total) = _store.QueryUnits(query.Search, status, page, pageSize);
        return new PagedResult<NgUnitDto>
        {
            Items = items.Select(ToUnitDto).ToList(),
            Total = total,
            Page = page,
            PageSize = pageSize,
            TotalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)),
        };
    }

    public NgUnitDetailDto GetUnit(string unitRef)
    {
        var unit = _store.ResolveUnit(unitRef)
            ?? throw FoundationErrors.NotFound($"Unit {unitRef} tidak ditemukan.");

        return new NgUnitDetailDto
        {
            Unit = ToUnitDto(unit),
            StationScans = _store.StationScans(unit.Id).Select(ToStationScanDto).ToList(),
            NgEvents = _store.NgEvents(unit.Id).Select(ToNgEventDto).ToList(),
            ReworkEvents = _store.ReworkEvents(unit.Id).Select(ToReworkDto).ToList(),
            OkScan = _store.FindOkScan(unit.Id) is { } okScan ? ToOkDto(okScan) : null,
        };
    }

    // -----------------------------------------------------------------------
    // Validasi masukan
    // -----------------------------------------------------------------------

    private static ProductionContextDto RequireContext(CallerPrincipal caller)
    {
        return caller.Production ?? throw FoundationErrors.Conflict("NO_PRODUCTION_SESSION",
            "Mulai sesi produksi (shift, line, SKU) sebelum mencatat karantina atau OK akhir.");
    }

    private static string NormalizeKey(string? raw)
    {
        var key = (raw ?? string.Empty).Trim();
        if (key.Length is < 8 or > 120)
        {
            throw FoundationErrors.BadRequest("IDEMPOTENCY_KEY",
                "Setiap scan wajib menyertakan kunci idempotensi 8-120 karakter agar retry tidak menggandakan record.");
        }

        return key;
    }

    /// <summary>Label internal: terima payload QR ("INT:000123") maupun ID kanonis ("INT-000123").</summary>
    private static string NormalizeLabel(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            throw FoundationErrors.BadRequest("LABEL_REQUIRED", "Pindai QR ID Internal (INT:000001) lebih dulu.");
        }

        return NgLabelRules.NormalizeLabelId(text)
               ?? throw FoundationErrors.BadRequest("QR_NOT_INTERNAL",
                   "Kolom ID Internal hanya menerima QR ID Internal (INT:000001); QR lain ditolak.");
    }

    private static string NormalizeSerial(string? raw) => (raw ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>Serial disimpan sebagai string; QR label di kolom serial ditolak (SSOT §6).</summary>
    private void ValidateSerial(string serial)
    {
        if (serial.Length == 0)
        {
            throw FoundationErrors.BadRequest("SERIAL_REQUIRED", "Pindai serial produk lebih dulu.");
        }

        if (serial.Length is < 4 or > 64)
        {
            throw FoundationErrors.BadRequest("SERIAL_INVALID",
                "Serial produk minimal 4 dan maksimal 64 karakter.");
        }

        if (NgLabelRules.NormalizeLabelId(serial) is not null ||
            serial.StartsWith("INNER:", StringComparison.OrdinalIgnoreCase) ||
            serial.StartsWith("OUTER:", StringComparison.OrdinalIgnoreCase))
        {
            throw FoundationErrors.BadRequest("QR_TYPE",
                "Kolom serial hanya menerima serial produk.");
        }

        var pattern = _config.GetConfig().SnPattern;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            throw FoundationErrors.Conflict("SERIAL_FORMAT_NOT_CONFIGURED",
                "Format serial produk belum dikonfigurasi. Hubungi admin sebelum menyimpan hasil OK.");
        }

        try
        {
            if (!Regex.IsMatch(serial, $@"\A(?:{pattern})\z", RegexOptions.None, PatternTimeout))
            {
                throw FoundationErrors.BadRequest("SERIAL_PATTERN",
                    $"Format serial {serial} tidak sesuai pola ({pattern}).");
            }
        }
        catch (ArgumentException)
        {
            throw FoundationErrors.Conflict("SERIAL_FORMAT_NOT_CONFIGURED",
                "Pola serial produk tidak valid. Hubungi admin sebelum menyimpan hasil OK.");
        }
        catch (RegexMatchTimeoutException)
        {
            throw FoundationErrors.BadRequest("SERIAL_PATTERN", "Pemeriksaan pola serial melewati batas waktu.");
        }
    }

    private NgStationDto ResolveStation(ProductionContextDto context, string? stationCode, string? defectId,
        out NgDefectOptionDto defect)
    {
        var code = (stationCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length == 0)
        {
            throw FoundationErrors.BadRequest("STATION_REQUIRED", "Pilih pos QC tempat defect ditemukan.");
        }

        var station = StationsOf(context)
            .FirstOrDefault(item => string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase))
            ?? throw FoundationErrors.BadRequest("STATION_UNKNOWN",
                $"Pos QC {code} tidak aktif pada keluarga produk sesi ini.");

        var selected = (defectId ?? string.Empty).Trim();
        if (selected.Length == 0)
        {
            throw FoundationErrors.BadRequest("DEFECT_REQUIRED", "Pilih satu defect pada pos ini.");
        }

        var match = station.Defects.FirstOrDefault(item =>
            string.Equals(item.Id, selected, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw FoundationErrors.BadRequest("DEFECT_NOT_IN_STATION",
                $"Defect {selected} bukan pilihan aktif pada pos {code}.");
        }

        defect = match;
        return station;
    }

    // -----------------------------------------------------------------------
    // Idempotensi
    // -----------------------------------------------------------------------

    private NgWriteOutcome? TryReplay(string key, string hash, params string[] operations)
    {
        var row = _store.FindKey(key);
        if (row is null) return null;
        if (!operations.Contains(row.Operation, StringComparer.Ordinal) ||
            !string.Equals(row.RequestHash, hash, StringComparison.Ordinal))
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

    private static string Hash(params string?[] parts)
    {
        var joined = string.Join('\u001f', parts.Select(part => (part ?? string.Empty).Trim()));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }

    // -----------------------------------------------------------------------
    // Pemetaan DTO
    // -----------------------------------------------------------------------

    private NgUnitDto ToUnitDto(UnitRecord unit) => new()
    {
        Id = unit.Id,
        Serial = unit.Serial,
        LabelId = unit.LabelId,
        LabelPayload = unit.LabelPayload,
        Status = unit.Status,
        StatusLabel = UnitStatus.Describe(unit.Status),
        Attempts = unit.Attempts,
        MaxAttempts = MaxAttempts,
        AttemptsRemaining = Math.Max(0, MaxAttempts - unit.Attempts),
        FamilyCode = unit.FamilyCode,
        SkuCode = unit.SkuCode,
        StageCode = unit.StageCode,
        NextStageCode = unit.NextStageCode,
        OriginWorkOrderNumber = unit.OriginWorkOrderNumber,
        TargetWorkOrderNumber = unit.TargetWorkOrderNumber,
        FirstNgAtUtc = unit.FirstNgAtUtc,
        LastEventAtUtc = unit.LastEventAtUtc,
        OkAtUtc = unit.OkAtUtc,
        OkActorName = unit.OkActorName,
    };

    private static StationScanDto ToStationScanDto(StationScanRecord record) => new()
    {
        Id = record.Id,
        Seq = record.Seq,
        LabelId = record.LabelId,
        StageId = record.StageId,
        StageCode = record.StageCode,
        StageName = record.StageName,
        StageSeq = record.StageSeq,
        AttemptNo = record.AttemptNo,
        WorkOrderNumber = record.WorkOrderNumber,
        ActorName = record.ActorName,
        ShiftCode = record.ShiftCode,
        LineCode = record.LineCode,
        Note = record.Note,
        OccurredAtUtc = record.OccurredAtUtc,
    };

    private static NgEventDto ToNgEventDto(NgEventRecord record) => new()
    {
        Id = record.Id,
        Seq = record.Seq,
        LabelId = record.LabelId,
        StageId = record.StageId,
        StageCode = record.StageCode,
        StageName = record.StageName,
        DefectId = record.DefectId,
        DefectGroup = record.DefectGroup,
        DefectName = record.DefectName,
        AttemptNo = record.AttemptNo,
        Disposition = record.Disposition,
        WorkOrderOriginNumber = record.WorkOrderOriginNumber,
        ActorName = record.ActorName,
        ShiftCode = record.ShiftCode,
        LineCode = record.LineCode,
        Note = record.Note,
        OccurredAtUtc = record.OccurredAtUtc,
    };

    private static ReworkEventDto ToReworkDto(ReworkEventRecord record) => new()
    {
        Id = record.Id,
        AttemptNo = record.AttemptNo,
        NgEventId = record.NgEventId,
        Action = record.Action,
        ActorName = record.ActorName,
        Note = record.Note,
        PerformedAtUtc = record.PerformedAtUtc,
    };

    private static OkScanDto ToOkDto(OkScanRecord record) => new()
    {
        Serial = record.Serial,
        LabelId = record.LabelId,
        Mode = record.Mode,
        WorkOrderTargetNumber = record.WorkOrderTargetNumber,
        Client = record.Client,
        ActorName = record.ActorName,
        OccurredAtUtc = record.OccurredAtUtc,
    };

    private NgLabelRecord FindLabel(string labelId)
    {
        return _labels.FindLabel(labelId)
               ?? throw FoundationErrors.Conflict("LABEL_UNKNOWN", $"Label {labelId} belum pernah diterbitkan.");
    }
}
