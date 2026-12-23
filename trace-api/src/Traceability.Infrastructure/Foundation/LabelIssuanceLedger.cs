using System.Globalization;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

/// <summary>
/// Catatan penerbitan label yang disimpan DI LUAR file database (append-only).
/// Menjadi lantai (floor) batas tertinggi digit per namespace (NG, INNER, OUTER)
/// sehingga restore backup yang tertinggal tidak menerbitkan ulang ID yang beredar.
///
/// Baris:  {waktuUtc}|{batchId}|{firstSeq}|{lastSeq}|{pelaku}
/// Baris rekonsiliasi memakai batchId "RECONCILE" (NG) atau "RECONCILE:{NAMESPACE}".
/// </summary>
public sealed class LabelIssuanceLedger
{
    private readonly string _path;
    private readonly object _writeGate = new();

    public LabelIssuanceLedger(string path)
    {
        _path = path;
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
    }

    public string Path => _path;
    public bool Exists => File.Exists(_path);

    public long? TryReadHighWater(out string? error) =>
        TryReadHighWater(StockLabelRules.Internal, out error);

    /// <summary>Batas tertinggi yang tercatat untuk namespace tertentu. Null bila berkas belum ada/tidak terbaca.</summary>
    public long? TryReadHighWater(string ns, out string? error)
    {
        var canonical = StockLabelRules.NormalizeNamespace(ns) ?? StockLabelRules.Internal;
        error = null;
        if (!Exists) return null;

        try
        {
            var max = 0L;
            foreach (var line in File.ReadLines(_path))
            {
                if (TryReadEntry(line, out var entryNs, out var lastSeq) &&
                    string.Equals(entryNs, canonical, StringComparison.Ordinal) &&
                    lastSeq > max)
                {
                    max = lastSeq;
                }
            }

            return max;
        }
        catch (IOException exception)
        {
            error = $"Catatan penerbitan {System.IO.Path.GetFileName(_path)} tidak dapat dibaca: {exception.Message}";
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = $"Catatan penerbitan {System.IO.Path.GetFileName(_path)} tidak dapat dibaca: {exception.Message}";
            return null;
        }
    }

    /// <summary>Tambah satu baris penerbitan. Melempar bila berkas gagal ditulis.</summary>
    public void Append(string batchId, long firstSeq, long lastSeq, string actor)
    {
        var line = string.Join('|',
            DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            batchId,
            firstSeq.ToString(CultureInfo.InvariantCulture),
            lastSeq.ToString(CultureInfo.InvariantCulture),
            Sanitize(actor));

        lock (_writeGate)
        {
            File.AppendAllText(_path, line + Environment.NewLine, System.Text.Encoding.UTF8);
        }
    }

    public void AppendReconciliation(string ns, long highWaterSeq, string actor, string note)
    {
        var canonical = StockLabelRules.NormalizeNamespace(ns) ?? StockLabelRules.Internal;
        var marker = canonical == StockLabelRules.Ng ? "RECONCILE" : $"RECONCILE:{canonical}";
        Append(marker, 0, highWaterSeq, string.IsNullOrWhiteSpace(note) ? actor : $"{actor} — {note}");
    }

    private static bool TryReadEntry(string line, out string ns, out long lastSeq)
    {
        ns = StockLabelRules.Internal;
        lastSeq = 0;
        var parts = line.Split('|');
        if (parts.Length < 4) return false;
        ns = NamespaceOfBatchMarker(parts[1]);
        return long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out lastSeq);
    }

    private static string NamespaceOfBatchMarker(string marker)
    {
        var trimmed = marker.Trim();
        if (trimmed.StartsWith("LB-INT-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("RECONCILE:INT", StringComparison.OrdinalIgnoreCase))
            return StockLabelRules.Internal;
        if (trimmed.StartsWith("LB-INNER-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("RECONCILE:INNER", StringComparison.OrdinalIgnoreCase))
            return StockLabelRules.Inner;
        if (trimmed.StartsWith("LB-OUTER-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("RECONCILE:OUTER", StringComparison.OrdinalIgnoreCase))
            return StockLabelRules.Outer;
        return StockLabelRules.Ng;
    }

    private static string Sanitize(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Contains("RECONCILE", StringComparison.OrdinalIgnoreCase))
        {
            text = text.Replace("RECONCILE", "rekonsiliasi", StringComparison.OrdinalIgnoreCase);
        }

        return text.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ');
    }
}
