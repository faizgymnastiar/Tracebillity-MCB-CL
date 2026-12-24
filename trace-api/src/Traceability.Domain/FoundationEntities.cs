using System.Text.RegularExpressions;

namespace Traceability.Domain;

/// <summary>Status umum master/akun. Penonaktifan hanya memengaruhi pilihan baru.</summary>
public static class EntityStatus
{
    public const string Active = "ACTIVE";
    public const string Inactive = "INACTIVE";

    public static string Normalize(string? value)
    {
        return string.Equals(value, Inactive, StringComparison.OrdinalIgnoreCase) ? Inactive : Active;
    }
}

/// <summary>
/// Hak operasi terpisah (SSOT §3). Satu akun dapat memegang beberapa hak sekaligus
/// sehingga satu operator bisa menjalankan keempat pos scan.
/// </summary>
public static class PermissionCatalog
{
    public const string ProductionManage = "production.manage";
    public const string StationAll = "station.all";
    public const string StationPrefix = "station:";
    public const string RepairRecord = "repair.record";
    public const string ScanUnit = "scan.unit";
    public const string ScanInner = "scan.inner";
    public const string ScanOuter = "scan.outer";
    public const string NgRecord = "ng.record";
    public const string PrintManage = "print.manage";
    public const string HistoryRead = "history.read";
    public const string AdminMaster = "admin.master";
    public const string AdminAccounts = "admin.accounts";

    private static readonly Regex StationPermissionPattern =
        new(@"^station:([A-Za-z0-9_-]{2,24})$", RegexOptions.Compiled);

    public static readonly string[] SelectableBase =
    {
        ProductionManage, StationAll, NgRecord, RepairRecord, ScanUnit, ScanInner, ScanOuter,
        PrintManage, HistoryRead, AdminMaster, AdminAccounts,
    };

    public static readonly string[] All =
    {
        ProductionManage, StationAll, NgRecord, RepairRecord, ScanUnit, ScanInner, ScanOuter,
        PrintManage, HistoryRead, AdminMaster, AdminAccounts,
    };

    public static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        [ProductionManage] = "Kelola Sesi Produksi & WO Line",
        [StationAll] = "Scan OK Semua Station Inspeksi",
        [NgRecord] = "Operator Pos Scan NG",
        [RepairRecord] = "Operator Pos Repair Unit",
        [ScanUnit] = "Final Station Inspection (Pairing ID & SN PLN)",
        [ScanInner] = "Scan Packing Inner Box",
        [ScanOuter] = "Scan Packing Outer Box",
        [PrintManage] = "Generate & Cetak ID (Internal / Box)",
        [HistoryRead] = "Baca Riwayat & Laporan",
        [AdminMaster] = "Kelola Master Produksi",
        [AdminAccounts] = "Kelola Akun & Izin",
    };

    /// <summary>Hak produksi inti: station, pos NG, repair, pairing SN, inner, dan outer.</summary>
    public static readonly string[] CoreScan =
    {
        StationAll, NgRecord, RepairRecord, ScanUnit, ScanInner, ScanOuter,
    };

    /// <summary>Hak bawaan untuk akun admin yang diprovisioning.</summary>
    public static readonly string[] AdminDefaults =
    {
        ProductionManage, StationAll, NgRecord, RepairRecord, ScanUnit, ScanInner, ScanOuter,
        PrintManage, HistoryRead, AdminMaster, AdminAccounts,
    };

    public static string StationPermission(string stageCode) =>
        $"{StationPrefix}{stageCode.Trim().ToUpperInvariant()}";

    public static bool TryParseStationPermission(string? value, out string stageCode)
    {
        stageCode = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var match = StationPermissionPattern.Match(value.Trim());
        if (!match.Success) return false;
        stageCode = match.Groups[1].Value.ToUpperInvariant();
        return true;
    }

    public static string? NormalizeOne(string? permission)
    {
        var trimmed = (permission ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        if (TryParseStationPermission(trimmed, out var stageCode))
        {
            return StationPermission(stageCode);
        }

        return All.Contains(trimmed, StringComparer.Ordinal) ? trimmed : null;
    }

    public static bool IsKnown(string? permission) => NormalizeOne(permission) is not null;

    public static List<string> NormalizeMany(IEnumerable<string>? values)
    {
        return (values ?? Enumerable.Empty<string>())
            .Select(NormalizeOne)
            .Where(item => item is not null)
            .Select(item => item!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToList();
    }
}

public sealed class AccountRecord
{
    public string Id { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Status { get; set; } = EntityStatus.Active;
    public bool MustChangePassword { get; set; }
    public string? AssignedLineId { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public List<string> Permissions { get; set; } = new();
}

/// <summary>Sesi login server-side: token disimpan sebagai hash, dapat diakhiri/di-revoke.</summary>
public sealed class AuthSessionRecord
{
    public string Id { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string? SelectedLineId { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string ExpiresAtUtc { get; set; } = string.Empty;
    public string LastSeenAtUtc { get; set; } = string.Empty;
    public string? RevokedAtUtc { get; set; }
}

public sealed class FamilyRecord
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = EntityStatus.Active;
}

public sealed class PoleRecord
{
    public string Id { get; set; } = string.Empty;
    public string FamilyId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int PoleCount { get; set; }
    public int InnerCapacity { get; set; }
    public int OuterCapacity { get; set; }
    public string Status { get; set; } = EntityStatus.Active;
}

public sealed class SkuRecord
{
    public string Id { get; set; } = string.Empty;
    public string FamilyId { get; set; } = string.Empty;
    public string PoleId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PlnCode { get; set; } = string.Empty;
    public string Status { get; set; } = EntityStatus.Active;
}

public sealed class ShiftRecord
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = EntityStatus.Active;
}

public sealed class LineRecord
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = EntityStatus.Active;
}

public sealed class StageRecord
{
    public string Id { get; set; } = string.Empty;
    public string FamilyId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Seq { get; set; }
    public string Status { get; set; } = EntityStatus.Active;
    public List<DefectRecord> Defects { get; set; } = new();
}

/// <summary>
/// Satu baris = satu pilihan defect dengan ID tersendiri, walau kode grup (DF-xx) berulang
/// dalam satu pos (SSOT §2).
/// </summary>
public sealed class DefectRecord
{
    public string Id { get; set; } = string.Empty;
    public string StageId { get; set; } = string.Empty;
    public string GroupCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = EntityStatus.Active;
}

public sealed class WorkOrderRecord
{
    public string Id { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string Client { get; set; } = string.Empty;
    public string ShippingReference { get; set; } = string.Empty;
    public int TargetQty { get; set; }
    public string SerialPrefix { get; set; } = string.Empty;
    public long StartSeq { get; set; } = 1;
    public int SeqDigits { get; set; } = 4;
    public string ProductionDate { get; set; } = string.Empty;
    public string BatchCode { get; set; } = string.Empty;
    public string? IntBatchId { get; set; }
    public string? InnerBatchId { get; set; }
    public string? OuterBatchId { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
}

/// <summary>
/// Sesi produksi harian operator. Nama/kode shift, line, SKU, dan keluarga disnapshot
/// saat sesi dibuat agar perubahan master tidak mengubah konteks transaksi historis.
/// </summary>
public sealed class ProductionSessionRecord
{
    public string Id { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string OperatorName { get; set; } = string.Empty;
    public string ShiftId { get; set; } = string.Empty;
    public string LineId { get; set; } = string.Empty;
    public string SkuId { get; set; } = string.Empty;
    public string ShiftCode { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public string LineCode { get; set; } = string.Empty;
    public string LineName { get; set; } = string.Empty;
    public string SkuCode { get; set; } = string.Empty;
    public string SkuName { get; set; } = string.Empty;
    public string FamilyCode { get; set; } = string.Empty;
    public string PoleId { get; set; } = string.Empty;
    public string PoleCode { get; set; } = string.Empty;
    public string PoleName { get; set; } = string.Empty;
    public int InnerCapacity { get; set; } = 12;
    public int OuterCapacity { get; set; } = 10;
    public string? ActiveWorkOrderId { get; set; }
    public int ContextVersion { get; set; } = 1;
    public string StartedAtUtc { get; set; } = string.Empty;
    public string? EndedAtUtc { get; set; }
    public List<WorkOrderRecord> WorkOrders { get; set; } = new();
}
