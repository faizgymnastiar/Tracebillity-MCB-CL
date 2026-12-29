using QRCoder;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

public sealed class UsbPrintService(TraceDb db, LabelStore labels)
{
    /// <summary>Gulungan 20x10 mm. Nama "INT" sama dengan Web 1 agar satu aplikasi cetak melayani kedua web.</summary>
    private const string SmallRoll = "INT";

    public static string NormalizeRoll(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().ToUpperInvariant();
        return value switch
        {
            "INT" or "NG" or "INTERNAL" => SmallRoll,
            "INNER" => StockLabelRules.Inner,
            "OUTER" => StockLabelRules.Outer,
            _ => throw FoundationErrors.BadRequest("USB_ROLL",
                $"Jenis gulungan \"{raw}\" tidak valid. Gunakan INT, INNER, atau OUTER."),
        };
    }

    public object Status(string jobId)
    {
        using var connection = db.OpenConnection();
        return Sql.ReadOne(connection, """
            SELECT state,claimed_at,reported_at FROM usb_print_dispatch WHERE job_id=@job;
            """, r => new { State = r.GetString(0), ClaimedAt = r.GetString(1),
                ReportedAt = Sql.NullableText(r, "reported_at") }, ("@job", jobId))
            ?? (object)new { State = "PENDING" };
    }

    public object QueueSummary(string? roll)
    {
        var filterRoll = string.IsNullOrWhiteSpace(roll) ? null : NormalizeRoll(roll);
        using var connection = db.OpenConnection();
        var rows = Sql.ReadList(connection, """
            SELECT pj.id, pj.batch_id, lb.namespace, lb.pole_code, pj.quantity,
                   lb.work_order_number, lb.production_date, lb.batch_code,
                   pj.requested_by_name, pj.requested_at_utc
            FROM print_jobs pj
            JOIN label_batches lb ON lb.id = pj.batch_id
            LEFT JOIN usb_print_dispatch d ON d.job_id = pj.id
            WHERE pj.channel = 'DIRECT_PRINTER'
              AND pj.status = 'EXPORTED'
              AND d.job_id IS NULL
            ORDER BY pj.requested_at_utc ASC;
            """, r => new
        {
            JobId = r.GetString(0),
            BatchId = r.GetString(1),
            Roll = NormalizeRoll(r.GetString(2)),
            Pole = Sql.NullableText(r, "pole_code") ?? string.Empty,
            Quantity = r.GetInt32(4),
            WorkOrderNumber = Sql.NullableText(r, "work_order_number") ?? string.Empty,
            ProductionDate = Sql.NullableText(r, "production_date") ?? string.Empty,
            BatchCode = Sql.NullableText(r, "batch_code") ?? string.Empty,
            RequestedByName = r.GetString(8),
            RequestedAtUtc = r.GetString(9),
        });

        var pendingCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [SmallRoll] = rows.Count(x => x.Roll == SmallRoll),
            [StockLabelRules.Inner] = rows.Count(x => x.Roll == StockLabelRules.Inner),
            [StockLabelRules.Outer] = rows.Count(x => x.Roll == StockLabelRules.Outer),
        };

        var filtered = filterRoll is null
            ? rows
            : rows.Where(x => x.Roll == filterRoll).ToList();

        return new
        {
            PendingCounts = pendingCounts,
            Jobs = filtered,
        };
    }

    public object ClaimNext(string? roll, string actor)
    {
        var canonicalRoll = NormalizeRoll(roll);
        List<string> candidates;
        using (var connection = db.OpenConnection())
        {
            var nsCondition = canonicalRoll == SmallRoll
                ? "lb.namespace IN ('INT','NG')"
                : "lb.namespace = @ns";
            candidates = Sql.ReadList(connection, $"""
                SELECT pj.id
                FROM print_jobs pj
                JOIN label_batches lb ON lb.id = pj.batch_id
                LEFT JOIN usb_print_dispatch d ON d.job_id = pj.id
                WHERE pj.channel = 'DIRECT_PRINTER'
                  AND pj.status = 'EXPORTED'
                  AND d.job_id IS NULL
                  AND {nsCondition}
                ORDER BY pj.requested_at_utc ASC
                LIMIT 10;
                """, r => r.GetString(0), ("@ns", canonicalRoll));
        }

        foreach (var jobId in candidates)
        {
            try
            {
                return new { Job = Claim(jobId, actor) };
            }
            catch (FoundationException ex) when (ex.Code == "USB_ALREADY_DISPATCHED")
            {
                // Job diambil worker lain secara paralel; lanjut ke kandidat berikutnya.
            }
        }

        return new { Job = (object?)null };
    }

    public object CancelPending(string jobId, string actor)
    {
        using var connection = db.OpenConnection();
        using var transaction = Sql.BeginWrite(connection);
        var updated = Sql.ExecuteCount(connection, """
            UPDATE print_jobs
            SET status = 'FAILED',
                confirmed_at_utc = @now,
                note = 'Dibatalkan dari antrean Argox'
            WHERE id = @job
              AND channel = 'DIRECT_PRINTER'
              AND status = 'EXPORTED'
              AND NOT EXISTS (SELECT 1 FROM usb_print_dispatch d WHERE d.job_id = print_jobs.id);
            """, ("@job", jobId), ("@now", DateTimeOffset.UtcNow.ToString("O")));
        if (updated != 1)
        {
            throw FoundationErrors.Conflict("USB_CANNOT_CANCEL",
                "Job sudah diambil printer atau tidak lagi berada di antrean tunggu.");
        }
        transaction.Commit();
        return new { JobId = jobId, State = "CANCELLED", Actor = actor };
    }

    public object Claim(string jobId, string actor)
    {
        var job = labels.FindJob(jobId);
        if (job is null || job.Channel != "DIRECT_PRINTER")
            throw FoundationErrors.NotFound("Job cetak USB tidak ditemukan.");

        using var generator = new QRCodeGenerator();
        var jobLabels = labels.JobLabels(jobId);
        var pages = jobLabels.Select(label =>
        {
            using var qr = generator.CreateQrCode(label.Payload, QRCodeGenerator.ECCLevel.M);
            return new
            {
                label.Id,
                label.Payload,
                Caption = StockLabelRules.FormatQrCaption(label.Payload),
                Rows = qr.ModuleMatrix.Select(row =>
                    string.Concat(row.Cast<bool>().Select(dark => dark ? '1' : '0'))).ToArray(),
            };
        }).ToArray();
        var ns = jobLabels.Select(l => l.Namespace).Distinct().SingleOrDefault() ?? "NG";
        var pole = jobLabels.Select(l => StockLabelRules.PoleOf(l.Payload)).Distinct().SingleOrDefault() ?? "";
        if (pages.Length != job.Quantity)
            throw FoundationErrors.Conflict("USB_JOB_INVALID", "Isi job cetak tidak lengkap.");

        using var connection = db.OpenConnection();
        var inserted = Sql.ExecuteCount(connection, """
            INSERT INTO usb_print_dispatch (job_id,actor_id,state,claimed_at)
            SELECT id,@actor,'CLAIMED',@now FROM print_jobs
            WHERE id=@job AND channel='DIRECT_PRINTER' AND status='EXPORTED'
            ON CONFLICT(job_id) DO NOTHING;
            """, ("@job", jobId), ("@actor", actor), ("@now", DateTimeOffset.UtcNow.ToString("O")));
        if (inserted != 1)
            throw FoundationErrors.Conflict("USB_ALREADY_DISPATCHED", "Job sudah diambil atau ditutup. Periksa hasil sebelum mencetak ulang.");
        return new { JobId = jobId, BatchId = job.BatchId, Quantity = job.Quantity, Namespace = ns, Pole = pole, Pages = pages };
    }

    public object Report(string jobId, string actor, string state)
    {
        if (state is not ("SPOOLED" or "FAILED" or "UNKNOWN"))
            throw FoundationErrors.BadRequest("USB_STATE", "Status cetak USB tidak valid.");
        using var connection = db.OpenConnection();
        var updated = Sql.ExecuteCount(connection, """
            UPDATE usb_print_dispatch SET state=@state,reported_at=@now
            WHERE job_id=@job AND actor_id=@actor AND state='CLAIMED';
            """, ("@state", state), ("@now", DateTimeOffset.UtcNow.ToString("O")),
            ("@job", jobId), ("@actor", actor));
        if (updated != 1 && Sql.ScalarLong(connection, """
            SELECT COUNT(*) FROM usb_print_dispatch WHERE job_id=@job AND actor_id=@actor AND state=@state;
            """, ("@job", jobId), ("@actor", actor), ("@state", state)) == 0)
            throw FoundationErrors.Conflict("USB_NOT_CLAIMED", "Job belum diambil oleh akun ini.");
        return Status(jobId);
    }
}
