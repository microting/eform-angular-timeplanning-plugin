// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using JetBrains.Annotations;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;

namespace TimePlanning.Pn.Services.TimePlanningSettingService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Settings;
using Microting.eForm.Dto;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface ISettingService
{
    Task<OperationDataResult<TimePlanningSettingsModel>> GetSettings();

    Task<OperationResult> UpdateSettings(TimePlanningSettingsModel timePlanningSettingsModel);

    // Task<OperationResult> AddSite(int siteId);

    // Task<OperationResult> DeleteSite(int siteId);

    Task<OperationDataResult<List<Site>>> GetAvailableSites(string token);
    Task<OperationDataResult<List<Site>>> GetAvailableSitesByCurrentUser();
    Task<OperationDataResult<List<Site>>> GetAllRegistrationSitesByCurrentUser();
    Task<OperationDataResult<AssignedSite>> GetAssignedSite(int siteId);
    Task<OperationResult> UpdateAssignedSite(AssignedSite site);
    Task<OperationDataResult<AssignedSite>> GetAssignedSiteByCurrentUserName();
    Task<OperationDataResult<GlobalAutoBreakSettings>> GetGlobalAutoBreakSettings();
    OperationResult ResetGlobalAutoBreakSettings();
    Task<OperationDataResult<List<Site>>> GetResignedSites();
}