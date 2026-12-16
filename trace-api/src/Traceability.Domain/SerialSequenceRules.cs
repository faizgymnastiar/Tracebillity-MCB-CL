using System.Globalization;

namespace Traceability.Domain;

public static class SerialSequenceRules
{
    public static bool TryParseStartSeq(string? raw, out long startSeq, out int seqDigits, out string error)
    {
        startSeq = 0;
        seqDigits = 0;
        var trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length is < 1 or > 12)
        {
            error = "Running number awal WO wajib 1–12 digit angka.";
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (ch is < '0' or > '9')
            {
                error = "Running number awal WO hanya boleh berisi digit angka 0-9.";
                return false;
            }
        }

        if (!long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out startSeq) || startSeq < 1)
        {
            error = "Running number awal WO harus >= 1.";
            return false;
        }

        seqDigits = trimmed.Length;
        error = string.Empty;
        return true;
    }

    public static string FormatSerial(string prefix, long seq, int digits)
    {
        var num = seq.ToString(CultureInfo.InvariantCulture);
        var padded = num.Length >= digits ? num : num.PadLeft(digits, '0');
        return prefix.Trim().ToUpperInvariant() + padded;
    }

    public static (int InnerBoxes, int OuterBoxes) ComputeExpectedCounts(int targetQty, int innerCapacity, int outerCapacity)
    {
        if (targetQty <= 0 || innerCapacity <= 0 || outerCapacity <= 0)
        {
            return (0, 0);
        }

        var innerBoxes = targetQty / innerCapacity;
        var outerBoxes = (int)Math.Ceiling(innerBoxes / (double)outerCapacity);
        return (innerBoxes, outerBoxes);
    }
}
