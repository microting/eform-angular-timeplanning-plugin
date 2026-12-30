// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Const;
using Infrastructure.Models.PlanPattern;
using Infrastructure.Models.Planner;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.PlannerService;

/// <summary>
/// The web planner, "Planlægning (beta)" (#5489). Every endpoint requires the
/// <see cref="TimePlanningPlannerClaims.Planner"/> permission. Nothing here is
/// used by an existing screen, and no existing endpoint changes.
/// </summary>
[Authorize(Policy = TimePlanningPlannerClaims.Planner)]
[Route("api/time-planning-pn/planner")]
public class TimePlanningPlannerController(IPlannerService plannerService) : Controller
{
    /// <summary>GET planner/grid?from=2026-11-09&amp;days=14&amp;tagIds=1&amp;tagIds=2</summary>
    [HttpGet("grid")]
    public Task<OperationDataResult<PlannerGridModel>> GetGrid(
        [FromQuery] DateTime from, [FromQuery] int days = 14, [FromQuery] List<int>? tagIds = null) =>
        plannerService.GetGridAsync(new PlannerGridRequestModel
        {
            From = from,
            Days = days,
            TagIds = tagIds ?? []
        });

    [HttpPost("cells")]
    public Task<OperationDataResult<PlannerCellsUpdateResultModel>> UpdateCells(
        [FromBody] PlannerCellsUpdateModel model) =>
        plannerService.UpdateCellsAsync(model);

    [HttpGet("patterns/{assignedSiteId:int}")]
    public Task<OperationDataResult<PlannerPatternModel>> GetPattern(int assignedSiteId) =>
        plannerService.GetPatternAsync(assignedSiteId);

    [HttpPut("patterns/{assignedSiteId:int}")]
    public Task<OperationDataResult<PlanPatternApplyResult>> SavePattern(int assignedSiteId,
        [FromBody] PlannerPatternSaveModel model) =>
        plannerService.SavePatternAsync(assignedSiteId, model);

    [HttpDelete("patterns/{assignedSiteId:int}")]
    public Task<OperationResult> DeletePattern(int assignedSiteId) =>
        plannerService.DeletePatternAsync(assignedSiteId);

    /// <summary>GET planner/patterns/{id}/manual-days?validFrom=2026-11-16</summary>
    [HttpGet("patterns/{assignedSiteId:int}/manual-days")]
    public Task<OperationDataResult<List<DateTime>>> GetManualDays(int assignedSiteId,
        [FromQuery] DateTime validFrom) =>
        plannerService.GetManualDaysAsync(assignedSiteId, validFrom);

    [HttpPost("patterns/{assignedSiteId:int}/copy-from/{sourceAssignedSiteId:int}")]
    public Task<OperationDataResult<PlannerPatternModel>> CopyPattern(int assignedSiteId, int sourceAssignedSiteId) =>
        plannerService.CopyPatternAsync(assignedSiteId, sourceAssignedSiteId);

    [HttpPost("absence")]
    public Task<OperationDataResult<PlannerAbsenceResultModel>> CreateAbsence(
        [FromBody] PlannerAbsenceCreateModel model) =>
        plannerService.CreateAbsenceAsync(model);

    /// <summary>The same body as POST planner/absence; nothing is written.</summary>
    [HttpPost("absence/preview")]
    public Task<OperationDataResult<PlannerAbsencePreviewModel>> PreviewAbsence(
        [FromBody] PlannerAbsenceCreateModel model) =>
        plannerService.PreviewAbsenceAsync(model);

    [HttpGet("import/preview")]
    public Task<OperationDataResult<PlannerImportPreviewModel>> GetImportPreview() =>
        plannerService.GetImportPreviewAsync();

    [HttpPost("import/apply")]
    public Task<OperationDataResult<PlannerImportApplyResultModel>> ApplyImport(
        [FromBody] PlannerImportApplyModel model) =>
        plannerService.ApplyImportAsync(model);

    [HttpGet("settings")]
    public Task<OperationDataResult<PlannerSettingsModel>> GetSettings() =>
        plannerService.GetSettingsAsync();

    [HttpPut("settings")]
    public Task<OperationResult> UpdateSettings([FromBody] PlannerSettingsModel model) =>
        plannerService.UpdateSettingsAsync(model);
}
