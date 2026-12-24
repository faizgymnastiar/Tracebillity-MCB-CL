using Microsoft.AspNetCore.Mvc;
using Traceability.Application;
using Traceability.Domain;
using Traceability.Infrastructure.Foundation;

namespace Traceability.Api.Controllers;

[Route("api/v1/labels/print-jobs/{jobId}/usb")]
public sealed class UsbPrintController(IConfigService config, IAccountService accounts, TraceDbOptions options,
    UsbPrintService printer, IConfiguration configuration) : BaseApiController(config, accounts, options)
{
    public sealed record ReportInput(string? State);
    public sealed record ClaimNextInput(string? Roll);

    private static readonly string[] ManagePermissions =
    [
        PermissionCatalog.PrintManage,
        PermissionCatalog.ProductionManage,
    ];

    private static readonly string[] ReadPermissions =
    [
        PermissionCatalog.PrintManage,
        PermissionCatalog.ProductionManage,
        PermissionCatalog.HistoryRead,
    ];

    [HttpGet]
    public IActionResult Status(string jobId)
    {
        RequireCaller(ReadPermissions);
        return Ok(printer.Status(jobId));
    }

    [HttpPost("claim")]
    public IActionResult Claim(string jobId)
    {
        var caller = RequireCaller(ManagePermissions);
        if (!configuration.GetValue("Trace:UsbPrint:Enabled", true))
            throw FoundationErrors.Conflict("USB_DISABLED", "Cetak USB belum diaktifkan. Gunakan NiceLabel.");
        return Ok(printer.Claim(jobId, caller.AccountId));
    }

    [HttpPost("report")]
    public IActionResult Report(string jobId, ReportInput input)
    {
        var caller = RequireCaller(ManagePermissions);
        return Ok(printer.Report(jobId, caller.AccountId, input.State ?? ""));
    }

    [HttpPost("cancel")]
    public IActionResult Cancel(string jobId)
    {
        var caller = RequireCaller(ManagePermissions);
        return Ok(printer.CancelPending(jobId, caller.AccountId));
    }

    [HttpGet("/api/v1/labels/usb-queue")]
    public IActionResult Queue([FromQuery] string? roll)
    {
        RequireCaller(ReadPermissions);
        return Ok(printer.QueueSummary(roll));
    }

    [HttpPost("/api/v1/labels/usb-queue/claim-next")]
    public IActionResult ClaimNext([FromBody] ClaimNextInput input)
    {
        var caller = RequireCaller(ManagePermissions);
        if (!configuration.GetValue("Trace:UsbPrint:Enabled", true))
            throw FoundationErrors.Conflict("USB_DISABLED", "Cetak USB belum diaktifkan. Gunakan NiceLabel.");
        return Ok(printer.ClaimNext(input.Roll, caller.AccountId));
    }
}
