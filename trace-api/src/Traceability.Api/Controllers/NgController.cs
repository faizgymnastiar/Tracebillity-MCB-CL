using Microsoft.AspNetCore.Mvc;
using QRCoder;
using Traceability.Application;
using Traceability.Domain;
using Traceability.Infrastructure.Foundation;

namespace Traceability.Api.Controllers;

/// <summary>
/// Karantina NG → rework → OK akhir (Fase 3). Pencatatan NG/rework memerlukan hak
/// ng.record, scan OK akhir memerlukan scan.unit; pembacaan riwayat menerima salah
/// satu hak tersebut. Tiga operasi tulis mewajibkan sesi produksi aktif dan menolak
/// konteks usang (CONTEXT_STALE) sebelum menyentuh transaksi.
/// </summary>
[Route("api/v1/ng")]
public sealed class NgController : BaseApiController
{
    private readonly INgWorkflowService _service;

    public NgController(IConfigService config, IAccountService accounts,
        TraceDbOptions options, INgWorkflowService service)
        : base(config, accounts, options)
    {
        _service = service;
    }

    // -----------------------------------------------------------------------
    // Baca
    // -----------------------------------------------------------------------

    [HttpGet("summary")]
    public IActionResult Summary([FromQuery] string? stationCode = null)
    {
        var caller = RequireFloorOrHistory();
        return Ok(_service.GetSummary(caller, stationCode));
    }

    public sealed record ScanPreviewInput(string? Value);

    [HttpPost("scan-preview")]
    public IActionResult ScanPreview(ScanPreviewInput input)
    {
        var caller = RequireLoggedIn();
        if (!caller.HasAnyFloorPermission()
            && !caller.Has(PermissionCatalog.PrintManage)
            && !caller.Has(PermissionCatalog.HistoryRead))
        {
            throw FoundationErrors.Forbidden(PermissionCatalog.ScanUnit);
        }

        var value = input.Value?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 500)
            return BadRequest(new { error = "Kode pratinjau harus berisi 1–500 karakter." });

        using var data = QRCodeGenerator.GenerateQrCode(value, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        return File(qr.GetGraphic(6), "image/png");
    }

    /// <summary>Pos QC + defect aktif untuk keluarga SKU sesi pelaku (dropdown server-side).</summary>
    [HttpGet("stations")]
    public IActionResult Stations()
    {
        var caller = RequireFloorOrHistory();
        return Ok(_service.ListStations(caller));
    }

    [HttpGet("units")]
    public IActionResult Units(
        [FromQuery] string? search,
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25)
    {
        RequireFloorOrHistory();
        return Ok(_service.ListUnits(new NgUnitQuery
        {
            Search = search,
            Status = status,
            Page = page,
            PageSize = pageSize,
        }));
    }

    /// <summary>Riwayat lengkap unit: scan station, kejadian NG, repair, dan pairing SN.</summary>
    [HttpGet("units/{unitRef}")]
    public IActionResult Unit(string unitRef)
    {
        RequireFloorOrHistory();
        return Ok(_service.GetUnit(unitRef.Trim()));
    }

    // -----------------------------------------------------------------------
    // Tindakan
    // -----------------------------------------------------------------------

    /// <summary>Catat OK pada satu station inspeksi (mengikat ID Internal di station pertama).</summary>
    [HttpPost("records/station-ok")]
    public IActionResult RecordStationOk([FromBody] RecordStationOkInput input)
    {
        var caller = RequireLoggedIn();
        AssertContextVersionCurrent(caller);
        return Ok(_service.RecordStationOk(caller, input));
    }

    /// <summary>Catat NG pada Pos Scan NG terpisah (izin khusus ng.record).</summary>
    [HttpPost("records/ng")]
    public IActionResult RecordNg([FromBody] RecordNgInput input)
    {
        var caller = RequireCaller(PermissionCatalog.NgRecord);
        AssertContextVersionCurrent(caller);
        return Ok(_service.RecordNg(caller, input));
    }

    /// <summary>Catat repair selesai di Pos Repair (izin khusus repair.record).</summary>
    [HttpPost("records/repair")]
    public IActionResult RecordRepair([FromBody] RecordReworkInput input)
    {
        var caller = RequireCaller(PermissionCatalog.RepairRecord);
        AssertContextVersionCurrent(caller);
        return Ok(_service.RecordRework(caller, input));
    }

    /// <summary>Alias lama untuk repair selesai.</summary>
    [HttpPost("records/rework")]
    public IActionResult RecordRework([FromBody] RecordReworkInput input) => RecordRepair(input);

    /// <summary>Pairing ID Internal + Serial Number PLN pada tahap akhir.</summary>
    [HttpPost("records/ok")]
    public IActionResult RecordOk([FromBody] OkScanInput input)
    {
        var caller = RequireCaller(PermissionCatalog.ScanUnit);
        AssertContextVersionCurrent(caller);
        return Ok(_service.RecordOk(caller, input));
    }

    private CallerPrincipal RequireFloorOrHistory()
    {
        var caller = RequireLoggedIn();
        if (!caller.HasAnyFloorPermission() && !caller.Has(PermissionCatalog.HistoryRead))
        {
            throw FoundationErrors.Forbidden(PermissionCatalog.ScanUnit);
        }
        return caller;
    }
}
