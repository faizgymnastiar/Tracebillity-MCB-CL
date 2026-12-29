using System.Globalization;
using System.Text.RegularExpressions;

namespace Traceability.Domain;

/// <summary>
/// Aturan resmi Nomor Serial Material MCB CL BOSS untuk PLN
/// (berdasarkan SPLN U2.002-1:2020 &amp; Panduan Nomer Serial Material MCB CL BOSS).
/// Format 28 karakter:
/// PLN + [11 digit Kode Material] + [06220 Vendor LELCO] + [2 digit Tahun] + [1 huruf Bulan A-M tanpa I + 2 digit Tanggal] + [4 digit Urut 0001-9999].
/// </summary>
public static class PlnSerialRules
{
    public const string VendorCode = "06220";

    public const string DefaultSnPattern =
        @"^PLN0325000\d{4}06220\d{2}[A-HJ-M](?:0[1-9]|[12]\d|3[01])(?!0000)\d{4}$";

    private static readonly char[] MonthCodes =
        { 'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'J', 'K', 'L', 'M' };

    private static readonly Regex BatchCodePattern =
        new(@"^B(\d{2,3})$", RegexOptions.Compiled);

    /// <summary>
    /// Normalisasi kode material PLN: terima 11 digit ("03250000102"),
    /// dengan awalan "PLN" ("PLN03250000102"), atau 7 digit ("3250102" → "03250000102").
    /// </summary>
    public static string? NormalizePlnMaterialCode(string? raw)
    {
        var text = (raw ?? string.Empty).Trim().ToUpperInvariant();
        if (text.StartsWith("PLN", StringComparison.Ordinal))
        {
            text = text[3..];
        }

        if (text.Length == 0) return null;
        foreach (var ch in text)
        {
            if (ch is < '0' or > '9') return null;
        }

        if (text.Length == 11 && text.StartsWith("0325", StringComparison.Ordinal))
        {
            return text;
        }

        if (text.Length == 7 && text.StartsWith("325", StringComparison.Ordinal))
        {
            return $"0{text[..3]}000{text[3..]}";
        }

        return null;
    }

    public static char MonthLetter(int month)
    {
        if (month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(month), "Bulan harus 1..12.");
        }

        return MonthCodes[month - 1];
    }

    /// <summary>Kode batch 3 karakter PLN: 1 huruf bulan (A-M tanpa I) + 2 digit tanggal (mis. M24).</summary>
    public static string BuildPlnDateBatch(DateOnly date) =>
        $"{MonthLetter(date.Month)}{date.Day:D2}";

    /// <summary>Stamp tanggal 6 digit YYMMDD untuk ID Internal &amp; Box (mis. 261224).</summary>
    public static string BuildDateStamp6(DateOnly date) =>
        date.ToString("yyMMdd", CultureInfo.InvariantCulture);

    /// <summary>Batch Web 2 mulai B51; B01..B50 dipakai Web 1 agar nomor label kedua web tidak kembar.</summary>
    public const int MinBatchNumber = 51;

    public const string BatchCodeRuleText = "Kode batch Web 2 harus B51..B999 (B01..B50 dipakai Web 1).";

    /// <summary>Normalisasi kode batch produksi ("51"/"B51" → "B51").</summary>
    public static string? NormalizeBatchCode(string? raw)
    {
        var text = (raw ?? string.Empty).Trim().ToUpperInvariant();
        if (text.Length == 0) return null;

        if (!text.StartsWith('B'))
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var num) || num is < MinBatchNumber or > 999)
            {
                return null;
            }
            return num >= 100 ? $"B{num:D3}" : $"B{num:D2}";
        }

        var tail = text[1..];
        if (!int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed is < MinBatchNumber or > 999)
        {
            return null;
        }

        var normalized = parsed >= 100 ? $"B{parsed:D3}" : $"B{parsed:D2}";
        return BatchCodePattern.IsMatch(normalized) ? normalized : null;
    }

    /// <summary>Bangun prefix 24 karakter Serial Number PLN (tanpa 4 digit nomor urut).</summary>
    public static string BuildSerialPrefix(string plnCode11, DateOnly productionDate)
    {
        var code = NormalizePlnMaterialCode(plnCode11)
            ?? throw new ArgumentException("Kode material PLN tidak valid.", nameof(plnCode11));
        var yy = (productionDate.Year % 100).ToString("D2", CultureInfo.InvariantCulture);
        return $"PLN{code}{VendorCode}{yy}{BuildPlnDateBatch(productionDate)}";
    }
}
