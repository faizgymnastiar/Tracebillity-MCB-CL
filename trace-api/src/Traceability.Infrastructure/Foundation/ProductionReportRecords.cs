using System.Globalization;
using System.Data.Common;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

internal static class ProductionReportRecords
{
    internal static List<TraceabilityRecord> Read(DbConnection connection, string? date)
    {
        if (!string.IsNullOrEmpty(date) && Wib.ParseIsoDate(date) is null) return [];

        return Sql.ReadList(connection, """
            WITH scans AS (
                SELECT o.id, o.unit_id, o.occurred_at_utc AS at,
                    CASE WHEN o.mode IN ('REWORK_PAIR', 'REPAIR_PAIR') THEN 'REWORK' ELSE 'OK' END AS category,
                    '' AS station, o.sku_code, o.wo_target_number AS wo, o.client,
                    o.line_code, o.shift_code, o.actor_name, '' AS note
                FROM unit_ok_scans o
                WHERE @date IS NULL OR trace_wib_day(o.occurred_at_utc) = @date
                UNION ALL
                SELECT n.id, n.unit_id, n.occurred_at_utc, 'NG',
                    n.stage_code || ': ' || n.stage_name, n.sku_code, n.wo_origin_number, w.client,
                    n.line_code, n.shift_code, n.actor_name,
                    n.defect_name || CASE WHEN n.note = '' THEN '' ELSE ' — ' || n.note END
                FROM unit_ng_events n
                LEFT JOIN work_orders w ON w.id = n.wo_origin_id
                WHERE @date IS NULL OR trace_wib_day(n.occurred_at_utc) = @date
            )
            SELECT s.id, s.at, s.category, COALESCE(u.serial, u.label_id, ''), s.station,
                s.sku_code, COALESCE(s.wo, ''), COALESCE(s.client, ''),
                s.line_code, s.shift_code, s.actor_name, s.note,
                COALESCE(p.inner_qr, ''), COALESCE(b.outer_qr, '')
            FROM scans s
            JOIN units u ON u.id = s.unit_id
            LEFT JOIN packing_units p ON p.unit_id = u.id
            LEFT JOIN packing_inners b ON b.inner_qr = p.inner_qr
            ORDER BY s.at DESC, s.id DESC
            """, row =>
        {
            var at = DateTimeOffset.Parse(row.GetString(1), CultureInfo.InvariantCulture);
            var category = row.GetString(2);
            return new TraceabilityRecord
            {
                Id = row.GetString(0), IsoDate = Wib.IsoDate(at), DayName = Wib.DayName(at),
                Waktu = Wib.FullTimestamp(at), Category = category, Sn = row.GetString(3),
                Status = category switch { "NG" => "NG", "REWORK" => "OK setelah repair", _ => "OK" },
                Station = row.GetString(4), Sku = row.GetString(5), Wo = row.GetString(6),
                Destination = row.GetString(7), Line = row.GetString(8), Shift = row.GetString(9),
                Operator = row.GetString(10), Keterangan = row.GetString(11),
                InnerBox = row.GetString(12), OuterBox = row.GetString(13),
            };
        }, ("@date", string.IsNullOrEmpty(date) ? null : date));
    }

    internal static DailySummaryResponse Summary(DbConnection connection, string? date)
    {
        var records = Read(connection, date);
        var days = records.GroupBy(record => record.IsoDate).ToDictionary(group => group.Key, group => new DailySummaryRow
        {
            IsoDate = group.Key, DayName = Wib.IsoDateToDayName(group.Key), Total = group.Count(),
            DirectOk = group.Count(record => record.Category == "OK"),
            AfterRework = group.Count(record => record.Category == "REWORK"),
            NgCount = group.Count(record => record.Category == "NG"),
        });

        var boxes = Sql.ReadList(connection, """
            SELECT trace_wib_day(closed_at) AS day, kind, COUNT(*)
            FROM packing_boxes
            WHERE closed_at IS NOT NULL AND (@date IS NULL OR trace_wib_day(closed_at) = @date)
            GROUP BY day, kind
            """, row => (Day: row.GetString(0), Kind: row.GetString(1), Count: Convert.ToInt32(row.GetValue(2))),
            ("@date", string.IsNullOrEmpty(date) ? null : date));
        foreach (var box in boxes)
        {
            if (!days.TryGetValue(box.Day, out var day))
                days[box.Day] = day = new DailySummaryRow { IsoDate = box.Day, DayName = Wib.IsoDateToDayName(box.Day) };
            if (box.Kind == "INNER") day.InnerBoxes = box.Count;
            else day.OuterBoxes = box.Count;
        }

        return new DailySummaryResponse
        {
            Items = days.Values.OrderByDescending(day => day.IsoDate).ToList(),
            TotalDays = days.Count,
            LastSyncAt = TraceHelpers.NowIso(),
        };
    }
}
