// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using System;
using System.IO;
using Microsoft.AspNetCore.Http;

namespace TimePlanning.Pn.Services.TimePlanningWorkingHoursService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.WorkingHours.Index;
using Infrastructure.Models.WorkingHours.UpdateCreate;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Infrastructure.PayrollPush;

/// <summary>
/// Interface ITimePlanningWorkingHoursService
/// </summary>
public interface ITimePlanningWorkingHoursService
{
    Task<OperationDataResult<List<TimePlanningWorkingHoursModel>>> Index(TimePlanningWorkingHoursRequestModel model);
    Task<OperationResult> CreateUpdate(TimePlanningWorkingHoursUpdateCreateModel model);
    Task<OperationDataResult<Stream>> GenerateExcelDashboard(TimePlanningWorkingHoursRequestModel model);
    Task<OperationDataResult<Stream>> GenerateExcelDashboard(TimePlanningWorkingHoursReportForAllWorkersRequestModel model);
    Task<OperationResult> Import(IFormFile file);
    Task<OperationDataResult<TimePlanningWorkingHoursModel>> Read(int sdkSiteId, DateTime dateTime, string token);
    Task<OperationDataResult<TimePlanningWorkingHoursModel>> ReadFullByCurrentUser(
        DateTime dateTime,
        string? softwareVersion, string? deviceModel, string? manufacturer, string? osVersion);
    Task<OperationResult> UpdateWorkingHour(TimePlanningWorkingHoursUpdateModel model);
    Task<OperationResult> UpdateWorkingHour(int? sdkSiteId, TimePlanningWorkingHoursUpdateModel model, string token);
    Task<OperationDataResult<TimePlanningWorkingHourSimpleModel>> ReadSimple(DateTime dateTime, string? softwareVersion, string? model, string? manufacturer, string? osVersion);
    /// <summary>
    /// The period's pay lines for a payroll push, computed like the Excel export, for the given
    /// SDK sites narrowed to the signed-in caller's scope (returned with the lines).
    /// </summary>
    Task<OperationDataResult<PayrollPayLineSet>> CalculatePayrollPayLines(
        IReadOnlyCollection<int> sdkSiteIds, DateTime periodStart, DateTime periodEnd);
    Task<OperationDataResult<TimePlanningHoursSummaryModel>> CalculateHoursSummary(DateTime startDate, DateTime endDate, string? softwareVersion, string? model, string? manufacturer, string? osVersion);
}