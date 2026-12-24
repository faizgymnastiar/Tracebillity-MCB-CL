using System.Globalization;
using System.Text.RegularExpressions;

namespace Traceability.Domain;

/// <summary>
/// Aturan namespace, ID, payload QR, dan ID batch untuk stok label terpisah:
/// INT (ID Internal unit), INNER (kemasan inner box), dan OUTER (kemasan outer box).
/// Namespace NG tetap didukung untuk rekaman historis.
/// </summary>
public static class StockLabelRules
{
    public const string Internal = "INT";
    public const string Ng = "NG";
    public const string Inner = "INNER";
    public const string Outer = "OUTER";

    public static readonly string[] AllNamespaces = { Internal, Inner, Outer };

    private static readonly Regex AnyLabelPattern =
        new(@"^(INT|NG|INNER|OUTER)[:\-](?:([1-9][0-9]?P)[:\-])?(\d{6,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DatedUnitLabelPattern =
        new(@"^(INT|NG)[:\-](\d{6})[:\-](B\d{2,3})[:\-](\d{4,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DatedBoxLabelPattern =
        new(@"^(INNER|OUTER)[:\-]([1-9][0-9]?P)[:\-](\d{6})[:\-](B\d{2,3})[:\-](\d{4,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PolePattern = new(@"^[1-9][0-9]?P$", RegexOptions.Compiled);

    /// <summary>Kode pole label box (1P, 3P, ...); null bila format tidak sah.</summary>
    public static string? NormalizePole(string? raw)
    {
        var candidate = (raw ?? string.Empty).Trim().ToUpperInvariant();
        return PolePattern.IsMatch(candidate) ? candidate : null;
    }

    /// <summary>Pole yang tertanam di payload INNER/OUTER (mis. INNER:3P:000001 atau INNER:3P:261224:B01:0001), atau string kosong.</summary>
    public static string PoleOf(string? payload)
    {
        if (!TryParse(payload, out var ns, out _, out _, out var canonical)) return string.Empty;
        if (ns is not (Inner or Outer)) return string.Empty;
        var parts = canonical.Split(':');
        return parts.Length >= 3 && NormalizePole(parts[1]) is { } pole ? pole : string.Empty;
    }

    public static string? NormalizeNamespace(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Internal;
        var candidate = raw.Trim().ToUpperInvariant();
        if (candidate == "INTERNAL") candidate = Internal;
        if (candidate == Ng) return Ng;
        return AllNamespaces.Contains(candidate, StringComparer.Ordinal) ? candidate : null;
    }

    public static bool IsKnownNamespace(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && NormalizeNamespace(raw) is not null;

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
        if (canonical is Internal or Ng || NormalizePole(pole) is not { } code)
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

    public static string BuildDatedBatchId(string ns, string dateStamp6, string batchCode)
    {
        var canonical = RequireNamespace(ns);
        return $"LB-{canonical}-{dateStamp6.Trim()}-{batchCode.Trim().ToUpperInvariant()}";
    }

    public static string BuildDatedLabelId(string ns, string dateStamp6, string batchCode, long batchSeq, string pole = "")
    {
        var canonical = RequireNamespace(ns);
        GuardSeq(batchSeq);
        var seqText = BatchDigits(batchSeq);
        var stamp = dateStamp6.Trim();
        var batch = batchCode.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(pole)) return $"{canonical}-{stamp}-{batch}-{seqText}";
        if (canonical is Internal or Ng || NormalizePole(pole) is not { } code)
            throw new ArgumentException($"Pole \"{pole}\" tidak berlaku untuk label {canonical}.", nameof(pole));
        return $"{canonical}-{code}-{stamp}-{batch}-{seqText}";
    }

    public static string BuildDatedPayload(string ns, string dateStamp6, string batchCode, long batchSeq, string pole = "")
    {
        var canonical = RequireNamespace(ns);
        GuardSeq(batchSeq);
        var seqText = BatchDigits(batchSeq);
        var stamp = dateStamp6.Trim();
        var batch = batchCode.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(pole)) return $"{canonical}:{stamp}:{batch}:{seqText}";
        if (canonical is Internal or Ng || NormalizePole(pole) is not { } code)
            throw new ArgumentException($"Pole \"{pole}\" tidak berlaku untuk label {canonical}.", nameof(pole));
        return $"{canonical}:{code}:{stamp}:{batch}:{seqText}";
    }

    public static string FormatQrCaption(string? payloadOrId)
    {
        var trimmed = (payloadOrId ?? string.Empty).Trim();
        var datedBox = DatedBoxLabelPattern.Match(trimmed);
        if (datedBox.Success)
        {
            return $"{datedBox.Groups[3].Value}-{datedBox.Groups[4].Value.ToUpperInvariant()} • {datedBox.Groups[5].Value}";
        }

        var datedUnit = DatedUnitLabelPattern.Match(trimmed);
        if (datedUnit.Success)
        {
            return $"{datedUnit.Groups[2].Value}-{datedUnit.Groups[3].Value.ToUpperInvariant()} • {datedUnit.Groups[4].Value}";
        }

        return trimmed;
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

        var trimmed = (raw ?? string.Empty).Trim();
        var datedBox = DatedBoxLabelPattern.Match(trimmed);
        if (datedBox.Success &&
            long.TryParse(datedBox.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var boxSeq) &&
            boxSeq is > 0 and <= NgLabelRules.MaxSeq)
        {
            ns = datedBox.Groups[1].Value.ToUpperInvariant();
            var pole = datedBox.Groups[2].Value.ToUpperInvariant();
            var stamp = datedBox.Groups[3].Value;
            var batch = datedBox.Groups[4].Value.ToUpperInvariant();
            seq = boxSeq;
            labelId = $"{ns}-{pole}-{stamp}-{batch}-{datedBox.Groups[5].Value}";
            payload = $"{ns}:{pole}:{stamp}:{batch}:{datedBox.Groups[5].Value}";
            return true;
        }

        var datedUnit = DatedUnitLabelPattern.Match(trimmed);
        if (datedUnit.Success &&
            long.TryParse(datedUnit.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var unitSeq) &&
            unitSeq is > 0 and <= NgLabelRules.MaxSeq)
        {
            ns = datedUnit.Groups[1].Value.ToUpperInvariant();
            var stamp = datedUnit.Groups[2].Value;
            var batch = datedUnit.Groups[3].Value.ToUpperInvariant();
            seq = unitSeq;
            labelId = $"{ns}-{stamp}-{batch}-{datedUnit.Groups[4].Value}";
            payload = $"{ns}:{stamp}:{batch}:{datedUnit.Groups[4].Value}";
            return true;
        }

        var match = AnyLabelPattern.Match(trimmed);
        if (!match.Success ||
            (match.Groups[2].Success &&
             (match.Groups[1].Value.Equals(Internal, StringComparison.OrdinalIgnoreCase) ||
              match.Groups[1].Value.Equals(Ng, StringComparison.OrdinalIgnoreCase))) ||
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

    internal static string BatchDigits(long seq)
    {
        var text = seq.ToString(CultureInfo.InvariantCulture);
        return text.Length >= 4 ? text : text.PadLeft(4, '0');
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
/// Kontrak khusus payload QR ID Internal unit (INT:000001; kompatibel dengan NG:000001 historis).
/// </summary>
public static class NgLabelRules
{
    public const string Namespace = StockLabelRules.Internal;
    public const string PayloadPrefix = "INT:";
    public const string IdPrefix = "INT-";
    public const int SeqDigits = 6;
    public const long MaxSeq = 999_999_999_999L;

    private static readonly Regex PayloadPattern =
        new(@"^(INT|NG):(\d{6,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IdPattern =
        new(@"^(INT|NG)-(\d{6,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DatedPayloadPattern =
        new(@"^(INT|NG):(\d{6}):(B\d{2,3}):(\d{4,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DatedIdPattern =
        new(@"^(INT|NG)-(\d{6})-(B\d{2,3})-(\d{4,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string BuildLabelId(long seq) => StockLabelRules.BuildLabelId(Namespace, seq);

    public static string BuildPayload(long seq) => StockLabelRules.BuildPayload(Namespace, seq);

    public static bool TryParsePayload(string? raw, out long seq, out string labelId)
    {
        seq = 0;
        labelId = string.Empty;
        var trimmed = (raw ?? string.Empty).Trim();
        var dated = DatedPayloadPattern.Match(trimmed);
        if (dated.Success && long.TryParse(dated.Groups[4].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var datedSeq) && datedSeq is > 0 and <= MaxSeq)
        {
            seq = datedSeq;
            labelId = $"{dated.Groups[1].Value.ToUpperInvariant()}-{dated.Groups[2].Value}-{dated.Groups[3].Value.ToUpperInvariant()}-{dated.Groups[4].Value}";
            return true;
        }

        var match = PayloadPattern.Match(trimmed);
        if (!match.Success || !long.TryParse(match.Groups[2].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var parsed) || parsed <= 0 || parsed > MaxSeq)
        {
            return false;
        }

        seq = parsed;
        labelId = StockLabelRules.BuildLabelId(match.Groups[1].Value.ToUpperInvariant(), parsed);
        return true;
    }

    public static bool TryParseLabelId(string? raw, out long seq)
    {
        seq = 0;
        var trimmed = (raw ?? string.Empty).Trim();
        var dated = DatedIdPattern.Match(trimmed);
        if (dated.Success && long.TryParse(dated.Groups[4].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var datedSeq) && datedSeq is > 0 and <= MaxSeq)
        {
            seq = datedSeq;
            return true;
        }

        var match = IdPattern.Match(trimmed);
        if (!match.Success || !long.TryParse(match.Groups[2].Value, NumberStyles.None,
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
        if (DatedIdPattern.IsMatch(text)) return text.ToUpperInvariant();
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
        QrPayloadKind.InternalLabel => "QR ID Internal (INT:)",
        QrPayloadKind.ProductSerial => "QR serial produk",
        QrPayloadKind.InnerBox => "QR inner box (INNER:)",
        QrPayloadKind.OuterBox => "QR outer box (OUTER:)",
        _ => "payload tidak dikenal",
    };
}
