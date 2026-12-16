using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using TimePlanning.Pn.Models.PayrollExport;
using TimePlanning.Pn.Services.IntectPushService;
using TimePlanning.Pn.Services.PayrollExportService;

namespace TimePlanning.Pn.Controllers;

[Authorize(Roles = EformRole.Admin)]
[Route("api/time-planning-pn/payroll")]
public class PayrollExportController : Controller
{
    private readonly IPayrollExportService _payrollExportService;
    private readonly IIntectPushService _intectPushService;

    public PayrollExportController(IPayrollExportService payrollExportService, IIntectPushService intectPushService)
    {
        _payrollExportService = payrollExportService;
        _intectPushService = intectPushService;
    }

    private static bool IsInvalidRange(DateTime start, DateTime end) =>
        end < start || start == default || end == default;

    [HttpPost("export")]
    public async Task<IActionResult> Export([FromBody] PayrollExportRequestModel request)
    {
        if (request == null || IsInvalidRange(request.PeriodStart, request.PeriodEnd))
            return BadRequest(new OperationResult(false, "Invalid date range"));

        var result = await _payrollExportService.ExportPayroll(request.PeriodStart, request.PeriodEnd);
        if (!result.Success)
            return BadRequest(new OperationResult(false, result.ErrorMessage));
        return new FileContentResult(result.FileContent, "text/csv")
        {
            FileDownloadName = result.FileName
        };
    }

    [HttpGet("preview")]
    public async Task<OperationDataResult<PayrollExportPreviewModel>> Preview(
        [FromQuery] DateTime start, [FromQuery] DateTime end)
    {
        if (IsInvalidRange(start, end))
            return new OperationDataResult<PayrollExportPreviewModel>(false, "Invalid date range");

        return await _payrollExportService.PreviewPayroll(start, end);
    }

    [HttpGet("settings")]
    public async Task<OperationDataResult<PayrollIntegrationSettingsModel>> GetSettings()
    {
        return await _payrollExportService.GetPayrollSettings();
    }

    [HttpPut("settings")]
    public async Task<OperationResult> UpdateSettings([FromBody] PayrollIntegrationSettingsModel model)
    {
        return await _payrollExportService.UpdatePayrollSettings(model);
    }

    /// <summary>
    /// Pushes the period to INTECT. Not configured → success=false; invalid range → 400 like export.
    /// The request-abort token is deliberately not passed on: a push stopped between an INTECT
    /// create and its transfer-log write would make the next push create the entry again.
    /// </summary>
    [HttpPost("push")]
    public async Task<IActionResult> Push([FromBody] PayrollExportRequestModel request)
    {
        if (request == null || IsInvalidRange(request.PeriodStart, request.PeriodEnd))
            return BadRequest(new OperationResult(false, "Invalid date range"));

        return Ok(await _intectPushService.Push(request.PeriodStart, request.PeriodEnd));
    }

    [HttpGet("intect/test-connection")]
    public async Task<OperationResult> TestIntectConnection(CancellationToken ct)
    {
        return await _intectPushService.TestConnection(ct);
    }

    [HttpGet("intect/employee-matches")]
    public async Task<OperationDataResult<List<IntectEmployeeMatchModel>>> GetIntectEmployeeMatches(
        CancellationToken ct)
    {
        return await _intectPushService.GetEmployeeMatches(ct);
    }

    [HttpPut("intect/employee-matches")]
    public async Task<OperationResult> UpdateIntectEmployeeMatches(
        [FromBody] List<IntectEmployeeMatchUpdateModel> matches)
    {
        return await _intectPushService.UpdateEmployeeMatches(matches);
    }
}

public class PayrollExportRequestModel
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
}
