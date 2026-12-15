using ClosedXML.Excel;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Infrastructure;

internal static class ProductionReportWorkbook
{
    public static byte[] Build(RecordQuery query, DailySummaryResponse summary,
        IReadOnlyList<ExportColumn> columns, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        using var workbook = new XLWorkbook();
        var recap = workbook.Worksheets.Add("Rekap Harian");
        var details = workbook.Worksheets.Add("Detail Traceability");
        var period = Wib.ParseIsoDate(query.Date)?.ToString("dd/MM/yyyy") ?? "Semua tanggal";
        string[] recapHeaders = ["Tanggal", "Hari", "Total scan", "Direct OK", "OK setelah rework", "NG",
            "Inner ditutup", "Outer ditutup", "Porsi Direct OK"];
        Layout(recap, "LELCO | Rekap Harian", $"Periode WIB: {period} • Semua status", recapHeaders, summary.Items.Count);
        Layout(details, "LELCO | Detail Traceability",
            $"Periode WIB: {period} • Status: {query.Status} • {rows.Count} baris",
            columns.Select(column => column.Label).ToArray(), rows.Count);

        for (var i = 0; i < summary.Items.Count; i++)
        {
            var item = summary.Items[i];
            var row = i + 5;
            if (Wib.ParseIsoDate(item.IsoDate) is { } date)
                recap.Cell(row, 1).Value = date.ToDateTime(TimeOnly.MinValue);
            recap.Cell(row, 2).Value = item.DayName;
            recap.Cell(row, 3).Value = item.Total;
            recap.Cell(row, 4).Value = item.DirectOk;
            recap.Cell(row, 5).Value = item.AfterRework;
            recap.Cell(row, 6).Value = item.NgCount;
            recap.Cell(row, 7).Value = item.InnerBoxes;
            recap.Cell(row, 8).Value = item.OuterBoxes;
            if (item.Total > 0) recap.Cell(row, 9).Value = item.DirectOk / (double)item.Total;
        }
        recap.Column(1).Style.DateFormat.Format = "dd/mm/yyyy";
        recap.Column(9).Style.NumberFormat.Format = "0.0%";
        recap.Columns(1, recapHeaders.Length).Width = 21;

        for (var col = 0; col < columns.Count; col++)
        {
            var key = columns[col].Key;
            details.Column(col + 1).Width = key switch
            {
                "no" => 8, "sn" or "waktu" or "keterangan" => 36, _ => 23,
            };
            for (var i = 0; i < rows.Count; i++)
            {
                var cell = details.Cell(i + 5, col + 1);
                if (key == "no") cell.Value = i + 1;
                else cell.Value = rows[i][col];
            }
        }

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static void Layout(IXLWorksheet sheet, string title, string subtitle,
        IReadOnlyList<string> headers, int count)
    {
        var width = Math.Max(1, headers.Count);
        sheet.Range(1, 1, 1, width).Merge().FirstCell().Value = title;
        sheet.Range(2, 1, 2, width).Merge().FirstCell().Value = subtitle;
        sheet.Row(1).Height = 28;
        sheet.Cell(1, 1).Style.Font.FontSize = 16;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Row(4).Height = 26;
        for (var i = 0; i < headers.Count; i++) sheet.Cell(4, i + 1).Value = headers[i];
        var header = sheet.Range(4, 1, 4, width);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#161B41");
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Font.Bold = true;
        header.Style.Alignment.WrapText = true;
        sheet.SheetView.FreezeRows(4);
        if (count == 0)
        {
            sheet.Range(5, 1, 5, width).Merge().FirstCell().Value = "Tidak ada data pada periode atau filter ini.";
            return;
        }

        var data = sheet.Range(5, 1, 4 + count, width);
        data.Style.Alignment.WrapText = true;
        data.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        for (var row = 6; row <= 4 + count; row += 2)
            sheet.Range(row, 1, row, width).Style.Fill.BackgroundColor = XLColor.FromHtml("#EEF3F8");
        sheet.Range(4, 1, 4 + count, width).SetAutoFilter();
    }
}
