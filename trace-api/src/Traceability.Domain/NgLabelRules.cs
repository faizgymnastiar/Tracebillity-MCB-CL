using System.Globalization;
using System.Text.RegularExpressions;

namespace Traceability.Domain;

/// <summary>
/// Aturan namespace, ID, payload QR, dan ID batch untuk stok label terpisah:
/// NG (unit karantina), INNER (kemasan inner box), dan OUTER (kemasan outer box).
/// </summary>
public static class StockLabelRules
{
    public const string Ng = "NG";
    public const string Inner = "INNER";
    public const string Outer = "OUTER";

    public static readonly string[] AllNamespaces = { Ng, Inner, Outer };

    private static readonly Regex AnyLabelPattern =
        new(@"^(NG|INNER|OUTER)[:\-](?:([1-9][0-9]?P)[:\-])?(\d{6,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PolePattern = new(@"^[1-9][0-9]?P$", RegexOptions.Compiled);

    /// <summary>Kode pole label box (1P, 3P, ...); null bila format tidak sah.</summary>
    public static string? NormalizePole(string? raw)
    {
        var candidate = (raw ?? string.Empty).Trim().ToUpperInvariant();
        return PolePattern.IsMatch(candidate) ? candidate : null;
    }

    /// <summary>Pole yang tertanam di payload INNER/OUTER (mis. INNER:3P:000001), atau string kosong.</summary>
    public static string PoleOf(string? payload) =>
        TryParse(payload, out _, out _, out _, out var canonical) && canonical.Split(':') is { Length: 3 } parts
            ? parts[1]
            : string.Empty;

    public static string? NormalizeNamespace(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Ng;
        var candidate = raw.Trim().ToUpperInvariant();
        return AllNamespaces.Contains(candidate, StringComparer.Ordinal) ? candidate : null;
    }

    public static bool IsKnownNamespace(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) &&
        AllNamespaces.Contains(raw.Trim().ToUpperInvariant(), StringComparer.Ordinal);

    public static string PayloadPrefix(string ns) => RequireNamespace(ns) + ":";

    public static string IdPrefix(string ns) => RequireNamespace(ns) + "-";

    public static string BuildLabelId(string ns, long seq)
    {
        var canonical = RequireNamespace(ns);
        GuardSeq(seq);
        return canonical + "-" + Digits(seq);
    }

    public static string BuildPayload(string ns, long seq, string pole = "")
    {
        var canonical = RequireNamespace(ns);
        GuardSeq(seq);
        if (string.IsNullOrEmpty(pole)) return canonical + ":" + Digits(seq);
        if (canonical == Ng || NormalizePole(pole) is not { } code)
            throw new ArgumentException($"Pole \"{pole}\" tidak berlaku untuk label {canonical}.", nameof(pole));
        return canonical + ":" + code + ":" + Digits(seq);
    }

    public static string BuildBatchId(string ns, long firstSeq)
    {
        var canonical = RequireNamespace(ns);
        GuardSeq(firstSeq);
        return canonical == Ng
            ? "LB-" + Digits(firstSeq)
            : $"LB-{canonical}-{Digits(firstSeq)}";
    }

    public static bool TryParse(
        string? raw,
        out string ns,
        out long seq,
        out string labelId,
        out string payload)
    {
        ns = string.Empty;
        seq = 0;
        labelId = string.Empty;
        payload = string.Empty;

        var match = AnyLabelPattern.Match((raw ?? string.Empty).Trim());
        if (!match.Success ||
            (match.Groups[2].Success && match.Groups[1].Value.Equals(Ng, StringComparison.OrdinalIgnoreCase)) ||
            !long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ||
            parsed <= 0 ||
            parsed > NgLabelRules.MaxSeq)
        {
            return false;
        }

        ns = match.Groups[1].Value.ToUpperInvariant();
        seq = parsed;
        labelId = BuildLabelId(ns, parsed);
        payload = BuildPayload(ns, parsed, match.Groups[2].Success ? match.Groups[2].Value.ToUpperInvariant() : "");
        return true;
    }

    private static string RequireNamespace(string? raw) =>
        NormalizeNamespace(raw)
        ?? throw new ArgumentException($"Namespace label \"{raw}\" tidak didukung.", nameof(raw));

    internal static string Digits(long seq)
    {
        var text = seq.ToString(CultureInfo.InvariantCulture);
        return text.Length >= NgLabelRules.SeqDigits ? text : text.PadLeft(NgLabelRules.SeqDigits, '0');
    }

    internal static void GuardSeq(long seq)
    {
        if (seq <= 0 || seq > NgLabelRules.MaxSeq)
        {
            throw new ArgumentOutOfRangeException(nameof(seq),
                $"Sequence label {seq} di luar rentang 1..{NgLabelRules.MaxSeq}.");
        }
    }
}

/// <summary>
/// Kontrak khusus payload QR label internal NG (Fase 2 & Fase 3, SSOT §4 dan §6).
/// Tetap membatasi validasi ke namespace "NG" agar Scan NG dan OK Akhir tidak menerima QR box.
/// </summary>
public static class NgLabelRules
{
    public const string Namespace = StockLabelRules.Ng;
    public const string PayloadPrefix = "NG:";
    public const string IdPrefix = "NG-";
    public const int SeqDigits = 6;
    public const long MaxSeq = 999_999_999_999L;

    private static readonly Regex PayloadPattern =
        new(@"^NG:(\d{6,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IdPattern =
        new(@"^NG-(\d{6,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string BuildLabelId(long seq) => StockLabelRules.BuildLabelId(Namespace, seq);

    public static string BuildPayload(long seq) => StockLabelRules.BuildPayload(Namespace, seq);

    public static bool TryParsePayload(string? raw, out long seq, out string labelId)
    {
        seq = 0;
        labelId = string.Empty;
        var match = PayloadPattern.Match((raw ?? string.Empty).Trim());
        if (!match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var parsed) || parsed <= 0 || parsed > MaxSeq)
        {
            return false;
        }

        seq = parsed;
        labelId = BuildLabelId(parsed);
        return true;
    }

    public static bool TryParseLabelId(string? raw, out long seq)
    {
        seq = 0;
        var match = IdPattern.Match((raw ?? string.Empty).Trim());
        if (!match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var parsed) || parsed <= 0 || parsed > MaxSeq)
        {
            return false;
        }

        seq = parsed;
        return true;
    }

    public static bool IsInternalLabel(string? raw) => TryParsePayload(raw, out _, out _);

    public static string? NormalizeLabelId(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (IdPattern.IsMatch(text)) return text.ToUpperInvariant();
        return TryParsePayload(text, out _, out var labelId) ? labelId : null;
    }
}

public enum QrPayloadKind
{
    Unknown,
    InternalLabel,
    ProductSerial,
    InnerBox,
    OuterBox,
}

public static class QrClassifier
{
    public static QrPayloadKind Classify(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return QrPayloadKind.Unknown;
        var text = raw.Trim();
        if (NgLabelRules.IsInternalLabel(text)) return QrPayloadKind.InternalLabel;
        if (text.StartsWith("INNER:", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("INNER-", StringComparison.OrdinalIgnoreCase))
            return QrPayloadKind.InnerBox;
        if (text.StartsWith("OUTER:", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("OUTER-", StringComparison.OrdinalIgnoreCase))
            return QrPayloadKind.OuterBox;
        return QrPayloadKind.Unknown;
    }

    public static string MismatchMessage(QrPayloadKind expected, QrPayloadKind actual)
    {
        return $"Payload hasil scan berjenis {Describe(actual)}, kolom ini menerima {Describe(expected)}.";
    }

    public static string Describe(QrPayloadKind kind) => kind switch
    {
        QrPayloadKind.InternalLabel => "QR label internal (NG:)",
        QrPayloadKind.ProductSerial => "QR serial produk",
        QrPayloadKind.InnerBox => "QR inner box (INNER:)",
        QrPayloadKind.OuterBox => "QR outer box (OUTER:)",
        _ => "payload tidak dikenal",
    };
}
