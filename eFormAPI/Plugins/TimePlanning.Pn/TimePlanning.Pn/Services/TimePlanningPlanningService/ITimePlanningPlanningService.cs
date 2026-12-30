// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Services.TimePlanningPlanningService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Planning;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface ITimePlanningPlanningService
{
    Task<OperationDataResult<List<TimePlanningPlanningModel>>> Index(TimePlanningPlanningRequestModel model);
    //
    // Task<OperationResult> UpdateCreatePlanning(TimePlanningPlanningUpdateModel model);
    Task<OperationResult> Update(int id, TimePlanningPlanningPrDayModel model);
    Task<OperationDataResult<TimePlanningPlanningModel>> IndexByCurrentUserName(TimePlanningPlanningRequestModel model, string? softwareVersion, string? deviceModel, string? manufacturer, string? osVersion);

    Task<OperationResult> UpdateByCurrentUserNam(TimePlanningPlanningPrDayModel model);
    Task<OperationDataResult<PlanRegistrationVersionHistoryModel>> GetVersionHistory(int planRegistrationId);

    Task<OperationResult> Reconcile(int id);
    Task<OperationResult> Unreconcile(int id);
    Task<OperationDataResult<ReconcileThroughResultModel>> ReconcileThrough(ReconcileThroughRequestModel model);

    Task<OperationDataResult<List<SiteTagsModel>>> GetSiteTags();
}