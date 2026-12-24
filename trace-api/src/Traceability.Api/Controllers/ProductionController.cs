using Microsoft.AspNetCore.Mvc;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Api.Controllers;

/// <summary>
/// Sesi produksi Fase 1: mulai produksi (shift/line/SKU + WO), ganti WO aktif,
/// tambah WO, dan akhiri sesi. Semua operasi terikat akun login — bukan header.
/// </summary>
[Route("api/v1/production")]
public sealed class ProductionController : BaseApiController
{
    private static readonly string[] ManagePermissions =
    [
        PermissionCatalog.ProductionManage,
        PermissionCatalog.AdminMaster,
        PermissionCatalog.AdminAccounts,
    ];

    private readonly IProductionSessionService _production;
    private readonly Infrastructure.Foundation.LabelStore _labels;

    public ProductionController(IConfigService config, IAccountService accounts,
        Infrastructure.Foundation.TraceDbOptions options, IProductionSessionService production,
        Infrastructure.Foundation.LabelStore labels)
        : base(config, accounts, options)
    {
        _production = production;
        _labels = labels;
    }

    public sealed record ActiveWorkOrderRequest(string? Number, string? LineId);

    public sealed record SelectLineRequest(string? LineId);

    /// <summary>Saran kode batch berikutnya (B01, B02, ...) untuk tanggal produksi tertentu.</summary>
    [HttpGet("next-batch")]
    public IActionResult NextBatch([FromQuery] string? date = null)
    {
        RequireCaller(ManagePermissions);
        var targetDate = string.IsNullOrWhiteSpace(date) ? Wib.IsoDate() : date.Trim();
        return Ok(new { date = targetDate, batchCode = _labels.NextSuggestedBatchCode(targetDate) });
    }

    /// <summary>Konteks produksi aktif untuk Line yang diikuti akun login beserta sesi Line aktif.</summary>
    [HttpGet("current")]
    public IActionResult Current()
    {
        var caller = RequireLoggedIn();
        return Ok(_production.GetOverview(caller));
    }

    /// <summary>Pilih Line aktif untuk sesi login saat ini (ditolak jika akun dikunci ke 1 Line).</summary>
    [HttpPut("select-line")]
    public IActionResult SelectLine([FromBody] SelectLineRequest request)
    {
        var caller = RequireLoggedIn();
        return Ok(_production.SelectLine(caller, request.LineId ?? string.Empty));
    }

    /// <summary>Mulai sesi produksi bersama pada Line dengan snapshot master + daftar WO.</summary>
    [HttpPost("start")]
    public IActionResult Start([FromBody] StartProductionInput input)
    {
        var caller = RequireCaller(ManagePermissions);
        return Ok(_production.Start(caller, input));
    }

    /// <summary>Ganti WO aktif pada Line; versi konteks naik sehingga layar berkonteks lama ditolak.</summary>
    [HttpPut("active-work-order")]
    public IActionResult SetActiveWorkOrder([FromBody] ActiveWorkOrderRequest request)
    {
        var caller = RequireCaller(ManagePermissions);
        return Ok(_production.SetActiveWorkOrder(caller, request.Number ?? string.Empty, request.LineId));
    }

    /// <summary>Tambah WO baru ke sesi produksi Line yang sedang berjalan.</summary>
    [HttpPost("work-orders")]
    public IActionResult AddWorkOrder([FromBody] WorkOrderInput input, [FromQuery] string? lineId = null)
    {
        var caller = RequireCaller(ManagePermissions);
        return Ok(_production.AddWorkOrder(caller, input, lineId));
    }

    /// <summary>Akhiri sesi produksi aktif pada Line.</summary>
    [HttpDelete("end")]
    public IActionResult End([FromQuery] string? lineId = null)
    {
        var caller = RequireCaller(ManagePermissions);
        _production.End(caller, lineId);
        return Ok(new { ok = true });
    }
}
