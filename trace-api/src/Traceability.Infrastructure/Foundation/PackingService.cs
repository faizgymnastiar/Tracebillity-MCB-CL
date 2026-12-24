using System.Data.Common;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

public sealed record PackingBox(string Qr, string Kind, string Wo, string Sku,
    string Client, string Shipping, string? ClosedAt);

public sealed class PackingService(TraceDb db, INgWorkflowService workflow, IConfigService config)
{
    private int GetCapacity(ProductionContextDto context, string kind)
    {
        var fromContext = kind == "INNER" ? context.InnerCapacity : context.OuterCapacity;
        if (fromContext > 0) return fromContext;
        var current = config.GetConfig();
        var configured = kind == "INNER" ? current.InnerCap : current.OuterCap;
        return Math.Max(1, configured);
    }

    public object Mutate(CallerPrincipal caller, ProductionContextDto context, string kind,
        string action, string qr, string? member)
    {
        var capacity = GetCapacity(context, kind);
        var innerCap = GetCapacity(context, "INNER");
        var outerCap = GetCapacity(context, "OUTER");
        qr = NormalizeBoxQr(qr, kind);
        if (kind == "INNER")
        {
            member = member?.Trim().ToUpperInvariant();
        }
        else if (!string.IsNullOrWhiteSpace(member))
        {
            member = NormalizeBoxQr(member, "INNER");
        }

        EnsurePoleMatches(qr, context.PoleCode);
        if (kind == "OUTER" && !string.IsNullOrWhiteSpace(member)) EnsurePoleMatches(member, context.PoleCode);

        if (context.ActiveWorkOrderNumber is not { } wo)
            throw FoundationErrors.Conflict("NO_ACTIVE_WO", "Pilih WO aktif.");

        using var connection = db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        var now = DateTimeOffset.UtcNow.ToString("O");
        var actor = caller.AccountId;
        var client = context.WorkOrderClient ?? "-";
        var shipping = context.ShippingReference ?? "-";
        var targetQty = context.TargetQty ?? 0;
        var (expectedInnerBoxes, expectedOuterBoxes) = SerialSequenceRules.ComputeExpectedCounts(targetQty, innerCap, outerCap);

        if (action == "open")
        {
            var existingBox = FindBoxOrNull(connection, qr);
            if (existingBox is null)
            {
                var openOther = Sql.ScalarText(connection,
                    "SELECT qr FROM packing_boxes WHERE kind = @kind AND wo = @wo AND closed_at IS NULL LIMIT 1;",
                    ("@kind", kind), ("@wo", wo));
                if (openOther is not null)
                {
                    throw FoundationErrors.Conflict("BOX_OPEN_EXISTS",
                        $"Masih ada {kind} Box terbuka ({openOther}) pada WO {wo}. Tutup terlebih dahulu.");
                }

                var openedCount = checked((int)Sql.ScalarLong(connection,
                    "SELECT COUNT(*) FROM packing_boxes WHERE kind = @kind AND wo = @wo;",
                    ("@kind", kind), ("@wo", wo)));
                if (kind == "INNER" && expectedInnerBoxes > 0 && openedCount >= expectedInnerBoxes)
                {
                    throw FoundationErrors.Conflict("WO_INNER_LIMIT",
                        $"Jumlah Inner Box WO {wo} sudah mencapai batas ({expectedInnerBoxes} box).");
                }
                if (kind == "OUTER" && expectedOuterBoxes > 0 && openedCount >= expectedOuterBoxes)
                {
                    throw FoundationErrors.Conflict("WO_OUTER_LIMIT",
                        $"Jumlah Outer Box WO {wo} sudah mencapai batas ({expectedOuterBoxes} box).");
                }

                var woId = context.ActiveWorkOrderId ?? string.Empty;
                var nextQr = string.IsNullOrEmpty(woId)
                    ? null
                    : Sql.ScalarText(connection,
                        "SELECT l.payload FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id " +
                        "WHERE l.namespace = @kind AND l.status = 'AVAILABLE' AND b.work_order_id = @woId " +
                        "ORDER BY l.seq ASC LIMIT 1;",
                        ("@kind", kind), ("@woId", woId));
                nextQr ??= Sql.ScalarText(connection,
                    "SELECT l.payload FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id " +
                    "WHERE l.namespace = @kind AND l.status = 'AVAILABLE' AND b.work_order_id IS NULL AND b.pole_code = @pole " +
                    "ORDER BY l.seq ASC LIMIT 1;",
                    ("@kind", kind), ("@pole", StockLabelRules.PoleOf(qr)));
                if (nextQr is not null && !string.Equals(nextQr, qr, StringComparison.Ordinal))
                {
                    throw FoundationErrors.Conflict("SEQ_OUT_OF_ORDER",
                        $"QR {kind} Box harus urut. QR {kind} berikutnya yang wajib dibuka: {nextQr}.");
                }

                BindStockLabelForBox(connection, qr, kind, wo, now);
                Sql.Execute(connection, """
                    INSERT INTO packing_boxes (qr,kind,wo,sku,client,shipping,opened_by,opened_at)
                    VALUES (@qr,@kind,@wo,@sku,@client,@shipping,@actor,@now);
                    """, ("@qr", qr), ("@kind", kind), ("@wo", wo), ("@sku", context.SkuCode),
                    ("@client", client), ("@shipping", shipping), ("@actor", actor), ("@now", now));
            }
            else
            {
                Sql.Execute(connection, """
                    UPDATE ng_labels
                    SET status = 'BOUND',
                        bound_serial = COALESCE(bound_serial, @boundRef),
                        bound_at_utc = COALESCE(bound_at_utc, @now)
                    WHERE payload = @qr AND namespace = @kind AND status = 'AVAILABLE';
                    """, ("@boundRef", $"WO {existingBox.Wo}"), ("@now", now), ("@qr", qr), ("@kind", kind));
            }
        }

        var box = FindBox(connection, qr);
        if (box.Kind != kind || box.Wo != wo || box.Sku != context.SkuCode ||
            box.Client != client || box.Shipping != shipping)
            throw FoundationErrors.Conflict("PACK_CONTEXT", "Box tercatat untuk WO, SKU, atau pengiriman lain.");

        var members = Members(connection, box);
        int EffectiveBoxCapacity()
        {
            if (kind == "INNER" && targetQty > 0)
            {
                var innerBoxes = Sql.ReadList(connection,
                    "SELECT qr FROM packing_boxes WHERE kind = 'INNER' AND wo = @wo ORDER BY opened_at ASC, qr ASC;",
                    r => r.GetString(0), ("@wo", wo));
                var boxIdx = innerBoxes.IndexOf(box.Qr);
                if (boxIdx >= 0)
                {
                    var remaining = targetQty - boxIdx * capacity;
                    if (remaining > 0 && remaining < capacity) return remaining;
                }
            }
            return capacity;
        }

        var boxCapacity = EffectiveBoxCapacity();
        bool CanCloseBox(int memberCount)
        {
            if (memberCount >= boxCapacity) return true;
            if (kind == "INNER" && memberCount > 0 && targetQty > 0)
            {
                var packedUnits = checked((int)Sql.ScalarLong(connection,
                    "SELECT COUNT(*) FROM packing_units pu JOIN packing_boxes pb ON pb.qr = pu.inner_qr WHERE pb.wo = @wo;",
                    ("@wo", wo)));
                return packedUnits >= targetQty;
            }
            if (kind == "OUTER" && memberCount > 0 && expectedInnerBoxes > 0)
            {
                var packedInners = checked((int)Sql.ScalarLong(connection,
                    "SELECT COUNT(*) FROM packing_inners pi JOIN packing_boxes pb ON pb.qr = pi.outer_qr WHERE pb.wo = @wo;",
                    ("@wo", wo)));
                return packedInners >= expectedInnerBoxes;
            }
            return false;
        }

        if (action == "close" && box.ClosedAt is null)
        {
            if (!CanCloseBox(members.Count))
            {
                var msg = kind == "OUTER"
                    ? $"Outer Box harus berisi {capacity} inner box (atau seluruh sisa inner WO telah masuk)."
                    : $"Inner Box harus berisi {boxCapacity} unit (atau seluruh target WO telah masuk).";
                throw FoundationErrors.Conflict("BOX_INCOMPLETE", msg);
            }
            Sql.Execute(connection, "UPDATE packing_boxes SET closed_by=@actor, closed_at=@now WHERE qr=@qr;",
                ("@actor", actor), ("@now", now), ("@qr", qr));
            Sql.Execute(connection, """
                UPDATE ng_labels
                SET bound_serial = @boundRef
                WHERE payload = @qr AND namespace = @kind AND status = 'BOUND';
                """, ("@boundRef", $"WO {wo} (ditutup {members.Count}/{boxCapacity})"), ("@qr", qr), ("@kind", kind));
            box = box with { ClosedAt = now };
        }

        var woSeq = !string.IsNullOrWhiteSpace(context.ActiveWorkOrderId)
            ? Sql.ReadOne(connection,
                "SELECT serial_prefix, start_seq, seq_digits FROM work_orders WHERE id = @woId;",
                r => new
                {
                    Prefix = Sql.Text(r, "serial_prefix"),
                    StartSeq = r.GetInt64(r.GetOrdinal("start_seq")),
                    Digits = Sql.Int(r, "seq_digits"),
                },
                ("@woId", context.ActiveWorkOrderId))
            : null;
        var woPrefix = woSeq?.Prefix ?? context.ActiveWorkOrderSerialPrefix ?? string.Empty;
        var woStartSeq = woSeq?.StartSeq ?? context.ActiveWorkOrderStartSeq ?? 0;
        var woDigits = woSeq?.Digits ?? context.ActiveWorkOrderSeqDigits ?? 4;

        var reused = action == "add" && member is not null && members.Contains(member);
        if (action == "add" && !reused)
        {
            if (string.IsNullOrWhiteSpace(member) || member.Length > 128)
                throw FoundationErrors.BadRequest("MEMBER_REQUIRED", "Pindai anggota box.");
            if (box.ClosedAt is not null || members.Count >= boxCapacity)
                throw FoundationErrors.Conflict("BOX_FULL", "Box sudah penuh atau ditutup.");

            if (kind == "INNER")
            {
                if (woStartSeq > 0)
                {
                    if (string.IsNullOrWhiteSpace(woPrefix))
                    {
                        throw FoundationErrors.Conflict("UNIT_NOT_READY",
                            "Belum ada unit OK Akhir pada WO ini. Scan OK Akhir pertama terlebih dahulu.");
                    }

                    var innerBoxes = Sql.ReadList(connection,
                        "SELECT qr FROM packing_boxes WHERE kind = 'INNER' AND wo = @wo ORDER BY opened_at ASC, qr ASC;",
                        r => r.GetString(0), ("@wo", wo));
                    var boxIndex = innerBoxes.IndexOf(box.Qr);
                    if (boxIndex >= 0)
                    {
                        var expectedSerial = SerialSequenceRules.FormatSerial(
                            woPrefix, woStartSeq + (long)boxIndex * capacity + members.Count, woDigits);
                        if (!string.Equals(member, expectedSerial, StringComparison.Ordinal))
                        {
                            throw FoundationErrors.Conflict("SEQ_OUT_OF_ORDER",
                                $"Packing Inner harus urut tanpa lompat. Serial berikutnya untuk {box.Qr} (slot {members.Count + 1}/{capacity}): {expectedSerial} (diterima: {member}).");
                        }
                    }
                }
                AddUnit(connection, box, member, actor, now);
            }
            else
            {
                var expectedInner = Sql.ReadOne(connection, """
                    SELECT pb.qr, pb.closed_at
                    FROM packing_boxes pb
                    LEFT JOIN packing_inners pi ON pi.inner_qr = pb.qr
                    WHERE pb.kind = 'INNER' AND pb.wo = @wo AND pi.inner_qr IS NULL
                    ORDER BY pb.opened_at ASC, pb.qr ASC
                    LIMIT 1;
                    """, r => new { Qr = r.GetString(0), ClosedAt = Sql.NullableText(r, "closed_at") }, ("@wo", wo));
                if (expectedInner is null)
                {
                    throw FoundationErrors.Conflict("NO_INNER_PENDING", "Belum ada Inner Box berikutnya pada WO ini.");
                }
                if (!string.Equals(member, expectedInner.Qr, StringComparison.Ordinal))
                {
                    throw FoundationErrors.Conflict("SEQ_OUT_OF_ORDER",
                        $"Packing Outer harus urut. Inner Box berikutnya yang wajib dimasukkan: {expectedInner.Qr} (diterima: {member}).");
                }
                if (expectedInner.ClosedAt is null)
                {
                    throw FoundationErrors.Conflict("INNER_OPEN",
                        $"Tutup {expectedInner.Qr} terlebih dahulu sebelum dimasukkan ke Outer Box.");
                }
                AddInner(connection, box, member, actor, now);
            }
            members = Members(connection, box);
        }

        var canClose = box.ClosedAt is null && CanCloseBox(members.Count);
        string? nextExpectedMember = null;
        if (box.ClosedAt is null && members.Count < boxCapacity)
        {
            if (kind == "INNER" && woStartSeq > 0)
            {
                var innerBoxes = Sql.ReadList(connection,
                    "SELECT qr FROM packing_boxes WHERE kind = 'INNER' AND wo = @wo ORDER BY opened_at ASC, qr ASC;",
                    r => r.GetString(0), ("@wo", wo));
                var boxIndex = innerBoxes.IndexOf(box.Qr);
                if (boxIndex >= 0)
                {
                    var expectedSeq = woStartSeq + (long)boxIndex * capacity + members.Count;
                    nextExpectedMember = !string.IsNullOrWhiteSpace(woPrefix)
                        ? SerialSequenceRules.FormatSerial(woPrefix, expectedSeq, woDigits)
                        : $"*{SerialSequenceRules.FormatSeq(expectedSeq, woDigits)}";
                }
            }
            else if (kind == "OUTER")
            {
                nextExpectedMember = Sql.ScalarText(connection, """
                    SELECT pb.qr
                    FROM packing_boxes pb
                    LEFT JOIN packing_inners pi ON pi.inner_qr = pb.qr
                    WHERE pb.kind = 'INNER' AND pb.wo = @wo AND pi.inner_qr IS NULL
                    ORDER BY pb.opened_at ASC, pb.qr ASC
                    LIMIT 1;
                    """, ("@wo", wo));
            }
        }

        transaction.Commit();
        return new { box, members, count = members.Count, capacity = boxCapacity, reused, canClose, nextExpectedMember };
    }

    private static void BindStockLabelForBox(DbConnection connection, string qr, string kind, string wo, string now)
    {
        var label = Sql.ReadOne(connection, """
            SELECT id, status, bound_serial
            FROM ng_labels
            WHERE payload = @qr AND namespace = @kind;
            """,
            r => new
            {
                Id = r.GetString(0),
                Status = r.GetString(1),
                BoundRef = Sql.NullableText(r, "bound_serial"),
            },
            ("@qr", qr), ("@kind", kind));

        if (label is null)
        {
            throw FoundationErrors.Conflict("LABEL_UNKNOWN",
                $"ID {qr} belum pernah diterbitkan di menu Generate ID ({kind}). Generate ID {kind} terlebih dahulu.");
        }

        if (string.Equals(label.Status, LabelStatus.Void, StringComparison.Ordinal))
        {
            throw FoundationErrors.Conflict("LABEL_VOID",
                $"ID {qr} sudah dibatalkan (VOID) dan tidak dapat dipakai.");
        }

        if (!string.Equals(label.Status, LabelStatus.Available, StringComparison.Ordinal))
        {
            throw FoundationErrors.Conflict("LABEL_ALREADY_BOUND",
                $"ID {qr} sudah terpakai pada {label.BoundRef ?? "kemasan lain"}.");
        }

        var updated = Sql.ExecuteCount(connection, """
            UPDATE ng_labels
            SET status = 'BOUND', bound_serial = @boundRef, bound_at_utc = @now
            WHERE id = @id AND namespace = @kind AND status = 'AVAILABLE';
            """,
            ("@boundRef", $"WO {wo}"), ("@now", now), ("@id", label.Id), ("@kind", kind));

        if (updated != 1)
        {
            throw FoundationErrors.Conflict("LABEL_ALREADY_BOUND",
                $"ID {qr} baru saja dipakai operator lain; pindai label berikutnya.");
        }
    }

    private static void AddUnit(DbConnection connection, PackingBox box, string serial, string actor, string now)
    {
        var unit = Sql.ReadOne(connection, """
            SELECT u.id,u.status,u.sku_code,u.target_wo_number,u.target_client,w.shipping_reference
            FROM units u LEFT JOIN work_orders w ON w.id=u.target_wo_id WHERE u.serial=@serial;
            """, r => new
            {
                Id = r.GetString(0),
                Status = r.GetString(1),
                Sku = r.GetString(2),
                Wo = Sql.NullableText(r, "target_wo_number"),
                Client = Sql.NullableText(r, "target_client"),
                Shipping = Sql.NullableText(r, "shipping_reference"),
            }, ("@serial", serial));
        if (unit is null || unit.Status != "OK_FINAL")
            throw FoundationErrors.Conflict("UNIT_NOT_READY", "Serial harus terdaftar sebagai OK akhir.");
        if (unit.Wo != box.Wo || unit.Sku != box.Sku || unit.Client != box.Client || unit.Shipping != box.Shipping)
            throw FoundationErrors.Conflict("PACK_CONTEXT", "Unit tercatat untuk WO, SKU, atau pengiriman lain.");
        var existing = Sql.ScalarText(connection, "SELECT inner_qr FROM packing_units WHERE unit_id=@id;", ("@id", unit.Id));
        EnsureUnassigned(existing);
        Sql.Execute(connection, "INSERT INTO packing_units VALUES (@id,@box,@actor,@now);",
            ("@id", unit.Id), ("@box", box.Qr), ("@actor", actor), ("@now", now));
    }

    private static void AddInner(DbConnection connection, PackingBox box, string qr, string actor, string now)
    {
        qr = NormalizeBoxQr(qr, "INNER");
        var inner = FindBox(connection, qr);
        if (inner.ClosedAt is null)
            throw FoundationErrors.Conflict("INNER_OPEN", "Tutup inner sebelum memasukkannya ke outer.");
        if (inner.Wo != box.Wo || inner.Sku != box.Sku || inner.Client != box.Client || inner.Shipping != box.Shipping)
            throw FoundationErrors.Conflict("PACK_CONTEXT", "Inner tercatat untuk WO, SKU, atau pengiriman lain.");
        var existing = Sql.ScalarText(connection, "SELECT outer_qr FROM packing_inners WHERE inner_qr=@id;", ("@id", qr));
        EnsureUnassigned(existing);
        Sql.Execute(connection, "INSERT INTO packing_inners VALUES (@id,@box,@actor,@now);",
            ("@id", qr), ("@box", box.Qr), ("@actor", actor), ("@now", now));
        Sql.Execute(connection, """
            UPDATE ng_labels
            SET bound_serial = @boundRef
            WHERE payload = @qr AND namespace = 'INNER' AND status = 'BOUND';
            """, ("@boundRef", $"WO {box.Wo} → {box.Qr}"), ("@qr", qr));
    }

    /// <summary>QR box berpole (INNER:3P:...) hanya sah untuk sesi produksi dengan pole yang sama.</summary>
    private static void EnsurePoleMatches(string qr, string? sessionPole)
    {
        var labelPole = StockLabelRules.PoleOf(qr);
        if (labelPole.Length > 0 && !string.IsNullOrEmpty(sessionPole) &&
            !string.Equals(labelPole, sessionPole, StringComparison.OrdinalIgnoreCase))
            throw FoundationErrors.BadRequest("QR_POLE_MISMATCH",
                $"QR {qr} untuk {labelPole}, sedangkan sesi produksi aktif adalah {sessionPole}.");
    }

    private static void EnsureUnassigned(string? existing)
    {
        if (existing is not null)
            throw FoundationErrors.Conflict("PACK_ASSIGNED", $"Anggota sudah terdaftar di {existing}.");
    }

    private static string NormalizeBoxQr(string raw, string kind)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (StockLabelRules.TryParse(trimmed, out var ns, out _, out _, out var payload))
        {
            if (!string.Equals(ns, kind, StringComparison.Ordinal))
            {
                throw FoundationErrors.BadRequest("QR_TYPE",
                    $"QR {trimmed} adalah label {ns}; layar ini hanya menerima QR {kind} (contoh {kind}:000001).");
            }

            return payload;
        }

        ValidateBoxQr(trimmed, kind);
        return trimmed;
    }

    private static void ValidateBoxQr(string qr, string kind)
    {
        var prefix = kind + ":";
        if (!qr.StartsWith(prefix, StringComparison.Ordinal) || qr.Length <= prefix.Length || qr.Length > 128)
            throw FoundationErrors.BadRequest("QR_TYPE", $"Pindai QR {kind} dengan awalan {prefix} (contoh {prefix}000001).");
    }

    private static PackingBox? FindBoxOrNull(DbConnection connection, string qr) =>
        Sql.ReadOne(connection, "SELECT * FROM packing_boxes WHERE qr=@qr;",
            r => new PackingBox(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), Sql.NullableText(r, "closed_at")), ("@qr", qr));

    private static PackingBox FindBox(DbConnection connection, string qr) =>
        FindBoxOrNull(connection, qr) ?? throw FoundationErrors.NotFound("Box belum terdaftar.");

    private static List<string> Members(DbConnection connection, PackingBox box) =>
        Sql.ReadList(connection, box.Kind == "INNER"
            ? "SELECT u.serial FROM packing_units p JOIN units u ON u.id=p.unit_id WHERE p.inner_qr=@qr ORDER BY p.scanned_at,u.serial;"
            : "SELECT inner_qr FROM packing_inners WHERE outer_qr=@qr ORDER BY scanned_at,inner_qr;",
            r => r.GetString(0), ("@qr", box.Qr));

    public object Detail(string reference)
    {
        var history = workflow.GetUnit(reference);
        using var connection = db.OpenConnection();
        var chain = Sql.ReadOne(connection, """
            SELECT p.inner_qr,i.outer_qr FROM packing_units p
            LEFT JOIN packing_inners i ON i.inner_qr=p.inner_qr WHERE p.unit_id=@id;
            """, r => new { Inner = r.GetString(0), Outer = Sql.NullableText(r, "outer_qr") }, ("@id", history.Unit.Id));
        var destination = Sql.ReadOne(connection, """
            SELECT u.target_wo_number,u.target_client,w.shipping_reference
            FROM units u LEFT JOIN work_orders w ON w.id=u.target_wo_id WHERE u.id=@id;
            """, r => new
            {
                WorkOrder = Sql.NullableText(r, "target_wo_number"),
                Client = Sql.NullableText(r, "target_client"),
                ShippingReference = Sql.NullableText(r, "shipping_reference"),
            }, ("@id", history.Unit.Id));
        return new { history, chain, destination };
    }

    public object Search(string? search, string? status, string? from, string? to, int page)
    {
        var rawQuery = search?.Trim() ?? "";
        var normalizedId = rawQuery;
        var normalizedPayload = rawQuery;
        if (StockLabelRules.TryParse(rawQuery, out _, out _, out var parsedId, out var parsedPayload))
        {
            normalizedId = parsedId;
            normalizedPayload = parsedPayload;
        }

        using var connection = db.OpenConnection();
        var size = 25;
        var offset = (long)(Math.Max(1, page) - 1) * size;
        var entries = Sql.ReadList(connection, """
            SELECT u.serial,u.label_id,u.status,u.sku_code,u.target_wo_number,u.origin_wo_number,
                p.inner_qr,i.outer_qr,u.last_event_at_utc,u.target_client
            FROM units u
            LEFT JOIN packing_units p ON p.unit_id=u.id
            LEFT JOIN packing_inners i ON i.inner_qr=p.inner_qr
            LEFT JOIN ng_labels l ON l.id=u.label_id
            WHERE (@q='' OR u.serial=UPPER(@q) OR u.label_id=@qId OR l.payload=@qPayload OR
                UPPER(COALESCE(u.target_wo_number,''))=UPPER(@q) OR
                UPPER(COALESCE(u.origin_wo_number,''))=UPPER(@q) OR
                UPPER(COALESCE(p.inner_qr,''))=UPPER(@qPayload) OR
                UPPER(COALESCE(i.outer_qr,''))=UPPER(@qPayload))
              AND (@status='' OR u.status=@status)
              AND (@from IS NULL OR u.last_event_at_utc >= @from)
              AND (@to IS NULL OR u.last_event_at_utc < @to)
            ORDER BY u.last_event_at_utc DESC,u.id LIMIT @limit OFFSET @offset;
            """, r => new
            {
                Serial = Sql.NullableText(r, "serial"),
                Label = Sql.NullableText(r, "label_id"),
                Status = r.GetString(2),
                Sku = r.GetString(3),
                WorkOrder = Sql.NullableText(r, "target_wo_number"),
                OriginWorkOrder = Sql.NullableText(r, "origin_wo_number"),
                Inner = Sql.NullableText(r, "inner_qr"),
                Outer = Sql.NullableText(r, "outer_qr"),
                Time = r.GetString(8),
                Client = Sql.NullableText(r, "target_client"),
            },
            ("@q", rawQuery), ("@qId", normalizedId), ("@qPayload", normalizedPayload),
            ("@status", status ?? ""), ("@from", DateBoundary(from, false)),
            ("@to", DateBoundary(to, true)), ("@limit", size + 1), ("@offset", offset));
        return new { items = entries.Take(size), hasNext = entries.Count > size };
    }

    private static string? DateBoundary(string? value, bool nextDay)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", out var date) || date == DateOnly.MaxValue || date == DateOnly.MinValue)
            throw FoundationErrors.BadRequest("PACK_DATE", "Gunakan tanggal yyyy-MM-dd.");
        if (nextDay) date = date.AddDays(1);
        return new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7))
            .ToUniversalTime().ToString("O");
    }

    public object ProductionReport(string? from, string? to, string? sku, string? wo)
    {
        var start = DateBoundary(from, false);
        var end = DateBoundary(to, true);
        if (start is not null && end is not null && string.CompareOrdinal(start, end) >= 0)
            throw FoundationErrors.BadRequest("REPORT_RANGE", "Tanggal awal harus sebelum atau sama dengan tanggal akhir.");

        using var connection = db.OpenConnection();
        using var transaction = Sql.BeginRead(connection);
        const string filters = """
            (@sku='' OR lower(u.sku_code)=lower(@sku))
              AND (@wo='' OR lower(COALESCE(u.target_wo_number,u.origin_wo_number))=lower(@wo))
            """;
        const string period = "(@from IS NULL OR {0}>=@from) AND (@to IS NULL OR {0}<@to)";
        var parameters = new (string, object?)[]
        {
            ("@from", start),
            ("@to", end),
            ("@sku", sku?.Trim() ?? ""),
            ("@wo", wo?.Trim() ?? ""),
        };
        var totals = Sql.ReadOne(connection, """
            SELECT COUNT(*),
                COUNT(CASE WHEN u.status='OK_FINAL' THEN 1 END),
                COUNT(CASE WHEN u.first_ng_at_utc IS NOT NULL THEN 1 END),
                COUNT(CASE WHEN u.status='NG_QUARANTINE' THEN 1 END),
                COUNT(CASE WHEN u.status='REWORK_RETEST' THEN 1 END),
                COUNT(CASE WHEN u.status='QC_HOLD' THEN 1 END),
                COUNT(CASE WHEN u.status='OK_FINAL' AND p.unit_id IS NULL THEN 1 END)
            FROM units u LEFT JOIN packing_units p ON p.unit_id=u.id
            WHERE
            """ + filters + " AND " + string.Format(period, "u.created_at_utc"),
            r => new
            {
                Total = r.GetInt64(0),
                Ok = r.GetInt64(1),
                NgUnits = r.GetInt64(2),
                Quarantine = r.GetInt64(3),
                Retest = r.GetInt64(4),
                Hold = r.GetInt64(5),
                AwaitingInner = r.GetInt64(6),
            }, parameters);
        var daily = Sql.ReadList(connection, """
            SELECT trace_wib_day(u.created_at_utc) AS day,COUNT(*),
                COUNT(CASE WHEN u.first_ng_at_utc IS NOT NULL THEN 1 END)
            FROM units u WHERE
            """ + filters + " AND " + string.Format(period, "u.created_at_utc") + " GROUP BY day ORDER BY day;",
            r => new { Day = r.GetString(0), Total = r.GetInt64(1), Ng = r.GetInt64(2) }, parameters);
        var defects = Sql.ReadList(connection, """
            SELECT e.stage_code,e.defect_group,e.defect_name,COUNT(*) AS total
            FROM unit_ng_events e JOIN units u ON u.id=e.unit_id WHERE
            """ + filters + " AND " + string.Format(period, "e.occurred_at_utc") +
            " GROUP BY e.stage_code,e.defect_group,e.defect_name ORDER BY total DESC,e.stage_code,e.defect_name LIMIT 8;",
            r => new { Stage = r.GetString(0), Group = r.GetString(1), Name = r.GetString(2), Count = r.GetInt64(3) }, parameters);
        var products = Sql.ReadList(connection,
            "SELECT DISTINCT sku_code FROM units WHERE sku_code<>'' ORDER BY sku_code;", r => r.GetString(0));
        transaction.Commit();
        return new { totals, daily, defects, products };
    }

    public object WorkOrder(ProductionContextDto context)
    {
        var pole = context.PoleCode ?? string.Empty;
        var woId = context.ActiveWorkOrderId ?? string.Empty;
        using var connection = db.OpenConnection();
        var innerStockAvailable = string.IsNullOrEmpty(woId)
            ? Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'INNER' AND l.status = 'AVAILABLE' AND b.pole_code = @pole;", ("@pole", pole))
            : Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'INNER' AND l.status = 'AVAILABLE' AND b.work_order_id = @woId;", ("@woId", woId));
        var innerStockBound = string.IsNullOrEmpty(woId)
            ? Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'INNER' AND l.status = 'BOUND' AND b.pole_code = @pole;", ("@pole", pole))
            : Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'INNER' AND l.status = 'BOUND' AND b.work_order_id = @woId;", ("@woId", woId));
        var outerStockAvailable = string.IsNullOrEmpty(woId)
            ? Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'OUTER' AND l.status = 'AVAILABLE' AND b.pole_code = @pole;", ("@pole", pole))
            : Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'OUTER' AND l.status = 'AVAILABLE' AND b.work_order_id = @woId;", ("@woId", woId));
        var outerStockBound = string.IsNullOrEmpty(woId)
            ? Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'OUTER' AND l.status = 'BOUND' AND b.pole_code = @pole;", ("@pole", pole))
            : Sql.ScalarLong(connection,
                "SELECT COUNT(1) FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'OUTER' AND l.status = 'BOUND' AND b.work_order_id = @woId;", ("@woId", woId));

        var innerCap = GetCapacity(context, "INNER");
        var outerCap = GetCapacity(context, "OUTER");
        var (expectedInnerBoxes, expectedOuterBoxes) = SerialSequenceRules.ComputeExpectedCounts(
            context.TargetQty ?? 0, innerCap, outerCap);
        var nextInnerQr = (string.IsNullOrEmpty(woId) ? null : Sql.ScalarText(connection,
                "SELECT l.payload FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'INNER' AND l.status = 'AVAILABLE' AND b.work_order_id = @woId ORDER BY l.seq ASC LIMIT 1;", ("@woId", woId)))
            ?? Sql.ScalarText(connection,
                "SELECT l.payload FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'INNER' AND l.status = 'AVAILABLE' AND b.work_order_id IS NULL AND b.pole_code = @pole ORDER BY l.seq ASC LIMIT 1;", ("@pole", pole));
        var nextOuterQr = (string.IsNullOrEmpty(woId) ? null : Sql.ScalarText(connection,
                "SELECT l.payload FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'OUTER' AND l.status = 'AVAILABLE' AND b.work_order_id = @woId ORDER BY l.seq ASC LIMIT 1;", ("@woId", woId)))
            ?? Sql.ScalarText(connection,
                "SELECT l.payload FROM ng_labels l JOIN label_batches b ON b.id = l.batch_id WHERE l.namespace = 'OUTER' AND l.status = 'AVAILABLE' AND b.work_order_id IS NULL AND b.pole_code = @pole ORDER BY l.seq ASC LIMIT 1;", ("@pole", pole));
        var woNum = context.ActiveWorkOrderNumber ?? string.Empty;
        var openInnerQr = string.IsNullOrEmpty(woNum) ? null : Sql.ScalarText(connection,
            "SELECT qr FROM packing_boxes WHERE kind = 'INNER' AND wo = @wo AND closed_at IS NULL LIMIT 1;", ("@wo", woNum));
        var openOuterQr = string.IsNullOrEmpty(woNum) ? null : Sql.ScalarText(connection,
            "SELECT qr FROM packing_boxes WHERE kind = 'OUTER' AND wo = @wo AND closed_at IS NULL LIMIT 1;", ("@wo", woNum));

        var woSeq = !string.IsNullOrWhiteSpace(context.ActiveWorkOrderId)
            ? Sql.ReadOne(connection,
                "SELECT serial_prefix, start_seq, seq_digits FROM work_orders WHERE id = @woId;",
                r => new
                {
                    Prefix = Sql.Text(r, "serial_prefix"),
                    StartSeq = r.GetInt64(r.GetOrdinal("start_seq")),
                    Digits = Sql.Int(r, "seq_digits"),
                },
                ("@woId", context.ActiveWorkOrderId))
            : null;
        var woPrefix = woSeq?.Prefix ?? context.ActiveWorkOrderSerialPrefix ?? string.Empty;
        var woStartSeq = woSeq?.StartSeq ?? context.ActiveWorkOrderStartSeq ?? 0;
        var woDigits = woSeq?.Digits ?? context.ActiveWorkOrderSeqDigits ?? 4;

        string? nextExpectedUnitSerial = null;
        if (!string.IsNullOrEmpty(openInnerQr) && woStartSeq > 0)
        {
            var innerBoxes = Sql.ReadList(connection,
                "SELECT qr FROM packing_boxes WHERE kind = 'INNER' AND wo = @wo ORDER BY opened_at ASC, qr ASC;",
                r => r.GetString(0), ("@wo", woNum));
            var boxIndex = innerBoxes.IndexOf(openInnerQr);
            var memberCount = checked((int)Sql.ScalarLong(connection,
                "SELECT COUNT(*) FROM packing_units WHERE inner_qr = @qr;", ("@qr", openInnerQr)));
            if (boxIndex >= 0 && memberCount < innerCap)
            {
                var expectedSeq = woStartSeq + (long)boxIndex * innerCap + memberCount;
                nextExpectedUnitSerial = !string.IsNullOrWhiteSpace(woPrefix)
                    ? SerialSequenceRules.FormatSerial(woPrefix, expectedSeq, woDigits)
                    : $"*{SerialSequenceRules.FormatSeq(expectedSeq, woDigits)}";
            }
        }

        var nextExpectedInnerForOuter = string.IsNullOrEmpty(woNum) ? null : Sql.ScalarText(connection, """
            SELECT pb.qr
            FROM packing_boxes pb
            LEFT JOIN packing_inners pi ON pi.inner_qr = pb.qr
            WHERE pb.kind = 'INNER' AND pb.wo = @wo AND pi.inner_qr IS NULL
            ORDER BY pb.opened_at ASC, pb.qr ASC
            LIMIT 1;
            """, ("@wo", woNum));

        return Sql.ReadOne(connection, """
            SELECT COUNT(*) AS ok,COUNT(p.unit_id) AS inner_count,COUNT(i.inner_qr) AS outer_count
            FROM units u JOIN work_orders w ON w.id=u.target_wo_id
            LEFT JOIN packing_units p ON p.unit_id=u.id
            LEFT JOIN packing_inners i ON i.inner_qr=p.inner_qr
            WHERE u.status='OK_FINAL' AND u.target_wo_number=@wo AND u.sku_code=@sku
                AND u.target_client=@client AND w.shipping_reference=@shipping;
            """, r => new
            {
                workOrder = context.ActiveWorkOrderNumber,
                context.TargetQty,
                ok = r.GetInt64(0),
                inner = r.GetInt64(1),
                outer = r.GetInt64(2),
                innerCapacity = innerCap,
                outerCapacity = outerCap,
                expectedInnerBoxes,
                expectedOuterBoxes,
                nextInnerQr,
                nextOuterQr,
                openInnerQr,
                openOuterQr,
                nextExpectedUnitSerial,
                nextExpectedInnerForOuter,
                innerStockAvailable,
                innerStockBound,
                outerStockAvailable,
                outerStockBound,
            },
            ("@wo", context.ActiveWorkOrderNumber), ("@sku", context.SkuCode),
            ("@client", context.WorkOrderClient), ("@shipping", context.ShippingReference))!;
    }
}
