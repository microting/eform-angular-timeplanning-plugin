// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;
using Microting.TimePlanningBase.Infrastructure.Const;

namespace TimePlanning.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.TimePlanningSettingService;

[Route("api/time-planning-pn/settings")]
public class TimePlanningSettingsController(ISettingService settingService) : Controller
{
    [HttpGet]
    [Authorize(Roles = EformRole.Admin)]
    public async Task<OperationDataResult<TimePlanningSettingsModel>> GetSettings()
    {
        return await settingService.GetSettings();
    }

    [HttpPut]
    [Authorize(Roles = EformRole.Admin)]
    public async Task<OperationResult> UpdateSettings([FromBody] TimePlanningSettingsModel timePlanningSettingsModel)
    {
        return await settingService.UpdateSettings(timePlanningSettingsModel);
    }

    // [HttpPut]
    // [Route("sites")]
    // [Authorize(Roles = EformRole.Admin)]
    // public async Task<OperationResult> AddSite([FromBody] int siteId)
    // {
    //     return await settingService.AddSite(siteId);
    // }

    // [HttpDelete]
    // [Route("sites")]
    // [Authorize(Roles = EformRole.User)]
    // public async Task<OperationResult> DeleteSite(int siteId)
    // {
    //     return await settingService.DeleteSite(siteId);
    // }

    [HttpGet]
    [Route("sites")]
    [Authorize(Policy = TimePlanningClaims.GetWorkingHours)]
    public async Task<OperationDataResult<List<Site>>> GetAvailableSites()
    {
        return await settingService.GetAvailableSitesByCurrentUser();
    }

    [HttpGet]
    [Route("resigned-sites")]
    [Authorize(Policy = TimePlanningClaims.GetWorkingHours)]
    public async Task<OperationDataResult<List<Site>>> GetResignedSites()
    {
        return await settingService.GetResignedSites();
    }

    [HttpGet]
    [Route("registration-sites")]
    public async Task<OperationDataResult<List<Site>>> RegistrationSites(string token)
    {
        return await settingService.GetAvailableSites(token);
    }

    [HttpGet]
    [Route("assigned-sites")]
    [Authorize(Policy = TimePlanningClaims.GetWorkingHours)]
    public async Task<OperationDataResult<AssignedSite>> GetAssignedSite(int siteId)
    {
        return await settingService.GetAssignedSite(siteId);
    }

    [HttpGet]
    [Route("assigned-site")]
    public async Task<OperationDataResult<AssignedSite>> GetAssignedSiteByCurrentUserName()
    {
        return await settingService.GetAssignedSiteByCurrentUserName();
    }

    [HttpPut]
    [Route("assigned-site")]
    [Authorize(Policy = TimePlanningClaims.GetWorkingHours)]
    public async Task<OperationResult> UpdateAssignedSite([FromBody] AssignedSite site)
    {
        return await settingService.UpdateAssignedSite(site);
    }

    [HttpGet]
    [Route("global-auto-break-settings")]
    public async Task<OperationDataResult<GlobalAutoBreakSettings>> GetGlobalAutoBreakSettings()
    {
        return await settingService.GetGlobalAutoBreakSettings();
    }

    [HttpDelete]
    [Route("reset-global-auto-break-settings")]
    [Authorize(Roles = EformRole.Admin)]
    public OperationResult ResetGlobalAutoBreakSettings()
    {
        return settingService.ResetGlobalAutoBreakSettings();
    }
}