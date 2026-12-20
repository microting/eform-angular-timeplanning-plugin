/*
The MIT License (MIT)

Copyright (c) 2007 - 2021 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable
using JetBrains.Annotations;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Sentry;
using TimePlanning.Pn.Infrastructure.Helpers;
using TimePlanning.Pn.Infrastructure.PayrollPush;

namespace TimePlanning.Pn.Services.TimePlanningSettingService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Models.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using TimePlanningLocalizationService;
using TimePlanning.Pn.Services.PushNotificationService;

public class TimeSettingService(
    IPluginDbOptions<TimePlanningBaseSettings> options,
    TimePlanningPnDbContext dbContext,
    ILogger<TimeSettingService> logger,
    IUserService userService,
    ITimePlanningLocalizationService localizationService,
    BaseDbContext baseDbContext,
    IEFormCoreService core,
    IPushNotificationService pushNotificationService)
    : ISettingService
{
    // First flutter-time build that sends build_number AND handles the
    // settings_changed silent push; older installs report AppBuildNumber 0 and
    // are excluded to avoid a stray notification.
    private const int MinSettingsChangedPushBuild = 31221;

    public async Task<OperationDataResult<TimePlanningSettingsModel>> GetSettings()
    {
        try
        {
            var timePlanningSettingsModel = new TimePlanningSettingsModel
            {
                //GoogleApiKey = _options.Value.GoogleApiKey,
                GoogleSheetId = options.Value.GoogleSheetId,
                MondayBreakMinutesDivider = int.Parse(options.Value.MondayBreakMinutesDivider),
                MondayBreakMinutesPrDivider = int.Parse(options.Value.MondayBreakMinutesPrDivider),
                TuesdayBreakMinutesDivider = int.Parse(options.Value.TuesdayBreakMinutesDivider),
                TuesdayBreakMinutesPrDivider = int.Parse(options.Value.TuesdayBreakMinutesPrDivider),
                WednesdayBreakMinutesDivider = int.Parse(options.Value.WednesdayBreakMinutesDivider),
                WednesdayBreakMinutesPrDivider = int.Parse(options.Value.WednesdayBreakMinutesPrDivider),
                ThursdayBreakMinutesDivider = int.Parse(options.Value.ThursdayBreakMinutesDivider),
                ThursdayBreakMinutesPrDivider = int.Parse(options.Value.ThursdayBreakMinutesPrDivider),
                FridayBreakMinutesDivider = int.Parse(options.Value.FridayBreakMinutesDivider),
                FridayBreakMinutesPrDivider = int.Parse(options.Value.FridayBreakMinutesPrDivider),
                SaturdayBreakMinutesDivider = int.Parse(options.Value.SaturdayBreakMinutesDivider),
                SaturdayBreakMinutesPrDivider = int.Parse(options.Value.SaturdayBreakMinutesPrDivider),
                SundayBreakMinutesDivider = int.Parse(options.Value.SundayBreakMinutesDivider),
                SundayBreakMinutesPrDivider = int.Parse(options.Value.SundayBreakMinutesPrDivider),
                AutoBreakCalculationActive = options.Value.AutoBreakCalculationActive == "1",
                MondayBreakMinutesUpperLimit = int.Parse(options.Value.MondayBreakMinutesUpperLimit),
                TuesdayBreakMinutesUpperLimit = int.Parse(options.Value.TuesdayBreakMinutesUpperLimit),
                WednesdayBreakMinutesUpperLimit = int.Parse(options.Value.WednesdayBreakMinutesUpperLimit),
                ThursdayBreakMinutesUpperLimit = int.Parse(options.Value.ThursdayBreakMinutesUpperLimit),
                FridayBreakMinutesUpperLimit = int.Parse(options.Value.FridayBreakMinutesUpperLimit),
                SaturdayBreakMinutesUpperLimit = int.Parse(options.Value.SaturdayBreakMinutesUpperLimit),
                SundayBreakMinutesUpperLimit = int.Parse(options.Value.SundayBreakMinutesUpperLimit),
                ShowCalculationsAsNumber = options.Value.ShowCalculationsAsNumber == "1",
                DayOfPayment = options.Value.DayOfPayment,
                DaysBackInTimeAllowedEditingEnabled = options.Value.DaysBackInTimeAllowedEditingEnabled == "1",
                DaysBackInTimeAllowedEditing = options.Value.DaysBackInTimeAllowedEditing,
                GpsEnabled = options.Value.GpsEnabled == "1",
                SnapshotEnabled = options.Value.SnapshotEnabled == "1"
            };

            //timePlanningSettingsModel.AssignedSites = assignedSites;
            return new OperationDataResult<TimePlanningSettingsModel>(true, timePlanningSettingsModel);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Console.WriteLine(e);
            logger.LogError(e.Message);
            return new OperationDataResult<TimePlanningSettingsModel>(
                false,
                localizationService.GetString("ErrorWhileObtainingSettings"));
        }
    }

    public async Task<OperationResult> UpdateSettings(TimePlanningSettingsModel timePlanningSettingsModel)
    {
        try
        {
            // check if the google sheets id is the entire url with gid or anything else than the id, if so, extract the id
            if (timePlanningSettingsModel.GoogleSheetId.Contains("https://docs.google.com/spreadsheets/d/"))
            {
                var split = timePlanningSettingsModel.GoogleSheetId.Split("/");
                timePlanningSettingsModel.GoogleSheetId = split[5];
            }

            await options.UpdateDb(settings =>
            {
                //settings.GoogleApiKey = timePlanningSettingsModel.GoogleApiKey;
                settings.GoogleSheetId = timePlanningSettingsModel.GoogleSheetId;
                settings.MondayBreakMinutesDivider = timePlanningSettingsModel.MondayBreakMinutesDivider.ToString();
                settings.MondayBreakMinutesPrDivider = timePlanningSettingsModel.MondayBreakMinutesPrDivider.ToString();
                settings.TuesdayBreakMinutesDivider = timePlanningSettingsModel.TuesdayBreakMinutesDivider.ToString();
                settings.TuesdayBreakMinutesPrDivider =
                    timePlanningSettingsModel.TuesdayBreakMinutesPrDivider.ToString();
                settings.WednesdayBreakMinutesDivider =
                    timePlanningSettingsModel.WednesdayBreakMinutesDivider.ToString();
                settings.WednesdayBreakMinutesPrDivider =
                    timePlanningSettingsModel.WednesdayBreakMinutesPrDivider.ToString();
                settings.ThursdayBreakMinutesDivider = timePlanningSettingsModel.ThursdayBreakMinutesDivider.ToString();
                settings.ThursdayBreakMinutesPrDivider =
                    timePlanningSettingsModel.ThursdayBreakMinutesPrDivider.ToString();
                settings.FridayBreakMinutesDivider = timePlanningSettingsModel.FridayBreakMinutesDivider.ToString();
                settings.FridayBreakMinutesPrDivider = timePlanningSettingsModel.FridayBreakMinutesPrDivider.ToString();
                settings.SaturdayBreakMinutesDivider = timePlanningSettingsModel.SaturdayBreakMinutesDivider.ToString();
                settings.SaturdayBreakMinutesPrDivider =
                    timePlanningSettingsModel.SaturdayBreakMinutesPrDivider.ToString();
                settings.SundayBreakMinutesDivider = timePlanningSettingsModel.SundayBreakMinutesDivider.ToString();
                settings.SundayBreakMinutesPrDivider = timePlanningSettingsModel.SundayBreakMinutesPrDivider.ToString();
                settings.AutoBreakCalculationActive = timePlanningSettingsModel.AutoBreakCalculationActive ? "1" : "0";
                settings.MondayBreakMinutesUpperLimit =
                    timePlanningSettingsModel.MondayBreakMinutesUpperLimit.ToString();
                settings.TuesdayBreakMinutesUpperLimit =
                    timePlanningSettingsModel.TuesdayBreakMinutesUpperLimit.ToString();
                settings.WednesdayBreakMinutesUpperLimit =
                    timePlanningSettingsModel.WednesdayBreakMinutesUpperLimit.ToString();
                settings.ThursdayBreakMinutesUpperLimit =
                    timePlanningSettingsModel.ThursdayBreakMinutesUpperLimit.ToString();
                settings.FridayBreakMinutesUpperLimit =
                    timePlanningSettingsModel.FridayBreakMinutesUpperLimit.ToString();
                settings.SaturdayBreakMinutesUpperLimit =
                    timePlanningSettingsModel.SaturdayBreakMinutesUpperLimit.ToString();
                settings.SundayBreakMinutesUpperLimit =
                    timePlanningSettingsModel.SundayBreakMinutesUpperLimit.ToString();
                settings.ShowCalculationsAsNumber = timePlanningSettingsModel.ShowCalculationsAsNumber ? "1" : "0";
                settings.DayOfPayment =
                    timePlanningSettingsModel.DayOfPayment;
                settings.DaysBackInTimeAllowedEditingEnabled = timePlanningSettingsModel.DaysBackInTimeAllowedEditingEnabled ? "1" : "0";
                settings.DaysBackInTimeAllowedEditing =
                    timePlanningSettingsModel.DaysBackInTimeAllowedEditing;
                settings.GpsEnabled = timePlanningSettingsModel.GpsEnabled ? "1" : "0";
                settings.SnapshotEnabled = timePlanningSettingsModel.SnapshotEnabled ? "1" : "0";
            }, dbContext, userService.UserId);

            // GPS/Snapshot are now served from the GLOBAL settings written above; the
            // per-site AssignedSite columns are no longer read on any serve path, so the
            // old loop that fanned these values out to every AssignedSite was removed.

            await GoogleSheetHelper.PushToGoogleSheet(await core.GetCore(), dbContext, logger);

            if (timePlanningSettingsModel.ForceLoadAllPlanningsFromGoogleSheet)
            {
                await GoogleSheetHelper.PullEverythingFromGoogleSheet(await core.GetCore(), dbContext, logger);
            }

            return new OperationResult(true, localizationService.GetString("SettingsUpdatedSuccessfuly"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Console.WriteLine(e);
            logger.LogError(e.Message);
            return new OperationResult(
                false,
                localizationService.GetString("ErrorWhileUpdateSettings"));
        }
    }

    public async Task<OperationDataResult<List<Site>>> GetAvailableSites(string token)
    {
        try
        {
            var registrationDevice = await dbContext.RegistrationDevices
                .Where(x => x.Token == token).FirstOrDefaultAsync();
            if (registrationDevice == null)
            {
                return new OperationDataResult<List<Site>>(
                    false,
                    "Token not found");
            }

            var core1 = await core.GetCore();
            var sdkDbContext = core1.DbContextHelper.GetDbContext();
            var assignedSites = await dbContext.AssignedSites
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Resigned != true)
                .ToListAsync();

            // GPS/Snapshot are sourced from the TimePlanning GLOBAL (per-customer) settings,
            // never from the per-site AssignedSite column, so newly-created sites always
            // honour the customer-wide camera/GPS policy regardless of their per-site default.
            var snapshotEnabledGlobal = options.Value.SnapshotEnabled == "1";

            var sites = new List<Site>();
            foreach (var assignedSite in assignedSites)
            {
                var site = await sdkDbContext.Sites.SingleOrDefaultAsync(x =>
                    x.MicrotingUid == assignedSite.SiteId);
                if (site == null) continue;
                {
                    var siteWorker = await sdkDbContext.SiteWorkers
                        .Where(x => x.SiteId == site.Id)
                        .FirstAsync();
                    var worker = await sdkDbContext.Workers
                        .Where(x => x.Id == siteWorker.WorkerId)
                        .FirstOrDefaultAsync();
                    var unit = await sdkDbContext.Units.FirstOrDefaultAsync(x => x.SiteId == site.Id);
                    var language = await sdkDbContext.Languages.FirstOrDefaultAsync(x => x.Id == site.LanguageId);
                    if (worker != null)
                    {

                        var today = DateTime.UtcNow.Date;
                        var midnight = new DateTime(today.Year, today.Month, today.Day, 0, 0, 0);
                        var planRegistrationForToday = await dbContext.PlanRegistrations
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Where(x => x.SdkSitId == site.MicrotingUid)
                            .Where(x => x.Date == midnight)
                            .FirstOrDefaultAsync();
                        var hoursStarted = false;
                        var pauseStarted = false;
                        if (planRegistrationForToday != null)
                        {
                            hoursStarted =
                                planRegistrationForToday is { Start1StartedAt: not null, Stop1StoppedAt: null } or
                                    { Start2StartedAt: not null, Stop2StoppedAt: null } or
                                    { Start3StartedAt: not null, Stop3StoppedAt: null } or
                                    { Start4StartedAt: not null, Stop4StoppedAt: null } or
                                    { Start5StartedAt: not null, Stop5StoppedAt: null };
                            pauseStarted =
                                planRegistrationForToday is
                                    { Pause1StartedAt: not null, Pause1StoppedAt: null } or
                                    { Pause10StartedAt: not null, Pause10StoppedAt: null } or
                                    { Pause11StartedAt: not null, Pause11StoppedAt: null } or
                                    { Pause12StartedAt: not null, Pause12StoppedAt: null } or
                                    { Pause13StartedAt: not null, Pause13StoppedAt: null } or
                                    { Pause14StartedAt: not null, Pause14StoppedAt: null } or
                                    { Pause15StartedAt: not null, Pause15StoppedAt: null } or
                                    { Pause16StartedAt: not null, Pause16StoppedAt: null } or
                                    { Pause17StartedAt: not null, Pause17StoppedAt: null } or
                                    { Pause18StartedAt: not null, Pause18StoppedAt: null } or
                                    { Pause19StartedAt: not null, Pause19StoppedAt: null } or
                                    { Pause100StartedAt: not null, Pause100StoppedAt: null } or
                                    { Pause101StartedAt: not null, Pause101StoppedAt: null } or
                                    { Pause102StartedAt: not null, Pause102StoppedAt: null } or
                                    { Pause2StartedAt: not null, Pause2StoppedAt: null } or
                                    { Pause20StartedAt: not null, Pause20StoppedAt: null } or
                                    { Pause21StartedAt: not null, Pause21StoppedAt: null } or
                                    { Pause22StartedAt: not null, Pause22StoppedAt: null } or
                                    { Pause23StartedAt: not null, Pause23StoppedAt: null } or
                                    { Pause24StartedAt: not null, Pause24StoppedAt: null } or
                                    { Pause25StartedAt: not null, Pause25StoppedAt: null } or
                                    { Pause26StartedAt: not null, Pause26StoppedAt: null } or
                                    { Pause27StartedAt: not null, Pause27StoppedAt: null } or
                                    { Pause28StartedAt: not null, Pause28StoppedAt: null } or
                                    { Pause29StartedAt: not null, Pause29StoppedAt: null } or
                                    { Pause200StartedAt: not null, Pause200StoppedAt: null } or
                                    { Pause201StartedAt: not null, Pause201StoppedAt: null } or
                                    { Pause202StartedAt: not null, Pause202StoppedAt: null } or
                                    { Pause3StartedAt: not null, Pause3StoppedAt: null } or
                                    { Pause4StartedAt: not null, Pause4StoppedAt: null } or
                                    { Pause5StartedAt: not null, Pause5StoppedAt: null };
                        }

                        var newSite = new Site
                        {
                            SiteId = (int)site.MicrotingUid!,
                            SiteName = site.Name,
                            FirstName = worker.FirstName,
                            LastName = worker.LastName,
                            CustomerNo = unit?.CustomerNo ?? 0,
                            OtpCode = unit?.OtpCode ?? 0,
                            UnitId = unit?.MicrotingUid,
                            WorkerUid = worker.MicrotingUid,
                            Email = worker.Email,
                            PinCode = worker.PinCode,
                            DefaultLanguage = language?.LanguageCode ?? "en",
                            HoursStarted = hoursStarted,
                            ShiftStartedAt = FirstShiftStartedAt(planRegistrationForToday),
                            PauseStarted = pauseStarted,
                            AutoBreakCalculationActive = assignedSite.AutoBreakCalculationActive,
                            ThirdShiftActive = assignedSite.ThirdShiftActive,
                            FourthShiftActive = assignedSite.FourthShiftActive,
                            FifthShiftActive = assignedSite.FifthShiftActive,
                            Resigned = assignedSite.Resigned,
                            ResignedAtDate = assignedSite.ResignedAtDate ?? default,
                            SnapshotEnabled = snapshotEnabledGlobal,
                            UseOneMinuteIntervals = assignedSite.UseOneMinuteIntervals,
                            OverMidnight = assignedSite.OverMidnight
                        };
                        var workerEmail = (worker.Email ?? "").Trim().ToLower();
                        var user = baseDbContext == null || string.IsNullOrEmpty(workerEmail) ? null : await baseDbContext.Users
                            .Where(x => x.Email.ToLower() == workerEmail)
                            .FirstOrDefaultAsync().ConfigureAwait(false);
                        if (user != null)
                        {
                            newSite.AvatarUrl = user.ProfilePictureSnapshot != null
                                ? $"api/images/login-page-images?fileName={user.ProfilePictureSnapshot}"
                                : $"https://www.gravatar.com/avatar/{user.EmailSha256}?s=32&d=identicon";
                        }
                        newSite.PhoneNumber = worker.PhoneNumber ?? "";
                        sites.Add(newSite);
                    }
                }
            }

            sites = sites.OrderBy(x => x.SiteName).ToList();

            return new OperationDataResult<List<Site>>(true, sites);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Console.WriteLine(e);
            logger.LogError(e.Message);
            return new OperationDataResult<List<Site>>(
                false,
                localizationService.GetString("ErrorWhileObtainingSites"));
        }
    }

    public async Task<OperationDataResult<List<Site>>> GetAvailableSitesByCurrentUser()
    {
        try
        {
            var core1 = await core.GetCore();
            var sdkDbContext = core1.DbContextHelper.GetDbContext();
            var assignedSites = await dbContext.AssignedSites
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Resigned != true)
                .ToListAsync();

            // Filter sites by current user when called from browser (not device token).
            // Skip entirely when baseDbContext is null (unit-test wiring).
            if (baseDbContext != null)
            {
                var currentUserAsync = await userService.GetCurrentUserAsync();
                if (currentUserAsync == null)
                {
                    return new OperationDataResult<List<Site>>(false,
                        localizationService.GetString("UserNotFound"), null!);
                }
                var currentUser = baseDbContext.Users
                    .Single(x => x.Id == currentUserAsync.Id);

                // Delegates have no SDK Worker; like admins, they see every site.
                if (!await IsAdminAsync(currentUser.Id)
                    && !await SiteScopeResolver.IsDelegatedPrincipalAsync(baseDbContext, currentUser.Id))
                {
                    // Mirror the "no managers anywhere" fallback that
                    // TimePlanningPlanningService.Index() uses (PR #1490). When no worker is
                    // flagged as a manager anywhere in the system, the manager-tag filter has
                    // nothing to filter against and would otherwise collapse non-manager users
                    // down to just their own site. In that degenerate state, leave the full
                    // non-resigned site list intact so the planning page isn't empty/self-only.
                    var anyManagerExists = await dbContext.AssignedSites
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .AnyAsync(x => x.IsManager);

                    if (anyManagerExists)
                    {
                        var worker = await sdkDbContext.Workers
                            .Include(x => x.SiteWorkers)
                            .ThenInclude(x => x.Site)
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .FirstOrDefaultAsync(x => x.Email == currentUser.Email);

                        if (worker != null && worker.SiteWorkers.Any())
                        {
                            // Deterministically resolve the active site
                            // (excludes removed SiteWorker/Site rows). When none
                            // resolves, assignedSite stays null and flows into
                            // the existing "no assigned site" -> [] branch below.
                            var workerSite = worker.ResolveActiveSite();
                            var assignedSite = workerSite == null
                                ? null
                                : assignedSites
                                    .FirstOrDefault(x => x.SiteId == workerSite.MicrotingUid);

                            if (assignedSite != null && assignedSite.IsManager)
                            {
                                var managingTagIds = await dbContext.AssignedSiteManagingTags
                                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                    .Where(x => x.AssignedSiteId == assignedSite.Id)
                                    .Select(x => x.TagId)
                                    .ToListAsync();

                                if (managingTagIds.Any())
                                {
                                    var taggedSiteIds = await sdkDbContext.SiteTags
                                        .Include(x => x.Site)
                                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                        .Where(x => managingTagIds.Contains((int)x.TagId!))
                                        .Select(x => x.Site.MicrotingUid)
                                        .Distinct()
                                        .ToListAsync();

                                    assignedSites = assignedSites
                                        .Where(x => taggedSiteIds.Contains(x.SiteId))
                                        .ToList();
                                    if (assignedSites.All(x => x.Id != assignedSite.Id))
                                    {
                                        assignedSites.Add(assignedSite);
                                    }
                                }
                                else
                                {
                                    assignedSites = [assignedSite];
                                }
                            }
                            else if (assignedSite != null)
                            {
                                assignedSites = [assignedSite];
                            }
                            else
                            {
                                assignedSites = [];
                            }
                        }
                        else
                        {
                            assignedSites = [];
                        }
                    }
                    // else: no managers exist anywhere -> leave assignedSites unfiltered
                }
            }

            // Defensive dedup: BuildSitesFromAssignedSitesAsync emits one Site per
            // input AssignedSite, so any duplicate rows here would surface twice
            // in the planning page worker dropdown. Dedup by primary key Id.
            assignedSites = assignedSites
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .ToList();

            var sites = await BuildSitesFromAssignedSitesAsync(assignedSites, sdkDbContext);

            return new OperationDataResult<List<Site>>(true, sites);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Console.WriteLine(e);
            logger.LogError(e.Message);
            return new OperationDataResult<List<Site>>(
                false,
                localizationService.GetString("ErrorWhileObtainingSites"));
        }
    }

    /// <summary>
    /// Mobile gRPC entry point — returns the complete unfiltered coworker list.
    /// Mirrors <see cref="GetAvailableSitesByCurrentUser"/> but skips the manager-tag
    /// filter block. Resigned/removed/workflow-state guards still apply.
    /// </summary>
    public async Task<OperationDataResult<List<Site>>> GetAllRegistrationSitesByCurrentUser()
    {
        try
        {
            var core1 = await core.GetCore();
            var sdkDbContext = core1.DbContextHelper.GetDbContext();
            var assignedSites = await dbContext.AssignedSites
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Resigned != true)
                .ToListAsync();

            // No manager-tag filter here: mobile clients always receive the full list.

            var sites = await BuildSitesFromAssignedSitesAsync(assignedSites, sdkDbContext);

            return new OperationDataResult<List<Site>>(true, sites);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Console.WriteLine(e);
            logger.LogError(e.Message);
            return new OperationDataResult<List<Site>>(
                false,
                localizationService.GetString("ErrorWhileObtainingSites"));
        }
    }

    /// <summary>
    /// Builds the response <see cref="Site"/> list from a (possibly filtered) collection
    /// of <see cref="AssignedSite"/> rows. Shared by the JSON web admin path
    /// (<see cref="GetAvailableSitesByCurrentUser"/>) and the unfiltered mobile gRPC
    /// path (<see cref="GetAllRegistrationSitesByCurrentUser"/>).
    /// </summary>
    private async Task<List<Site>> BuildSitesFromAssignedSitesAsync(
        List<Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSite> assignedSites,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext)
    {
        // GPS/Snapshot are sourced from the TimePlanning GLOBAL (per-customer) settings,
        // never from the per-site AssignedSite column, so newly-created sites always
        // honour the customer-wide camera/GPS policy regardless of their per-site default.
        var snapshotEnabledGlobal = options.Value.SnapshotEnabled == "1";

        var sites = new List<Site>();
        foreach (var assignedSite in assignedSites)
        {
            var site = await sdkDbContext.Sites.SingleOrDefaultAsync(x =>
                x.MicrotingUid == assignedSite.SiteId);
            if (site == null) continue;
            var siteWorker = await sdkDbContext.SiteWorkers
                .Where(x => x.SiteId == site.Id)
                .FirstOrDefaultAsync();
            if (siteWorker == null) continue;
            var worker = await sdkDbContext.Workers
                .Where(x => x.Id == siteWorker.WorkerId)
                .FirstOrDefaultAsync();
            if (worker == null) continue;
            var unit = await sdkDbContext.Units.FirstOrDefaultAsync(x => x.SiteId == site.Id);
            var language = await sdkDbContext.Languages
                .FirstOrDefaultAsync(x => x.Id == site.LanguageId);

                        var today = DateTime.UtcNow.Date;
                        var midnight = new DateTime(today.Year, today.Month, today.Day, 0, 0, 0);
                        var planRegistrationForToday = await dbContext.PlanRegistrations
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Where(x => x.SdkSitId == site.MicrotingUid)
                            .Where(x => x.Date == midnight)
                            .FirstOrDefaultAsync();
                        var hoursStarted = false;
                        var pauseStarted = false;
                        if (planRegistrationForToday != null)
                        {
                            hoursStarted =
                                planRegistrationForToday is { Start1StartedAt: not null, Stop1StoppedAt: null } or
                                    { Start2StartedAt: not null, Stop2StoppedAt: null } or
                                    { Start3StartedAt: not null, Stop3StoppedAt: null } or
                                    { Start4StartedAt: not null, Stop4StoppedAt: null } or
                                    { Start5StartedAt: not null, Stop5StoppedAt: null };
                            pauseStarted =
                                planRegistrationForToday is
                                    { Pause1StartedAt: not null, Pause1StoppedAt: null } or
                                    { Pause10StartedAt: not null, Pause10StoppedAt: null } or
                                    { Pause11StartedAt: not null, Pause11StoppedAt: null } or
                                    { Pause12StartedAt: not null, Pause12StoppedAt: null } or
                                    { Pause13StartedAt: not null, Pause13StoppedAt: null } or
                                    { Pause14StartedAt: not null, Pause14StoppedAt: null } or
                                    { Pause15StartedAt: not null, Pause15StoppedAt: null } or
                                    { Pause16StartedAt: not null, Pause16StoppedAt: null } or
                                    { Pause17StartedAt: not null, Pause17StoppedAt: null } or
                                    { Pause18StartedAt: not null, Pause18StoppedAt: null } or
                                    { Pause19StartedAt: not null, Pause19StoppedAt: null } or
                                    { Pause100StartedAt: not null, Pause100StoppedAt: null } or
                                    { Pause101StartedAt: not null, Pause101StoppedAt: null } or
                                    { Pause102StartedAt: not null, Pause102StoppedAt: null } or
                                    { Pause2StartedAt: not null, Pause2StoppedAt: null } or
                                    { Pause20StartedAt: not null, Pause20StoppedAt: null } or
                                    { Pause21StartedAt: not null, Pause21StoppedAt: null } or
                                    { Pause22StartedAt: not null, Pause22StoppedAt: null } or
                                    { Pause23StartedAt: not null, Pause23StoppedAt: null } or
                                    { Pause24StartedAt: not null, Pause24StoppedAt: null } or
                                    { Pause25StartedAt: not null, Pause25StoppedAt: null } or
                                    { Pause26StartedAt: not null, Pause26StoppedAt: null } or
                                    { Pause27StartedAt: not null, Pause27StoppedAt: null } or
                                    { Pause28StartedAt: not null, Pause28StoppedAt: null } or
                                    { Pause29StartedAt: not null, Pause29StoppedAt: null } or
                                    { Pause200StartedAt: not null, Pause200StoppedAt: null } or
                                    { Pause201StartedAt: not null, Pause201StoppedAt: null } or
                                    { Pause202StartedAt: not null, Pause202StoppedAt: null } or
                                    { Pause3StartedAt: not null, Pause3StoppedAt: null } or
                                    { Pause4StartedAt: not null, Pause4StoppedAt: null } or
                                    { Pause5StartedAt: not null, Pause5StoppedAt: null };
                        }

                        var newSite = new Site
                        {
                            SiteId = (int)site.MicrotingUid!,
                            SiteName = site.Name,
                            FirstName = worker.FirstName,
                            LastName = worker.LastName,
                            CustomerNo = unit?.CustomerNo ?? 0,
                            OtpCode = unit?.OtpCode ?? 0,
                            UnitId = unit?.MicrotingUid,
                            WorkerUid = worker.MicrotingUid,
                            Email = worker.Email,
                            PinCode = worker.PinCode,
                            DefaultLanguage = language?.LanguageCode ?? "en",
                            HoursStarted = hoursStarted,
                            ShiftStartedAt = FirstShiftStartedAt(planRegistrationForToday),
                            PauseStarted = pauseStarted,
                            AutoBreakCalculationActive = assignedSite.AutoBreakCalculationActive,
                            ThirdShiftActive = assignedSite.ThirdShiftActive,
                            FourthShiftActive = assignedSite.FourthShiftActive,
                            FifthShiftActive = assignedSite.FifthShiftActive,
                            Resigned = assignedSite.Resigned,
                            ResignedAtDate = assignedSite.ResignedAtDate ?? default,
                            SnapshotEnabled = snapshotEnabledGlobal,
                            UseOneMinuteIntervals = assignedSite.UseOneMinuteIntervals,
                            OverMidnight = assignedSite.OverMidnight
                        };
                        var workerEmail = (worker.Email ?? "").Trim().ToLower();
                        var user = baseDbContext == null || string.IsNullOrEmpty(workerEmail) ? null : await baseDbContext.Users
                            .Where(x => x.Email.ToLower() == workerEmail)
                            .FirstOrDefaultAsync().ConfigureAwait(false);
                        if (user != null)
                        {
                            newSite.AvatarUrl = user.ProfilePictureSnapshot != null
                                ? $"api/images/login-page-images?fileName={user.ProfilePictureSnapshot}"
                                : $"https://www.gravatar.com/avatar/{user.EmailSha256}?s=32&d=identicon";
                        }
                        newSite.PhoneNumber = worker.PhoneNumber ?? "";
                        sites.Add(newSite);
        }

        sites = sites.OrderBy(x => x.SiteName).ToList();
        return sites;
    }

    public async Task<OperationDataResult<Infrastructure.Models.Settings.AssignedSite>> GetAssignedSite(int siteId)
    {
        Infrastructure.Models.Settings.AssignedSite dbAssignedSite = await dbContext.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.SiteId == siteId);
        if (dbAssignedSite == null)
        {
            return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(false, "Site not found");
        }

        var core1 = await core.GetCore();
        var sdkDbContext = core1.DbContextHelper.GetDbContext();
        var site = await sdkDbContext.Sites.FirstOrDefaultAsync(x => x.MicrotingUid == siteId);

        if (site == null)
        {
            return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(false, "Site not found");
        }

        // Load managing tags
        var managingTags = await dbContext.AssignedSiteManagingTags
            .Where(x => x.AssignedSiteId == dbAssignedSite.Id)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.TagId)
            .ToListAsync();
        dbAssignedSite.ManagingTagIds = managingTags;

        var globalAutoBreakCalculationActive = options.Value.AutoBreakCalculationActive == "1";
        dbAssignedSite.GlobalAutoBreakCalculationActive = globalAutoBreakCalculationActive;
        dbAssignedSite.SiteName = site.Name;

        // GPS comes from the TimePlanning GLOBAL (per-customer) settings, never from the
        // per-site AssignedSite column.
        dbAssignedSite.GpsEnabled = options.Value.GpsEnabled == "1";
        // Snapshot is kiosk-only; always off for personal registration
        dbAssignedSite.SnapshotEnabled = false;

        return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(true, dbAssignedSite);

    }

    public async Task<OperationDataResult<Infrastructure.Models.Settings.AssignedSite>> GetAssignedSiteByCurrentUserName()
    {
        var core1 = await core.GetCore();
        var sdkContext = core1.DbContextHelper.GetDbContext();
        var currentUserAsync = await userService.GetCurrentUserAsync();
        if (currentUserAsync == null)
        {
            return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(false,
                localizationService.GetString("UserNotFound"), null!);
        }
        var currentUser = baseDbContext.Users
            .Single(x => x.Id == currentUserAsync.Id);
        var worker = await sdkContext.Workers
            .Include(x => x.SiteWorkers)
            .ThenInclude(x => x.Site)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync(x => x.Email == currentUser.Email);

        if (worker == null)
        {
            return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(false, "Site not found");
        }

        // Deterministically resolve the active site (excludes removed
        // SiteWorker/Site rows). No active site -> not found (mirrors the
        // worker == null path above; previously this NRE'd on empty SiteWorkers).
        var sdkSite = worker.ResolveActiveSite();
        if (sdkSite == null)
        {
            return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(false, "Site not found");
        }

        var assignedSiteEntity = await dbContext.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.SiteId == sdkSite.MicrotingUid);
        // An active site with no active time-planning AssignedSite row is
        // not found either (previously the implicit conversion NRE'd on null).
        if (assignedSiteEntity == null)
        {
            return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(false, "Site not found");
        }

        Infrastructure.Models.Settings.AssignedSite dbAssignedSite = assignedSiteEntity;
        dbAssignedSite.DayOfPayment = options.Value.DayOfPayment;

        // GPS comes from the TimePlanning GLOBAL (per-customer) settings, never from the
        // per-site AssignedSite column. This is the personal-mode gRPC path
        // (GetAssignedSite -> GetAssignedSiteByCurrentUserName).
        dbAssignedSite.GpsEnabled = options.Value.GpsEnabled == "1";
        // Snapshot is kiosk-only; always off for personal registration
        dbAssignedSite.SnapshotEnabled = false;

        return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(true, dbAssignedSite);
    }

    public Task<OperationDataResult<GlobalAutoBreakSettings>> GetGlobalAutoBreakSettings()
    {
        var global =  new GlobalAutoBreakSettings()
        {
            MondayBreakMinutesDivider = int.Parse(options.Value.MondayBreakMinutesDivider),
            MondayBreakMinutesPrDivider = int.Parse(options.Value.MondayBreakMinutesPrDivider),
            TuesdayBreakMinutesDivider = int.Parse(options.Value.TuesdayBreakMinutesDivider),
            TuesdayBreakMinutesPrDivider = int.Parse(options.Value.TuesdayBreakMinutesPrDivider),
            WednesdayBreakMinutesDivider = int.Parse(options.Value.WednesdayBreakMinutesDivider),
            WednesdayBreakMinutesPrDivider = int.Parse(options.Value.WednesdayBreakMinutesPrDivider),
            ThursdayBreakMinutesDivider = int.Parse(options.Value.ThursdayBreakMinutesDivider),
            ThursdayBreakMinutesPrDivider = int.Parse(options.Value.ThursdayBreakMinutesPrDivider),
            FridayBreakMinutesDivider = int.Parse(options.Value.FridayBreakMinutesDivider),
            FridayBreakMinutesPrDivider = int.Parse(options.Value.FridayBreakMinutesPrDivider),
            SaturdayBreakMinutesDivider = int.Parse(options.Value.SaturdayBreakMinutesDivider),
            SaturdayBreakMinutesPrDivider = int.Parse(options.Value.SaturdayBreakMinutesPrDivider),
            SundayBreakMinutesDivider = int.Parse(options.Value.SundayBreakMinutesDivider),
            SundayBreakMinutesPrDivider = int.Parse(options.Value.SundayBreakMinutesPrDivider),
            MondayBreakMinutesUpperLimit = int.Parse(options.Value.MondayBreakMinutesUpperLimit),
            TuesdayBreakMinutesUpperLimit = int.Parse(options.Value.TuesdayBreakMinutesUpperLimit),
            WednesdayBreakMinutesUpperLimit = int.Parse(options.Value.WednesdayBreakMinutesUpperLimit),
            ThursdayBreakMinutesUpperLimit = int.Parse(options.Value.ThursdayBreakMinutesUpperLimit),
            FridayBreakMinutesUpperLimit = int.Parse(options.Value.FridayBreakMinutesUpperLimit),
            SaturdayBreakMinutesUpperLimit = int.Parse(options.Value.SaturdayBreakMinutesUpperLimit),
            SundayBreakMinutesUpperLimit = int.Parse(options.Value.SundayBreakMinutesUpperLimit)
        };

        return Task.FromResult(new OperationDataResult<GlobalAutoBreakSettings>(true, global));
    }

    public OperationResult ResetGlobalAutoBreakSettings()
    {

        try
        {
            options.UpdateDb(settings =>
            {
                settings.AutoBreakCalculationActive = "0";
                settings.MondayBreakMinutesDivider = "180";
                settings.MondayBreakMinutesPrDivider = "30";
                settings.MondayBreakMinutesUpperLimit = "60";
                settings.TuesdayBreakMinutesDivider = "180";
                settings.TuesdayBreakMinutesPrDivider = "30";
                settings.TuesdayBreakMinutesUpperLimit = "60";
                settings.WednesdayBreakMinutesDivider = "180";
                settings.WednesdayBreakMinutesPrDivider = "30";
                settings.WednesdayBreakMinutesUpperLimit = "60";
                settings.ThursdayBreakMinutesDivider = "180";
                settings.ThursdayBreakMinutesPrDivider = "30";
                settings.ThursdayBreakMinutesUpperLimit = "60";
                settings.FridayBreakMinutesDivider = "180";
                settings.FridayBreakMinutesPrDivider = "30";
                settings.FridayBreakMinutesUpperLimit = "60";
                settings.SaturdayBreakMinutesDivider = "120";
                settings.SaturdayBreakMinutesPrDivider = "30";
                settings.SaturdayBreakMinutesUpperLimit = "60";
                settings.SundayBreakMinutesDivider = "120";
                settings.SundayBreakMinutesPrDivider = "30";
                settings.SundayBreakMinutesUpperLimit = "60";
            }, dbContext, userService.UserId);

            return new OperationResult(true, localizationService.GetString("GlobalAutoBreakSettingsReset"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Console.WriteLine(e);
            logger.LogError(e.Message);
            return new OperationResult(
                false,
                localizationService.GetString("ErrorWhileUpdateFolder"));
        }
    }

    public async Task<OperationDataResult<List<Site>>> GetResignedSites()
    {

        try
        {
            var core1 = await core.GetCore();
            var sdkDbContext = core1.DbContextHelper.GetDbContext();
            var assignedSites = await dbContext.AssignedSites
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Resigned == true)
                .ToListAsync();

            foreach (var assignedSite in assignedSites)
            {
                Console.WriteLine($"Resigned site: {assignedSite.SiteId}, Resigned at: {assignedSite.ResignedAtDate}");
            }

            var sites = new List<Site>();
            foreach (var assignedSite in assignedSites)
            {
                var site = await sdkDbContext.Sites.SingleOrDefaultAsync(x =>
                    x.MicrotingUid == assignedSite.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed);
                if (site == null) continue;
                {
                    var siteWorker = await sdkDbContext.SiteWorkers
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.SiteId == site.Id)
                        .FirstAsync();
                    var worker = await sdkDbContext.Workers
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.Id == siteWorker.WorkerId)
                        .FirstOrDefaultAsync();
                    var unit = await sdkDbContext.Units.FirstOrDefaultAsync(x => x.SiteId == site.Id);
                    var language = await sdkDbContext.Languages.FirstOrDefaultAsync(x => x.Id == site.LanguageId);
                    if (worker != null)
                    {

                        var today = DateTime.UtcNow.Date;
                        var midnight = new DateTime(today.Year, today.Month, today.Day, 0, 0, 0);
                        var planRegistrationForToday = await dbContext.PlanRegistrations
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Where(x => x.SdkSitId == site.MicrotingUid)
                            .Where(x => x.Date == midnight)
                            .FirstOrDefaultAsync();
                        var hoursStarted = false;
                        var pauseStarted = false;
                        if (planRegistrationForToday != null)
                        {
                            hoursStarted =
                                planRegistrationForToday is { Start1StartedAt: not null, Stop1StoppedAt: null } or
                                    { Start2StartedAt: not null, Stop2StoppedAt: null } or
                                    { Start3StartedAt: not null, Stop3StoppedAt: null } or
                                    { Start4StartedAt: not null, Stop4StoppedAt: null } or
                                    { Start5StartedAt: not null, Stop5StoppedAt: null };
                            pauseStarted =
                                planRegistrationForToday is
                                    { Pause1StartedAt: not null, Pause1StoppedAt: null } or
                                    { Pause10StartedAt: not null, Pause10StoppedAt: null } or
                                    { Pause11StartedAt: not null, Pause11StoppedAt: null } or
                                    { Pause12StartedAt: not null, Pause12StoppedAt: null } or
                                    { Pause13StartedAt: not null, Pause13StoppedAt: null } or
                                    { Pause14StartedAt: not null, Pause14StoppedAt: null } or
                                    { Pause15StartedAt: not null, Pause15StoppedAt: null } or
                                    { Pause16StartedAt: not null, Pause16StoppedAt: null } or
                                    { Pause17StartedAt: not null, Pause17StoppedAt: null } or
                                    { Pause18StartedAt: not null, Pause18StoppedAt: null } or
                                    { Pause19StartedAt: not null, Pause19StoppedAt: null } or
                                    { Pause100StartedAt: not null, Pause100StoppedAt: null } or
                                    { Pause101StartedAt: not null, Pause101StoppedAt: null } or
                                    { Pause102StartedAt: not null, Pause102StoppedAt: null } or
                                    { Pause2StartedAt: not null, Pause2StoppedAt: null } or
                                    { Pause20StartedAt: not null, Pause20StoppedAt: null } or
                                    { Pause21StartedAt: not null, Pause21StoppedAt: null } or
                                    { Pause22StartedAt: not null, Pause22StoppedAt: null } or
                                    { Pause23StartedAt: not null, Pause23StoppedAt: null } or
                                    { Pause24StartedAt: not null, Pause24StoppedAt: null } or
                                    { Pause25StartedAt: not null, Pause25StoppedAt: null } or
                                    { Pause26StartedAt: not null, Pause26StoppedAt: null } or
                                    { Pause27StartedAt: not null, Pause27StoppedAt: null } or
                                    { Pause28StartedAt: not null, Pause28StoppedAt: null } or
                                    { Pause29StartedAt: not null, Pause29StoppedAt: null } or
                                    { Pause200StartedAt: not null, Pause200StoppedAt: null } or
                                    { Pause201StartedAt: not null, Pause201StoppedAt: null } or
                                    { Pause202StartedAt: not null, Pause202StoppedAt: null } or
                                    { Pause3StartedAt: not null, Pause3StoppedAt: null } or
                                    { Pause4StartedAt: not null, Pause4StoppedAt: null } or
                                    { Pause5StartedAt: not null, Pause5StoppedAt: null };
                        }

                        var newSite = new Site
                        {
                            SiteId = (int)site.MicrotingUid!,
                            SiteName = site.Name,
                            FirstName = worker.FirstName,
                            LastName = worker.LastName,
                            CustomerNo = unit?.CustomerNo ?? 0,
                            OtpCode = unit?.OtpCode ?? 0,
                            UnitId = unit?.MicrotingUid,
                            WorkerUid = worker.MicrotingUid,
                            Email = worker.Email,
                            PinCode = worker.PinCode,
                            DefaultLanguage = language?.LanguageCode ?? "en",
                            HoursStarted = hoursStarted,
                            PauseStarted = pauseStarted,
                            AutoBreakCalculationActive = assignedSite.AutoBreakCalculationActive,
                            ThirdShiftActive = assignedSite.ThirdShiftActive,
                            FourthShiftActive = assignedSite.FourthShiftActive,
                            FifthShiftActive = assignedSite.FifthShiftActive,
                            Resigned = assignedSite.Resigned,
                            ResignedAtDate = assignedSite.ResignedAtDate ?? default,
                            UseOneMinuteIntervals = assignedSite.UseOneMinuteIntervals,
                            OverMidnight = assignedSite.OverMidnight,
                        };
                        var workerEmail = (worker.Email ?? "").Trim().ToLower();
                        var user = baseDbContext == null || string.IsNullOrEmpty(workerEmail) ? null : await baseDbContext.Users
                            .Where(x => x.Email.ToLower() == workerEmail)
                            .FirstOrDefaultAsync().ConfigureAwait(false);
                        if (user != null)
                        {
                            newSite.AvatarUrl = user.ProfilePictureSnapshot != null
                                ? $"api/images/login-page-images?fileName={user.ProfilePictureSnapshot}"
                                : $"https://www.gravatar.com/avatar/{user.EmailSha256}?s=32&d=identicon";
                        }
                        newSite.PhoneNumber = worker.PhoneNumber ?? "";
                        sites.Add(newSite);
                    }
                }
            }

            sites = sites.OrderBy(x => x.SiteName).ToList();

            return new OperationDataResult<List<Site>>(true, sites);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Console.WriteLine(e);
            logger.LogError(e.Message);
            return new OperationDataResult<List<Site>>(
                false,
                localizationService.GetString("ErrorWhileObtainingSites"));
        }
    }

    /// <summary>
    /// Resigning here must disable the person's login, as resigning through the
    /// device-users screen will once its half lands
    /// (microting/eform-backendconfiguration-plugin#1283). Resigned is only a visibility flag - no authentication
    /// code reads it - so without this a worker resigned from time-planning keeps an
    /// account that still signs in, including the flutter apps. Written with ExecuteUpdate
    /// rather than UserManager, which would run Identity's validators against addresses
    /// part of this population cannot satisfy (non-ASCII local parts).
    /// </summary>
    private async Task SyncLoginStateAsync(int sdkSiteMicrotingUid, bool resigned)
    {
        try
        {
            var sdkCore = await core.GetCore().ConfigureAwait(false);
            var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();

            var email = await (
                from s in sdkDbContext.Sites
                join sw in sdkDbContext.SiteWorkers on s.Id equals sw.SiteId
                join w in sdkDbContext.Workers on sw.WorkerId equals w.Id
                where s.MicrotingUid == sdkSiteMicrotingUid
                      && s.WorkflowState != Constants.WorkflowStates.Removed
                      && sw.WorkflowState != Constants.WorkflowStates.Removed
                      && w.WorkflowState != Constants.WorkflowStates.Removed
                // Deterministic by the lowest SiteWorker id, for the reason
                // SiteWorkerResolver documents: a site carrying more than one live
                // SiteWorker row would otherwise resolve to whichever the database
                // happened to return, and disable the wrong person's login.
                orderby sw.Id
                select w.Email).FirstOrDefaultAsync().ConfigureAwait(false);

            // Matched the same way the avatar lookup above does it - the two must agree,
            // or that lookup finds a login this one misses.
            var workerEmail = (email ?? "").Trim().ToLower();
            if (string.IsNullOrEmpty(workerEmail))
            {
                logger.LogWarning(
                    "No worker email for site {SdkSiteId}; Resigned={Resigned} saved, no login state written",
                    sdkSiteMicrotingUid, resigned);
                return;
            }

            var isActive = !resigned;
            var affected = await baseDbContext.Users
                .Where(x => x.Email.ToLower() == workerEmail)
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, isActive))
                .ConfigureAwait(false);

            if (affected == 0)
            {
                // The resignation did not reach a login: the worker's address matches no
                // account. That is the failure this method exists to report.
                logger.LogWarning(
                    "No login row matched the worker of site {SdkSiteId}; IsActive={IsActive} not written",
                    sdkSiteMicrotingUid, isActive);
                return;
            }

            logger.LogInformation(
                "Set IsActive={IsActive} on {Count} login(s) for site {SdkSiteId}",
                isActive, affected, sdkSiteMicrotingUid);
        }
        catch (Exception ex)
        {
            // The settings row is already committed, and a resignation that does not reach
            // the login is a security gap rather than a broken save - so report it and let
            // the caller succeed.
            SentrySdk.CaptureException(ex);
            logger.LogError(ex,
                "Could not sync login state for site {SdkSiteId}",
                sdkSiteMicrotingUid);
        }
    }

    /// <summary>
    /// Whether the user is an administrator: the "admin" role, or membership of
    /// the "eForm admins" security group.
    /// </summary>
    private async Task<bool> IsAdminAsync(int userId) =>
        await baseDbContext.UserRoles
            .AnyAsync(x => x.UserId == userId && x.Role.Name == EformRole.Admin)
        || await baseDbContext.SecurityGroupUsers
            .AnyAsync(x => x.EformUserId == userId && x.SecurityGroup.Name == "eForm admins");

    /// <summary>What the signed-in caller may change on an assigned site.</summary>
    private enum AssignedSiteAccess
    {
        /// <summary>Nothing; the update is refused.</summary>
        None,

        /// <summary>The worker's time settings, but not the manager role or the
        /// tags the worker manages.</summary>
        Settings,

        /// <summary>Everything, manager role and managing tags included.</summary>
        Full
    }

    /// <summary>
    /// Administrators get <see cref="AssignedSiteAccess.Full"/>. Other users get
    /// <see cref="AssignedSiteAccess.Settings"/> when one of their security groups
    /// grants the core device-users update permission - the permission the
    /// worker edit dialog already needs to save the worker itself. Read from the
    /// database rather than from the request's claims, so the answer does not
    /// depend on the host's in-memory claims cache.
    /// </summary>
    private async Task<AssignedSiteAccess> GetAssignedSiteAccessAsync()
    {
        if (baseDbContext == null)
        {
            return AssignedSiteAccess.None;
        }

        var currentUser = await userService.GetCurrentUserAsync();
        if (currentUser == null)
        {
            return AssignedSiteAccess.None;
        }

        if (await IsAdminAsync(currentUser.Id))
        {
            return AssignedSiteAccess.Full;
        }

        var mayUpdateDeviceUsers = await baseDbContext.SecurityGroupUsers
            .Where(x => x.EformUserId == currentUser.Id)
            .Join(baseDbContext.GroupPermissions,
                groupUser => groupUser.SecurityGroupId,
                groupPermission => groupPermission.SecurityGroupId,
                (_, groupPermission) => groupPermission.Permission.ClaimName)
            .AnyAsync(claimName => claimName == AuthConsts.EformClaims.DeviceUsersClaims.Update);

        return mayUpdateDeviceUsers ? AssignedSiteAccess.Settings : AssignedSiteAccess.None;
    }

    /// <summary>
    /// Makes the site's live managing tags exactly <paramref name="tagIds"/>.
    /// </summary>
    private async Task UpdateManagingTagsAsync(int assignedSiteId, List<int>? tagIds)
    {
        // Removed rows are loaded too: the unique index on
        // (AssignedSiteId, TagId) also covers soft-deleted rows, so a tag that is
        // given back must revive its old row instead of inserting a new one.
        var managingTagRows = await dbContext.AssignedSiteManagingTags
            .Where(x => x.AssignedSiteId == assignedSiteId)
            .ToListAsync();

        var managingTagIds = tagIds?.ToHashSet() ?? new HashSet<int>();

        foreach (var row in managingTagRows)
        {
            var wanted = managingTagIds.Contains(row.TagId);
            var removed = row.WorkflowState == Constants.WorkflowStates.Removed;
            if (!wanted && !removed)
            {
                row.UpdatedByUserId = userService.UserId;
                await row.Delete(dbContext);
            }
            else if (wanted && removed)
            {
                row.WorkflowState = Constants.WorkflowStates.Created;
                row.UpdatedByUserId = userService.UserId;
                await row.Update(dbContext);
            }
        }

        var knownTagIds = managingTagRows.Select(x => x.TagId).ToHashSet();
        foreach (var tagId in managingTagIds.Except(knownTagIds))
        {
            var newManagingTag = new AssignedSiteManagingTag
            {
                AssignedSiteId = assignedSiteId,
                TagId = tagId,
                CreatedByUserId = userService.UserId,
                UpdatedByUserId = userService.UserId
            };
            await newManagingTag.Create(dbContext);
        }
    }

    public async Task<OperationResult> UpdateAssignedSite(Infrastructure.Models.Settings.AssignedSite site)
    {
        // Checked here, not only on the controller, so every entry point gets the
        // same rule: users who may edit workers change the time settings, and the
        // manager role, managing tags and INTECT employment are only changed by
        // administrators.
        var access = await GetAssignedSiteAccessAsync();
        if (access == AssignedSiteAccess.None)
        {
            return new OperationResult(false, localizationService.GetString("NoPermissionToUpdateAssignedSite"));
        }
        var isAdmin = access == AssignedSiteAccess.Full;

        var siteId = site.SiteId;
        var dbAssignedSite = await dbContext.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync(x => x.SiteId == siteId);
        if (dbAssignedSite == null)
        {
            return new OperationDataResult<Infrastructure.Models.Settings.AssignedSite>(false, "Site not found");
        }

        // #5489: a worker with an active PlanPattern takes their plan from it,
        // so the sheet must not take them back, whatever the dialog posts.
        // A worker without one takes the requested value, as before.
        var hasActivePlanPattern = await dbContext.PlanPatterns
            .AnyAsync(x => x.AssignedSiteId == dbAssignedSite.Id
                           && x.WorkflowState != Constants.WorkflowStates.Removed);
        dbAssignedSite.UseGoogleSheetAsDefault = site.UseGoogleSheetAsDefault && !hasActivePlanPattern;
        dbAssignedSite.UseOnlyPlanHours = site.UseOnlyPlanHours;
        dbAssignedSite.AllowEditOfRegistrations = site.AllowEditOfRegistrations;
        dbAssignedSite.AllowPersonalTimeRegistration = site.AllowPersonalTimeRegistration;
        dbAssignedSite.AllowAcceptOfPlannedHours = site.AllowAcceptOfPlannedHours;
        // Captured before the assignment below: the login is only touched when the
        // resignation actually changes. An unrelated settings save must not re-assert
        // account state - not least because a body that omits "resigned" deserializes
        // to false, and that would silently re-enable a disabled account.
        var wasResigned = dbAssignedSite.Resigned;

        dbAssignedSite.Resigned = site.Resigned;
        // UseOneMinuteIntervals / UseOneMinuteIntervalsFrom are deliberately NOT
        // taken from the client (#1740): every site runs on 1-minute intervals —
        // new sites are created on, existing ones are switched with a recorded
        // cut-over date — and the settings checkbox is gone. A stale client that
        // still sends the flag must neither turn a site off or on nor restamp
        // its cut-over date, which the flex chain relies on for older days.
        dbAssignedSite.UsePunchClock = site.UsePunchClock;
        dbAssignedSite.UseDetailedPauseEditing = site.UseDetailedPauseEditing;
        dbAssignedSite.AutoBreakCalculationActive = site.AutoBreakCalculationActive;
        dbAssignedSite.OverMidnight = site.OverMidnight;
        dbAssignedSite.PayRuleSetId = site.PayRuleSetId;
        // The INTECT match decides whose payroll the hours land in, so like the manager role
        // only an administrator changes it.
        var intectEmploymentChanged = isAdmin
            && dbAssignedSite.IntectUserEmploymentId != site.IntectUserEmploymentId;
        if (intectEmploymentChanged)
        {
            dbAssignedSite.IntectUserEmploymentId = site.IntectUserEmploymentId;
        }

        dbAssignedSite.StartMonday = site.StartMonday;
        dbAssignedSite.StartTuesday = site.StartTuesday;
        dbAssignedSite.StartWednesday = site.StartWednesday;
        dbAssignedSite.StartThursday = site.StartThursday;
        dbAssignedSite.StartFriday = site.StartFriday;
        dbAssignedSite.StartSaturday = site.StartSaturday;
        dbAssignedSite.StartSunday = site.StartSunday;
        dbAssignedSite.EndMonday = site.EndMonday;
        dbAssignedSite.EndTuesday = site.EndTuesday;
        dbAssignedSite.EndWednesday = site.EndWednesday;
        dbAssignedSite.EndThursday = site.EndThursday;
        dbAssignedSite.EndFriday = site.EndFriday;
        dbAssignedSite.EndSaturday = site.EndSaturday;
        dbAssignedSite.EndSunday = site.EndSunday;
        dbAssignedSite.BreakMonday = site.BreakMonday;
        dbAssignedSite.BreakTuesday = site.BreakTuesday;
        dbAssignedSite.BreakWednesday = site.BreakWednesday;
        dbAssignedSite.BreakThursday = site.BreakThursday;
        dbAssignedSite.BreakFriday = site.BreakFriday;
        dbAssignedSite.BreakSaturday = site.BreakSaturday;
        dbAssignedSite.BreakSunday = site.BreakSunday;
        dbAssignedSite.StartMonday2NdShift = site.StartMonday2NdShift;
        dbAssignedSite.StartTuesday2NdShift = site.StartTuesday2NdShift;
        dbAssignedSite.StartWednesday2NdShift = site.StartWednesday2NdShift;
        dbAssignedSite.StartThursday2NdShift = site.StartThursday2NdShift;
        dbAssignedSite.StartFriday2NdShift = site.StartFriday2NdShift;
        dbAssignedSite.StartSaturday2NdShift = site.StartSaturday2NdShift;
        dbAssignedSite.StartSunday2NdShift = site.StartSunday2NdShift;
        dbAssignedSite.EndMonday2NdShift = site.EndMonday2NdShift;
        dbAssignedSite.EndTuesday2NdShift = site.EndTuesday2NdShift;
        dbAssignedSite.EndWednesday2NdShift = site.EndWednesday2NdShift;
        dbAssignedSite.EndThursday2NdShift = site.EndThursday2NdShift;
        dbAssignedSite.EndFriday2NdShift = site.EndFriday2NdShift;
        dbAssignedSite.EndSaturday2NdShift = site.EndSaturday2NdShift;
        dbAssignedSite.EndSunday2NdShift = site.EndSunday2NdShift;
        dbAssignedSite.BreakMonday2NdShift = site.BreakMonday2NdShift;
        dbAssignedSite.BreakTuesday2NdShift = site.BreakTuesday2NdShift;
        dbAssignedSite.BreakWednesday2NdShift = site.BreakWednesday2NdShift;
        dbAssignedSite.BreakThursday2NdShift = site.BreakThursday2NdShift;
        dbAssignedSite.BreakFriday2NdShift = site.BreakFriday2NdShift;
        dbAssignedSite.BreakSaturday2NdShift = site.BreakSaturday2NdShift;
        dbAssignedSite.BreakSunday2NdShift = site.BreakSunday2NdShift;
        if (dbAssignedSite.AutoBreakCalculationActive)
        {
            dbAssignedSite.MondayBreakMinutesDivider = site.AutoBreakSettings.Monday.BreakMinutesDivider;
            dbAssignedSite.MondayBreakMinutesPrDivider = site.AutoBreakSettings.Monday.BreakMinutesPrDivider;
            dbAssignedSite.MondayBreakMinutesUpperLimit = site.AutoBreakSettings.Monday.BreakMinutesUpperLimit;
            dbAssignedSite.TuesdayBreakMinutesDivider = site.AutoBreakSettings.Tuesday.BreakMinutesDivider;
            dbAssignedSite.TuesdayBreakMinutesPrDivider = site.AutoBreakSettings.Tuesday.BreakMinutesPrDivider;
            dbAssignedSite.TuesdayBreakMinutesUpperLimit = site.AutoBreakSettings.Tuesday.BreakMinutesUpperLimit;
            dbAssignedSite.WednesdayBreakMinutesDivider = site.AutoBreakSettings.Wednesday.BreakMinutesDivider;
            dbAssignedSite.WednesdayBreakMinutesPrDivider = site.AutoBreakSettings.Wednesday.BreakMinutesPrDivider;
            dbAssignedSite.WednesdayBreakMinutesUpperLimit =
                site.AutoBreakSettings.Wednesday.BreakMinutesUpperLimit;
            dbAssignedSite.ThursdayBreakMinutesDivider = site.AutoBreakSettings.Thursday.BreakMinutesDivider;
            dbAssignedSite.ThursdayBreakMinutesPrDivider = site.AutoBreakSettings.Thursday.BreakMinutesPrDivider;
            dbAssignedSite.ThursdayBreakMinutesUpperLimit = site.AutoBreakSettings.Thursday.BreakMinutesUpperLimit;
            dbAssignedSite.FridayBreakMinutesDivider = site.AutoBreakSettings.Friday.BreakMinutesDivider;
            dbAssignedSite.FridayBreakMinutesPrDivider = site.AutoBreakSettings.Friday.BreakMinutesPrDivider;
            dbAssignedSite.FridayBreakMinutesUpperLimit = site.AutoBreakSettings.Friday.BreakMinutesUpperLimit;
            dbAssignedSite.SaturdayBreakMinutesDivider = site.AutoBreakSettings.Saturday.BreakMinutesDivider;
            dbAssignedSite.SaturdayBreakMinutesPrDivider = site.AutoBreakSettings.Saturday.BreakMinutesPrDivider;
            dbAssignedSite.SaturdayBreakMinutesUpperLimit = site.AutoBreakSettings.Saturday.BreakMinutesUpperLimit;
            dbAssignedSite.SundayBreakMinutesDivider = site.AutoBreakSettings.Sunday.BreakMinutesDivider;
            dbAssignedSite.SundayBreakMinutesPrDivider = site.AutoBreakSettings.Sunday.BreakMinutesPrDivider;
            dbAssignedSite.SundayBreakMinutesUpperLimit = site.AutoBreakSettings.Sunday.BreakMinutesUpperLimit;
        }
        dbAssignedSite.MondayPlanHours = site.MondayPlanHours;
        dbAssignedSite.TuesdayPlanHours = site.TuesdayPlanHours;
        dbAssignedSite.WednesdayPlanHours = site.WednesdayPlanHours;
        dbAssignedSite.ThursdayPlanHours = site.ThursdayPlanHours;
        dbAssignedSite.FridayPlanHours = site.FridayPlanHours;
        dbAssignedSite.SaturdayPlanHours = site.SaturdayPlanHours;
        dbAssignedSite.SundayPlanHours = site.SundayPlanHours;
        dbAssignedSite.UsePunchClockWithAllowRegisteringInHistory = site.UsePunchClockWithAllowRegisteringInHistory;
        dbAssignedSite.ThirdShiftActive = site.ThirdShiftActive;
        dbAssignedSite.FourthShiftActive = site.FourthShiftActive;
        dbAssignedSite.FifthShiftActive = site.FifthShiftActive;
        dbAssignedSite.DaysBackInTimeAllowedEditing = site.DaysBackInTimeAllowedEditing;
        dbAssignedSite.DaysBackInTimeAllowedEditingEnabled = site.DaysBackInTimeAllowedEditingEnabled;
        dbAssignedSite.Resigned = site.Resigned;
        // Only a resigned site has a resignation date (base 10.0.67 made the
        // column nullable and cleared it on every other site). The web dialog
        // posts "today" for a worker who is not resigned and ignores the value
        // it reads back for one, so storing null here is invisible to it.
        dbAssignedSite.ResignedAtDate = site.Resigned ? site.ResignedAtDate : null;

        var globalSettings = await dbContext.PluginConfigurationValues.AsNoTracking().FirstOrDefaultAsync(x => x.Name == "TimePlanningBaseSettings:GpsEnabled");
        if (globalSettings != null)
        {
            dbAssignedSite.GpsEnabled = globalSettings.Value == "1";
        }

        // dbAssignedSite.GpsEnabled = site.GpsEnabled;
        dbAssignedSite.SnapshotEnabled = site.SnapshotEnabled;
        if (isAdmin)
        {
            dbAssignedSite.IsManager = site.IsManager;
        }

        await dbAssignedSite.Update(dbContext);

        if (intectEmploymentChanged)
        {
            await PayrollTransferStatus.MarkPendingMoveAsync(dbContext, dbAssignedSite.SiteId);
        }

        if (site.Resigned != wasResigned)
        {
            await SyncLoginStateAsync(dbAssignedSite.SiteId, site.Resigned).ConfigureAwait(false);
        }

        // Fire-and-forget: tell the worker's device(s) that their assigned-site
        // settings changed so personal mode can auto-refresh. Sent AFTER the row
        // is committed; a push failure must NEVER fail the settings update.
        try
        {
            await pushNotificationService.SendToSiteAsync(
                dbAssignedSite.SiteId,
                title: "",
                body: "",
                data: new Dictionary<string, string> { { "type", "settings_changed" } },
                minBuild: MinSettingsChangedPushBuild);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to send settings_changed push for SdkSiteId {SdkSiteId}",
                dbAssignedSite.SiteId);
        }

        if (isAdmin)
        {
            await UpdateManagingTagsAsync(dbAssignedSite.Id, site.ManagingTagIds);
        }

        if (dbAssignedSite.UseGoogleSheetAsDefault)
            return new OperationResult(true, localizationService.GetString("AssignedSiteUpdatedSuccessfuly"));
        // NO DAY-LOCK GUARD IS NEEDED HERE, and this is not an oversight.
        // Everything below only reads, creates or writes rows with
        // Date >= today (UTC midnight). A locked day is always strictly in the
        // past: PlanRegistration.Reconciled has exactly one writer
        // (TimePlanningPlanningService.SetReconciledAsync), and the only two
        // callers that set it TRUE -- Reconcile and ReconcileThrough -- both
        // gate on DayLockHelper.CanReconcile, which requires date < UtcNow.Date.
        // (Unreconcile is the third caller and only ever sets it false, which
        // removes a boundary.) So no boundary can be today or later, whichever
        // order days were reconciled in. Both sides compare against UtcNow.Date,
        // which makes the two ranges disjoint: no write from here can reach a
        // locked row.
        var midnight = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, 0, 0, 0);
        var planRegistrationsFromTodayAndForward = await dbContext.PlanRegistrations
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.SdkSitId == siteId)
            .Where(x => x.Date >= midnight)
            .OrderBy(x => x.Date)
            .ToListAsync();

        if (planRegistrationsFromTodayAndForward.Count == 0)
        {
            // create new plannings for 30 days as of today and forward
            for (int i = 0; i < 30; i++)
            {
                var newPlanRegistration = new PlanRegistration
                {
                    Date = midnight.AddDays(i),
                    SdkSitId = siteId,
                    CreatedByUserId = userService.UserId,
                    UpdatedByUserId = userService.UserId
                };

                await newPlanRegistration.Create(dbContext);
            }
        } else
        {
            if (planRegistrationsFromTodayAndForward.Count < 30)
            {
                // we need to fill all the gaps from today and forward with a new planning
                var datesInPeriod = planRegistrationsFromTodayAndForward.Select(x => x.Date).ToList();
                var missingDates = new List<DateTime>();
                for (int i = 0; i < 30; i++)
                {
                    var date = midnight.AddDays(i);
                    if (!datesInPeriod.Contains(date))
                    {
                        missingDates.Add(date);
                    }
                }

                foreach (var missingDate in missingDates)
                {
                    var newPlanRegistration = new PlanRegistration
                    {
                        Date = missingDate,
                        SdkSitId = siteId,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };

                    await newPlanRegistration.Create(dbContext);
                }
            }
        }

        planRegistrationsFromTodayAndForward = await dbContext.PlanRegistrations
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.SdkSitId == siteId)
            .Where(x => x.Date >= midnight)
            .OrderBy(x => x.Date)
            .ToListAsync();

        // #5489: null for a worker without a pattern, which leaves the loop
        // below exactly as it was.
        var planPattern = await PlanPatternPlanner.LoadActivePatternAsync(dbContext, dbAssignedSite.Id);

        foreach (var planRegistration in planRegistrationsFromTodayAndForward)
        {
            // The new template only reaches days nobody has touched (#5574):
            // a day an admin edited by hand (PlanChangedByAdmin, the same rule
            // PlanRegistrationHelper.UpdatePlanRegistrationsInPeriod applies)
            // and an absence day keep their plan hours and shifts.
            if (planRegistration.PlanChangedByAdmin || IsAbsenceDay(planRegistration))
            {
                continue;
            }

            // #5489: a worker's active PlanPattern replaces the weekday
            // template on the dates it governs.
            if (PlanPatternPlanner.TryApply(planPattern, planRegistration, logger))
            {
                await planRegistration.Update(dbContext);
                continue;
            }

            var dayOfWeek = planRegistration.Date.DayOfWeek;
            switch (dayOfWeek)
            {
                case DayOfWeek.Monday:
                    planRegistration.PlanHours = dbAssignedSite.MondayPlanHours != 0 ? (double)dbAssignedSite.MondayPlanHours / 60 : 0;
                    if (!dbAssignedSite.UseOnlyPlanHours)
                    {
                        planRegistration.PlannedStartOfShift1 = dbAssignedSite.StartMonday ?? 0;
                        planRegistration.PlannedEndOfShift1 = dbAssignedSite.EndMonday ?? 0;
                        planRegistration.PlannedBreakOfShift1 = dbAssignedSite.BreakMonday ?? 0;
                        planRegistration.PlannedStartOfShift2 = dbAssignedSite.StartMonday2NdShift ?? 0;
                        planRegistration.PlannedEndOfShift2 = dbAssignedSite.EndMonday2NdShift ?? 0;
                        planRegistration.PlannedBreakOfShift2 = dbAssignedSite.BreakMonday2NdShift ?? 0;
                        planRegistration.PlannedStartOfShift3 = dbAssignedSite.StartMonday3RdShift ?? 0;
                        planRegistration.PlannedEndOfShift3 = dbAssignedSite.EndMonday3RdShift ?? 0;
                        planRegistration.PlannedBreakOfShift3 = dbAssignedSite.BreakMonday3RdShift ?? 0;
                        planRegistration.PlannedStartOfShift4 = dbAssignedSite.StartMonday4ThShift ?? 0;
                        planRegistration.PlannedEndOfShift4 = dbAssignedSite.EndMonday4ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift4 = dbAssignedSite.BreakMonday4ThShift ?? 0;
                        planRegistration.PlannedStartOfShift5 = dbAssignedSite.StartMonday5ThShift ?? 0;
                        planRegistration.PlannedEndOfShift5 = dbAssignedSite.EndMonday5ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift5 = dbAssignedSite.BreakMonday5ThShift ?? 0;
                    }

                    break;
                case DayOfWeek.Tuesday:
                    planRegistration.PlanHours = dbAssignedSite.TuesdayPlanHours != 0 ? (double)dbAssignedSite.TuesdayPlanHours / 60 : 0;
                    if (!dbAssignedSite.UseOnlyPlanHours)
                    {
                        planRegistration.PlannedStartOfShift1 = dbAssignedSite.StartTuesday ?? 0;
                        planRegistration.PlannedEndOfShift1 = dbAssignedSite.EndTuesday ?? 0;
                        planRegistration.PlannedBreakOfShift1 = dbAssignedSite.BreakTuesday ?? 0;
                        planRegistration.PlannedStartOfShift2 = dbAssignedSite.StartTuesday2NdShift ?? 0;
                        planRegistration.PlannedEndOfShift2 = dbAssignedSite.EndTuesday2NdShift ?? 0;
                        planRegistration.PlannedBreakOfShift2 = dbAssignedSite.BreakTuesday2NdShift ?? 0;
                        planRegistration.PlannedStartOfShift3 = dbAssignedSite.StartTuesday3RdShift ?? 0;
                        planRegistration.PlannedEndOfShift3 = dbAssignedSite.EndTuesday3RdShift ?? 0;
                        planRegistration.PlannedBreakOfShift3 = dbAssignedSite.BreakTuesday3RdShift ?? 0;
                        planRegistration.PlannedStartOfShift4 = dbAssignedSite.StartTuesday4ThShift ?? 0;
                        planRegistration.PlannedEndOfShift4 = dbAssignedSite.EndTuesday4ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift4 = dbAssignedSite.BreakTuesday4ThShift ?? 0;
                        planRegistration.PlannedStartOfShift5 = dbAssignedSite.StartTuesday5ThShift ?? 0;
                        planRegistration.PlannedEndOfShift5 = dbAssignedSite.EndTuesday5ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift5 = dbAssignedSite.BreakTuesday5ThShift ?? 0;
                    }

                    break;
                case DayOfWeek.Wednesday:
                    planRegistration.PlanHours = dbAssignedSite.WednesdayPlanHours != 0 ? (double)dbAssignedSite.WednesdayPlanHours / 60 : 0;
                    if (!dbAssignedSite.UseOnlyPlanHours)
                    {
                        planRegistration.PlannedStartOfShift1 = dbAssignedSite.StartWednesday ?? 0;
                        planRegistration.PlannedEndOfShift1 = dbAssignedSite.EndWednesday ?? 0;
                        planRegistration.PlannedBreakOfShift1 = dbAssignedSite.BreakWednesday ?? 0;
                        planRegistration.PlannedStartOfShift2 = dbAssignedSite.StartWednesday2NdShift ?? 0;
                        planRegistration.PlannedEndOfShift2 = dbAssignedSite.EndWednesday2NdShift ?? 0;
                        planRegistration.PlannedBreakOfShift2 = dbAssignedSite.BreakWednesday2NdShift ?? 0;
                        planRegistration.PlannedStartOfShift3 = dbAssignedSite.StartWednesday3RdShift ?? 0;
                        planRegistration.PlannedEndOfShift3 = dbAssignedSite.EndWednesday3RdShift ?? 0;
                        planRegistration.PlannedBreakOfShift3 = dbAssignedSite.BreakWednesday3RdShift ?? 0;
                        planRegistration.PlannedStartOfShift4 = dbAssignedSite.StartWednesday4ThShift ?? 0;
                        planRegistration.PlannedEndOfShift4 = dbAssignedSite.EndWednesday4ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift4 = dbAssignedSite.BreakWednesday4ThShift ?? 0;
                        planRegistration.PlannedStartOfShift5 = dbAssignedSite.StartWednesday5ThShift ?? 0;
                        planRegistration.PlannedEndOfShift5 = dbAssignedSite.EndWednesday5ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift5 = dbAssignedSite.BreakWednesday5ThShift ?? 0;
                    }

                    break;
                case DayOfWeek.Thursday:
                    planRegistration.PlanHours = dbAssignedSite.ThursdayPlanHours != 0 ? (double)dbAssignedSite.ThursdayPlanHours / 60 : 0;
                    if (!dbAssignedSite.UseOnlyPlanHours)
                    {
                        planRegistration.PlannedStartOfShift1 = dbAssignedSite.StartThursday ?? 0;
                        planRegistration.PlannedEndOfShift1 = dbAssignedSite.EndThursday ?? 0;
                        planRegistration.PlannedBreakOfShift1 = dbAssignedSite.BreakThursday ?? 0;
                        planRegistration.PlannedStartOfShift2 = dbAssignedSite.StartThursday2NdShift ?? 0;
                        planRegistration.PlannedEndOfShift2 = dbAssignedSite.EndThursday2NdShift ?? 0;
                        planRegistration.PlannedBreakOfShift2 = dbAssignedSite.BreakThursday2NdShift ?? 0;
                        planRegistration.PlannedStartOfShift3 = dbAssignedSite.StartThursday3RdShift ?? 0;
                        planRegistration.PlannedEndOfShift3 = dbAssignedSite.EndThursday3RdShift ?? 0;
                        planRegistration.PlannedBreakOfShift3 = dbAssignedSite.BreakThursday3RdShift ?? 0;
                        planRegistration.PlannedStartOfShift4 = dbAssignedSite.StartThursday4ThShift ?? 0;
                        planRegistration.PlannedEndOfShift4 = dbAssignedSite.EndThursday4ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift4 = dbAssignedSite.BreakThursday4ThShift ?? 0;
                        planRegistration.PlannedStartOfShift5 = dbAssignedSite.StartThursday5ThShift ?? 0;
                        planRegistration.PlannedEndOfShift5 = dbAssignedSite.EndThursday5ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift5 = dbAssignedSite.BreakThursday5ThShift ?? 0;
                    }

                    break;
                case DayOfWeek.Friday:
                    planRegistration.PlanHours = dbAssignedSite.FridayPlanHours != 0 ? (double)dbAssignedSite.FridayPlanHours / 60 : 0;
                    if (!dbAssignedSite.UseOnlyPlanHours)
                    {
                        planRegistration.PlannedStartOfShift1 = dbAssignedSite.StartFriday ?? 0;
                        planRegistration.PlannedEndOfShift1 = dbAssignedSite.EndFriday ?? 0;
                        planRegistration.PlannedBreakOfShift1 = dbAssignedSite.BreakFriday ?? 0;
                        planRegistration.PlannedStartOfShift2 = dbAssignedSite.StartFriday2NdShift ?? 0;
                        planRegistration.PlannedEndOfShift2 = dbAssignedSite.EndFriday2NdShift ?? 0;
                        planRegistration.PlannedBreakOfShift2 = dbAssignedSite.BreakFriday2NdShift ?? 0;
                        planRegistration.PlannedStartOfShift3 = dbAssignedSite.StartFriday3RdShift ?? 0;
                        planRegistration.PlannedEndOfShift3 = dbAssignedSite.EndFriday3RdShift ?? 0;
                        planRegistration.PlannedBreakOfShift3 = dbAssignedSite.BreakFriday3RdShift ?? 0;
                        planRegistration.PlannedStartOfShift4 = dbAssignedSite.StartFriday4ThShift ?? 0;
                        planRegistration.PlannedEndOfShift4 = dbAssignedSite.EndFriday4ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift4 = dbAssignedSite.BreakFriday4ThShift ?? 0;
                        planRegistration.PlannedStartOfShift5 = dbAssignedSite.StartFriday5ThShift ?? 0;
                        planRegistration.PlannedEndOfShift5 = dbAssignedSite.EndFriday5ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift5 = dbAssignedSite.BreakFriday5ThShift ?? 0;
                    }

                    break;
                case DayOfWeek.Saturday:
                    planRegistration.PlanHours = dbAssignedSite.SaturdayPlanHours != 0 ? (double)dbAssignedSite.SaturdayPlanHours / 60 : 0;
                    if (!dbAssignedSite.UseOnlyPlanHours)
                    {
                        planRegistration.PlannedStartOfShift1 = dbAssignedSite.StartSaturday ?? 0;
                        planRegistration.PlannedEndOfShift1 = dbAssignedSite.EndSaturday ?? 0;
                        planRegistration.PlannedBreakOfShift1 = dbAssignedSite.BreakSaturday ?? 0;
                        planRegistration.PlannedStartOfShift2 = dbAssignedSite.StartSaturday2NdShift ?? 0;
                        planRegistration.PlannedEndOfShift2 = dbAssignedSite.EndSaturday2NdShift ?? 0;
                        planRegistration.PlannedBreakOfShift2 = dbAssignedSite.BreakSaturday2NdShift ?? 0;
                        planRegistration.PlannedStartOfShift3 = dbAssignedSite.StartSaturday3RdShift ?? 0;
                        planRegistration.PlannedEndOfShift3 = dbAssignedSite.EndSaturday3RdShift ?? 0;
                        planRegistration.PlannedBreakOfShift3 = dbAssignedSite.BreakSaturday3RdShift ?? 0;
                        planRegistration.PlannedStartOfShift4 = dbAssignedSite.StartSaturday4ThShift ?? 0;
                        planRegistration.PlannedEndOfShift4 = dbAssignedSite.EndSaturday4ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift4 = dbAssignedSite.BreakSaturday4ThShift ?? 0;
                        planRegistration.PlannedStartOfShift5 = dbAssignedSite.StartSaturday5ThShift ?? 0;
                        planRegistration.PlannedEndOfShift5 = dbAssignedSite.EndSaturday5ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift5 = dbAssignedSite.BreakSaturday5ThShift ?? 0;
                    }

                    break;
                case DayOfWeek.Sunday:
                    planRegistration.PlanHours = dbAssignedSite.SundayPlanHours != 0 ? (double)dbAssignedSite.SundayPlanHours / 60 : 0;
                    if (!dbAssignedSite.UseOnlyPlanHours)
                    {
                        planRegistration.PlannedStartOfShift1 = dbAssignedSite.StartSunday ?? 0;
                        planRegistration.PlannedEndOfShift1 = dbAssignedSite.EndSunday ?? 0;
                        planRegistration.PlannedBreakOfShift1 = dbAssignedSite.BreakSunday ?? 0;
                        planRegistration.PlannedStartOfShift2 = dbAssignedSite.StartSunday2NdShift ?? 0;
                        planRegistration.PlannedEndOfShift2 = dbAssignedSite.EndSunday2NdShift ?? 0;
                        planRegistration.PlannedBreakOfShift2 = dbAssignedSite.BreakSunday2NdShift ?? 0;
                        planRegistration.PlannedStartOfShift3 = dbAssignedSite.StartSunday3RdShift ?? 0;
                        planRegistration.PlannedEndOfShift3 = dbAssignedSite.EndSunday3RdShift ?? 0;
                        planRegistration.PlannedBreakOfShift3 = dbAssignedSite.BreakSunday3RdShift ?? 0;
                        planRegistration.PlannedStartOfShift4 = dbAssignedSite.StartSunday4ThShift ?? 0;
                        planRegistration.PlannedEndOfShift4 = dbAssignedSite.EndSunday4ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift4 = dbAssignedSite.BreakSunday4ThShift ?? 0;
                        planRegistration.PlannedStartOfShift5 = dbAssignedSite.StartSunday5ThShift ?? 0;
                        planRegistration.PlannedEndOfShift5 = dbAssignedSite.EndSunday5ThShift ?? 0;
                        planRegistration.PlannedBreakOfShift5 = dbAssignedSite.BreakSunday5ThShift ?? 0;
                    }

                    break;
            }

            await planRegistration.Update(dbContext);
        }

        return new OperationResult(true, localizationService.GetString("AssignedSiteUpdatedSuccessfuly"));
    }

    private static bool IsAbsenceDay(PlanRegistration planRegistration) =>
        planRegistration.OnVacation
        || planRegistration.Sick
        || planRegistration.OtherAllowedAbsence
        || planRegistration.AbsenceWithoutPermission
        || planRegistration.MessageId != null;

    /// <summary>
    /// When the worker first clocked in today: the earliest StartNStartedAt
    /// of the day's row, or null when no shift has started (#1742). The
    /// registration-device worker list shows it next to each worker.
    /// </summary>
    private static DateTime? FirstShiftStartedAt(PlanRegistration? planRegistration)
    {
        if (planRegistration == null)
        {
            return null;
        }

        // Min over DateTime? skips nulls, and is null when all are.
        return new[]
        {
            planRegistration.Start1StartedAt,
            planRegistration.Start2StartedAt,
            planRegistration.Start3StartedAt,
            planRegistration.Start4StartedAt,
            planRegistration.Start5StartedAt
        }.Min();
    }
}
