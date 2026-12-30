using System.Globalization;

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

    /// <summary>Nomor urut serial selalu 4 digit (0001-9999).</summary>
    public const int SeqDigits = 4;
    public const long MaxSeq = 9999;

    public const string DefaultSnPattern =
        @"^PLN0325000\d{4}06220\d{2}[A-HJ-M](?:0[1-9]|[12]\d|3[01])(?!0000)\d{4}$";

    private static readonly char[] MonthCodes =
        { 'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'J', 'K', 'L', 'M' };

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

    /// <summary>Tahun + batch pada ID internal dan stiker box, sama dengan yang ada di serial PLN (mis. 26M24).</summary>
    public static string BuildYearBatch(DateOnly date) =>
        (date.Year % 100).ToString("D2", CultureInfo.InvariantCulture) + BuildPlnDateBatch(date);

    /// <summary>Bangun prefix 24 karakter Serial Number PLN (tanpa 4 digit nomor urut).</summary>
    public static string BuildSerialPrefix(string plnCode11, DateOnly productionDate)
    {
        var code = NormalizePlnMaterialCode(plnCode11)
            ?? throw new ArgumentException("Kode material PLN tidak valid.", nameof(plnCode11));
        return $"PLN{code}{VendorCode}{BuildYearBatch(productionDate)}";
    }
}
