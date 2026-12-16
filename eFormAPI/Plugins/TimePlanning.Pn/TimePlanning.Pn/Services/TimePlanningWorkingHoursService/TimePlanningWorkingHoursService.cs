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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using DocumentFormat.OpenXml;
using Microsoft.AspNetCore.Http;
using TimePlanning.Pn.Resources;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using Sentry;
using TimePlanning.Pn.Infrastructure.Helpers;
using TimePlanning.Pn.Infrastructure.Interceptors;
using TimePlanning.Pn.Infrastructure.Data.Seed.Data;
using Microting.TimePlanningBase.Infrastructure.Helpers;
using TimePlanning.Pn.Infrastructure.Models.WorkingHours.UpdateCreate;
using TimePlanning.Pn.Infrastructure.PayrollPush;

namespace TimePlanning.Pn.Services.TimePlanningWorkingHoursService;

using System;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Models.Settings;
using Infrastructure.Models.WorkingHours.Index;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.TimePlanningBase.Infrastructure.Data;
using TimePlanningLocalizationService;

/// <summary>
/// TimePlanningWorkingHoursService
/// </summary>
public class TimePlanningWorkingHoursService(
    ILogger<TimePlanningWorkingHoursService> logger,
    TimePlanningPnDbContext dbContext,
    IUserService userService,
    ITimePlanningLocalizationService localizationService,
    BaseDbContext baseDbContext,
    IPluginDbOptions<TimePlanningBaseSettings> options,
    IEFormCoreService coreHelper)
    : ITimePlanningWorkingHoursService
{
    /// <summary>
    /// The set of sites the signed-in caller may see — the same scope the
    /// planning board and the export dialog's worker count apply. Check
    /// <see cref="SiteScope.ErrorKey"/> before reading anything else.
    /// </summary>
    private async Task<SiteScope> ResolveScopeAsync(MicrotingDbContext sdkContext)
    {
        var assignedSites = await dbContext.AssignedSites
            .AsNoTracking()
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        return await SiteScopeResolver
            .ResolveForCurrentUserAsync(assignedSites, dbContext, sdkContext, baseDbContext, userService)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Null when the signed-in caller may see <paramref name="siteId"/>,
    /// otherwise the localization key to refuse with.
    /// </summary>
    /// <remarks>
    /// Every site-specific reason answers with the SAME key on purpose. An
    /// unknown site id, a site whose AssignedSite is removed, and a real site
    /// belonging to somebody else are indistinguishable to the caller —
    /// otherwise the two different 400 bodies let anyone enumerate which site
    /// ids exist. The caller-specific keys the resolver itself returns
    /// (UserNotFound and friends) do not reopen that: they depend only on who
    /// is asking, so they are the same for every id that caller tries.
    ///
    /// An unknown id is refused for an admin too, and that is what makes the
    /// two cases collapse: no AssignedSite row means the id is in nobody's
    /// scope, admin's included.
    /// </remarks>
    private async Task<string?> ResolveSiteAccessErrorAsync(int siteId, MicrotingDbContext sdkContext)
    {
        var scope = await ResolveScopeAsync(sdkContext);
        if (scope.ErrorKey != null)
        {
            return scope.ErrorKey;
        }

        return scope.Narrow([siteId]).Count == 0 ? "SiteNotFound" : null;
    }

    /// <summary>
    /// The working-hours grid for one site. SiteId comes from the request body,
    /// so the caller's scope is checked here before any data is read; the export
    /// paths call <see cref="IndexUnscoped"/> instead, having resolved the very
    /// same scope once for the whole workbook.
    /// </summary>
    public async Task<OperationDataResult<List<TimePlanningWorkingHoursModel>>> Index(
        TimePlanningWorkingHoursRequestModel model)
    {
        try
        {
            var core = await coreHelper.GetCore();
            await using var sdkDbContext = core.DbContextHelper.GetDbContext();
            var accessError = await ResolveSiteAccessErrorAsync(model.SiteId, sdkDbContext);
            if (accessError != null)
            {
                return new OperationDataResult<List<TimePlanningWorkingHoursModel>>(
                    false, localizationService.GetString(accessError));
            }
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
            return new OperationDataResult<List<TimePlanningWorkingHoursModel>>(
                false, localizationService.GetString("ErrorWhileObtainingPlannings"));
        }

        return await IndexUnscoped(model);
    }

    /// <summary>
    /// <see cref="Index"/> without the caller-scope check. Private, and named
    /// for what it omits: every caller must have established that the signed-in
    /// user may see <c>model.SiteId</c> before calling it.
    /// </summary>
    private async Task<OperationDataResult<List<TimePlanningWorkingHoursModel>>> IndexUnscoped(
        TimePlanningWorkingHoursRequestModel model)
    {
        try
        {
            model.DateFrom = new DateTime(model.DateFrom.Year, model.DateFrom.Month, model.DateFrom.Day, 0, 0, 0);
            model.DateTo = new DateTime(model.DateTo.Year, model.DateTo.Month, model.DateTo.Day, 0, 0, 0);
            var core = await coreHelper.GetCore();
            await using var sdkDbContext = core.DbContextHelper.GetDbContext();
            var maxDaysEditable = options.Value.MaxDaysEditable;
            var language = await userService.GetCurrentUserLanguage();
            var ci = new CultureInfo(language.LanguageCode);
            List<(DateTime, string)> tupleValueList = new();
            var site = await sdkDbContext.Sites
                .AsNoTracking()
                .Where(x => x.MicrotingUid == model.SiteId)
                .Select(x => new
                {
                    x.Id,
                    x.Name
                })
                .FirstAsync();

            // Phase 2: look up the assigned site so we can fork the SumFlex
            // recompute chain to use *InSeconds as the source of truth when
            // UseOneMinuteIntervals is on.
            var assignedSite = await dbContext.AssignedSites
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(x => x.SiteId == model.SiteId);
            // Stage 3 tick-exact parity: per-row mode-at-registration from the
            // AssignedSiteVersions audit trail (one query; in-memory lookups).
            var oneMinuteTimeline = await OneMinuteModeTimeline.BuildAsync(dbContext, assignedSite);
            // Reconciled days ride the existing IsLocked flag, which the page
            // already renders read-only. One lookup; every row is checked in memory.
            var lockedThrough = await DayLockHelper.LockedThroughAsync(dbContext, model.SiteId);

            var timePlanningRequest = dbContext.PlanRegistrations
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.SdkSitId == model.SiteId);

            // two dates may be displayed instead of one if the same date is selected.
            if (model.DateFrom == model.DateTo)
            {
                timePlanningRequest = timePlanningRequest
                    .Where(x => x.Date == model.DateFrom);
            }
            else
            {
                timePlanningRequest = timePlanningRequest
                    .Where(x => x.Date >= model.DateFrom && x.Date <= model.DateTo);
            }

            var dateTime = DateTime.Now;
            var midnight = new DateTime(dateTime.Year, dateTime.Month, dateTime.Day, 0, 0, 0);

            var timePlannings = await timePlanningRequest
                .Select(x => new TimePlanningWorkingHoursModel
                {
                    Id = x.Id,
                    CreatedAt = x.CreatedAt,
                    UpdatedAt = x.UpdatedAt,
                    WorkerName = site.Name,
                    WeekDay = (int)x.Date.DayOfWeek,
                    Date = x.Date,
                    PlanText = x.PlanText,
                    PlanHours = x.PlanHours,
                    Shift1Start = x.Start1Id,
                    Shift1Stop = x.Stop1Id,
                    Shift1Pause = x.Pause1Id,
                    Shift2Start = x.Start2Id,
                    Shift2Stop = x.Stop2Id,
                    Shift2Pause = x.Pause2Id,
                    Shift3Start = x.Start3Id,
                    Shift3Stop = x.Stop3Id,
                    Shift3Pause = x.Pause3Id,
                    Shift4Start = x.Start4Id,
                    Shift4Stop = x.Stop4Id,
                    Shift4Pause = x.Pause4Id,
                    Shift5Start = x.Start5Id,
                    Shift5Stop = x.Stop5Id,
                    Shift5Pause = x.Pause5Id,
                    // Real wall-clock timestamps used for accurate pay-line time-band attribution.
                    // The Shift{N}Start/Stop above are legacy 5-minute slot indices kept for
                    // backwards compatibility; payroll calculations consume these *StartedAt/*StoppedAt fields.
                    Start1StartedAt = x.Start1StartedAt,
                    Stop1StoppedAt = x.Stop1StoppedAt,
                    Start2StartedAt = x.Start2StartedAt,
                    Stop2StoppedAt = x.Stop2StoppedAt,
                    Start3StartedAt = x.Start3StartedAt,
                    Stop3StoppedAt = x.Stop3StoppedAt,
                    Start4StartedAt = x.Start4StartedAt,
                    Stop4StoppedAt = x.Stop4StoppedAt,
                    Start5StartedAt = x.Start5StartedAt,
                    Stop5StoppedAt = x.Stop5StoppedAt,
                    NettoHours = Math.Round(x.NettoHours, 2),
                    FlexHours = Math.Round(x.Flex, 2),
                    SumFlexStart = Math.Round(x.SumFlexStart, 2),
                    PaidOutFlex = x.PaiedOutFlex.ToString().Replace(",", "."),
                    // Phase 2: carry the second-precision siblings through to the
                    // model so the SumFlex chain below can fork to seconds-math
                    // when UseOneMinuteIntervals is on.
                    NettoHoursInSeconds = x.NettoHoursInSeconds,
                    FlexInSeconds = x.FlexInSeconds,
                    SumFlexStartInSeconds = x.SumFlexStartInSeconds,
                    SumFlexEndInSeconds = x.SumFlexEndInSeconds,
                    PaiedOutFlexInSeconds = x.PaiedOutFlexInSeconds,
                    Message = x.MessageId,
                    CommentWorker = x.WorkerComment.Replace("\r", "<br />"),
                    CommentOffice = x.CommentOffice.Replace("\r", "<br />"),
                    // CommentOfficeAll = x.CommentOfficeAll,
                    IsLocked = (x.Date < DateTime.Now.AddDays(-(int)(maxDaysEditable ?? 0)) || x.Date == midnight)
                               || DayLockHelper.IsLocked(lockedThrough, x.Date),
                    IsWeekend = x.Date.DayOfWeek == DayOfWeek.Saturday || x.Date.DayOfWeek == DayOfWeek.Sunday,
                    NettoHoursOverride = x.NettoHoursOverride,
                    NettoHoursOverrideActive = x.NettoHoursOverrideActive,
                    IsSaturday = x.Date.DayOfWeek == DayOfWeek.Saturday,
                    IsSunday = x.Date.DayOfWeek == DayOfWeek.Sunday,
                    // Write-time mode marker (null = legacy row → timeline fallback).
                    RegisteredUnderOneMinuteIntervals = x.RegisteredUnderOneMinuteIntervals
                })
                .ToListAsync();

            // Populate the canonical per-shift total pause minutes (all slots, not
            // just the primary Pause{N}Id, and the Pause{N}OverrideMinutes that wins
            // when set) for the Excel export, plus the pause stamps themselves so the
            // pay-line segmentation (EnumerateWorkedSegments) and Grundlovsdag math
            // (CalculateHoursAfterNoon) can cut pauses out of the shift spans.
            // ComputeShiftPauseSeconds is not EF-translatable, so materialize the
            // pause columns for these same rows in ONE batched query (keyed by Id)
            // and compute in memory — no N+1.
            if (timePlannings.Count > 0)
            {
                var pauseRows = await timePlanningRequest
                    .Select(x => new PlanRegistration
                    {
                        Id = x.Id,
                        Pause1Id = x.Pause1Id,
                        Pause2Id = x.Pause2Id,
                        Pause3Id = x.Pause3Id,
                        Pause4Id = x.Pause4Id,
                        Pause5Id = x.Pause5Id,
                        Pause1OverrideMinutes = x.Pause1OverrideMinutes,
                        Pause2OverrideMinutes = x.Pause2OverrideMinutes,
                        Pause3OverrideMinutes = x.Pause3OverrideMinutes,
                        Pause4OverrideMinutes = x.Pause4OverrideMinutes,
                        Pause5OverrideMinutes = x.Pause5OverrideMinutes,
                        Pause1StartedAt = x.Pause1StartedAt,
                        Pause1StoppedAt = x.Pause1StoppedAt,
                        Pause10StartedAt = x.Pause10StartedAt,
                        Pause10StoppedAt = x.Pause10StoppedAt,
                        Pause11StartedAt = x.Pause11StartedAt,
                        Pause11StoppedAt = x.Pause11StoppedAt,
                        Pause12StartedAt = x.Pause12StartedAt,
                        Pause12StoppedAt = x.Pause12StoppedAt,
                        Pause13StartedAt = x.Pause13StartedAt,
                        Pause13StoppedAt = x.Pause13StoppedAt,
                        Pause14StartedAt = x.Pause14StartedAt,
                        Pause14StoppedAt = x.Pause14StoppedAt,
                        Pause15StartedAt = x.Pause15StartedAt,
                        Pause15StoppedAt = x.Pause15StoppedAt,
                        Pause16StartedAt = x.Pause16StartedAt,
                        Pause16StoppedAt = x.Pause16StoppedAt,
                        Pause17StartedAt = x.Pause17StartedAt,
                        Pause17StoppedAt = x.Pause17StoppedAt,
                        Pause18StartedAt = x.Pause18StartedAt,
                        Pause18StoppedAt = x.Pause18StoppedAt,
                        Pause19StartedAt = x.Pause19StartedAt,
                        Pause19StoppedAt = x.Pause19StoppedAt,
                        Pause100StartedAt = x.Pause100StartedAt,
                        Pause100StoppedAt = x.Pause100StoppedAt,
                        Pause101StartedAt = x.Pause101StartedAt,
                        Pause101StoppedAt = x.Pause101StoppedAt,
                        Pause102StartedAt = x.Pause102StartedAt,
                        Pause102StoppedAt = x.Pause102StoppedAt,
                        Pause2StartedAt = x.Pause2StartedAt,
                        Pause2StoppedAt = x.Pause2StoppedAt,
                        Pause3StartedAt = x.Pause3StartedAt,
                        Pause3StoppedAt = x.Pause3StoppedAt,
                        Pause4StartedAt = x.Pause4StartedAt,
                        Pause4StoppedAt = x.Pause4StoppedAt,
                        Pause5StartedAt = x.Pause5StartedAt,
                        Pause5StoppedAt = x.Pause5StoppedAt,
                        Pause20StartedAt = x.Pause20StartedAt,
                        Pause20StoppedAt = x.Pause20StoppedAt,
                        Pause21StartedAt = x.Pause21StartedAt,
                        Pause21StoppedAt = x.Pause21StoppedAt,
                        Pause22StartedAt = x.Pause22StartedAt,
                        Pause22StoppedAt = x.Pause22StoppedAt,
                        Pause23StartedAt = x.Pause23StartedAt,
                        Pause23StoppedAt = x.Pause23StoppedAt,
                        Pause24StartedAt = x.Pause24StartedAt,
                        Pause24StoppedAt = x.Pause24StoppedAt,
                        Pause25StartedAt = x.Pause25StartedAt,
                        Pause25StoppedAt = x.Pause25StoppedAt,
                        Pause26StartedAt = x.Pause26StartedAt,
                        Pause26StoppedAt = x.Pause26StoppedAt,
                        Pause27StartedAt = x.Pause27StartedAt,
                        Pause27StoppedAt = x.Pause27StoppedAt,
                        Pause28StartedAt = x.Pause28StartedAt,
                        Pause28StoppedAt = x.Pause28StoppedAt,
                        Pause29StartedAt = x.Pause29StartedAt,
                        Pause29StoppedAt = x.Pause29StoppedAt,
                        Pause200StartedAt = x.Pause200StartedAt,
                        Pause200StoppedAt = x.Pause200StoppedAt,
                        Pause201StartedAt = x.Pause201StartedAt,
                        Pause201StoppedAt = x.Pause201StoppedAt,
                        Pause202StartedAt = x.Pause202StartedAt,
                        Pause202StoppedAt = x.Pause202StoppedAt,
                    })
                    .ToListAsync();

                var pauseRowsById = pauseRows.ToDictionary(x => x.Id);
                foreach (var tp in timePlannings)
                {
                    if (tp.Id is not { } id || !pauseRowsById.TryGetValue(id, out var pauseRow))
                    {
                        continue;
                    }

                    // Mode AT REGISTRATION — see OneMinuteModeTimeline.
                    PopulateCanonicalPauses(pauseRow, tp,
                        tp.RegisteredUnderOneMinuteIntervals ?? oneMinuteTimeline.WasOneMinuteAt(tp.Date));
                }
            }

            var totalDays = (int)(model.DateTo - model.DateFrom).TotalDays + 1;

            var lastPlanning = dbContext.PlanRegistrations
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Date < model.DateFrom)
                .Where(x => x.SdkSitId == model.SiteId).OrderBy(x => x.Date).LastOrDefault();

            if (lastPlanning != null)
            {
                // Mode AT REGISTRATION for the carried-over previous-day row.
                var lastPlanningIsOneMinute = oneMinuteTimeline.WasOneMinuteForRow(lastPlanning);
                // lastPlanning.Date = new DateTime(lastPlanning.Date.Year, lastPlanning.Date.Month, lastPlanning.Date.Day, 0, 0, 0);


                try
                {
                    var prePlanning = new TimePlanningWorkingHoursModel
                    {
                        Id = 0,
                        CreatedAt = lastPlanning.CreatedAt,
                        UpdatedAt = lastPlanning.UpdatedAt,
                        WorkerName = site.Name,
                        WeekDay = lastPlanning != null
                            ? (int)lastPlanning.Date.DayOfWeek
                            : (int)model.DateFrom.AddDays(-1).DayOfWeek,
                        Date = lastPlanning?.Date ?? model.DateFrom.AddDays(-1),
                        PlanText = lastPlanning?.PlanText,
                        PlanHours = lastPlanning?.PlanHours ?? 0,
                        Shift1Start = lastPlanning?.Start1Id,
                        Shift1Stop = lastPlanning?.Stop1Id,
                        Shift1Pause = lastPlanning?.Pause1Id,
                        Shift2Start = lastPlanning?.Start2Id,
                        Shift2Stop = lastPlanning?.Stop2Id,
                        Shift2Pause = lastPlanning?.Pause2Id,
                        Shift3Start = lastPlanning?.Start3Id,
                        Shift3Stop = lastPlanning?.Stop3Id,
                        Shift3Pause = lastPlanning?.Pause3Id,
                        Shift4Start = lastPlanning?.Start4Id,
                        Shift4Stop = lastPlanning?.Stop4Id,
                        Shift4Pause = lastPlanning?.Pause4Id,
                        Shift5Start = lastPlanning?.Start5Id,
                        Shift5Stop = lastPlanning?.Stop5Id,
                        Shift5Pause = lastPlanning?.Pause5Id,
                        // Real wall-clock timestamps (source of truth for pay-line calculations)
                        Start1StartedAt = lastPlanning?.Start1StartedAt,
                        Stop1StoppedAt = lastPlanning?.Stop1StoppedAt,
                        Start2StartedAt = lastPlanning?.Start2StartedAt,
                        Stop2StoppedAt = lastPlanning?.Stop2StoppedAt,
                        Start3StartedAt = lastPlanning?.Start3StartedAt,
                        Stop3StoppedAt = lastPlanning?.Stop3StoppedAt,
                        Start4StartedAt = lastPlanning?.Start4StartedAt,
                        Stop4StoppedAt = lastPlanning?.Stop4StoppedAt,
                        Start5StartedAt = lastPlanning?.Start5StartedAt,
                        Stop5StoppedAt = lastPlanning?.Stop5StoppedAt,
                        NettoHours = Math.Round(lastPlanning?.NettoHours ?? 0, 2),
                        FlexHours = Math.Round(lastPlanning?.Flex ?? 0, 2),
                        SumFlexStart = lastPlanning?.SumFlexStart ?? 0,
                        PaidOutFlex = lastPlanning?.PaiedOutFlex.ToString().Replace(",", ".") ?? "0",
                        // Phase 2: second-precision siblings for the SumFlex chain.
                        NettoHoursInSeconds = lastPlanning?.NettoHoursInSeconds ?? 0,
                        FlexInSeconds = lastPlanning?.FlexInSeconds ?? 0,
                        // Mode-aware: a five-minute row carries its balance in
                        // the decimals only, so its seconds columns are residue
                        // from an earlier one-minute write, never a balance.
                        SumFlexStartInSeconds = lastPlanningIsOneMinute
                            ? lastPlanning?.SumFlexStartInSeconds ?? 0
                            : 0,
                        SumFlexEndInSeconds = FlexChain.SumFlexEndSecondsWithFallback(
                            lastPlanning, lastPlanningIsOneMinute),
                        PaiedOutFlexInSeconds = lastPlanning?.PaiedOutFlexInSeconds ?? 0,
                        Message = lastPlanning?.MessageId,
                        CommentWorker = lastPlanning?.WorkerComment?.Replace("\r", "<br />"),
                        CommentOffice = lastPlanning?.CommentOffice?.Replace("\r", "<br />"),
                        RegisteredUnderOneMinuteIntervals = lastPlanning?.RegisteredUnderOneMinuteIntervals,
                        IsLocked = true,
                        IsWeekend = lastPlanning != null
                            ? lastPlanning.Date.DayOfWeek == DayOfWeek.Saturday ||
                              lastPlanning.Date.DayOfWeek == DayOfWeek.Sunday
                            : model.DateFrom.AddDays(-1).DayOfWeek == DayOfWeek.Saturday ||
                              model.DateFrom.AddDays(-1).DayOfWeek == DayOfWeek.Sunday
                    };

                    // Canonical pause totals and stamps for the carried-over row too;
                    // lastPlanning is already materialized, so no extra query.
                    PopulateCanonicalPauses(lastPlanning, prePlanning, lastPlanningIsOneMinute);
                    timePlannings.Add(prePlanning);

                }
                catch (Exception e)
                {
                    SentrySdk.CaptureException(e);
                    logger.LogError(e.Message);
                    logger.LogTrace(e.StackTrace);
                }
            }

            if (timePlannings.Count - 1 < totalDays)
            {
                var timePlanningForAdd = new List<TimePlanningWorkingHoursModel>();
                for (var i = 0; i < totalDays; i++)
                {
                    if (timePlannings.All(x => x.Date != model.DateFrom.AddDays(i)))
                    {
                        timePlanningForAdd.Add(new TimePlanningWorkingHoursModel
                        {
                            Date = model.DateFrom.AddDays(i),
                            WeekDay = (int)model.DateFrom.AddDays(i).DayOfWeek,
                            IsLocked = model.DateFrom.AddDays(i) < DateTime.Now.AddDays(-(int)(maxDaysEditable ?? 0)) ||
                                       model.DateFrom.AddDays(i) == midnight ||
                                       DayLockHelper.IsLocked(lockedThrough, model.DateFrom.AddDays(i)),
                            IsWeekend = model.DateFrom.AddDays(i).DayOfWeek == DayOfWeek.Saturday
                                        || model.DateFrom.AddDays(i).DayOfWeek == DayOfWeek.Sunday
                            //WorkerId = model.WorkerId,
                        });
                    }
                }

                timePlannings.AddRange(timePlanningForAdd);
            }

            timePlannings = timePlannings.OrderBy(x => x.Date).ToList();

            // Stage 3 tick-exact parity: normalize each row's Start/Stop stamps
            // in the RESPONSE MODEL to its mode at registration —
            //  - tick row: stamps := Id-derived tick times (the exact device
            //    stamps that may coexist on the row are NOT shown/summed),
            //  - one-minute row: exact stamp, falling back to the Id-derived
            //    time when the stamp is NULL but the Id exists.
            // Every stamp consumer downstream (web grid, Excel day cells via
            // GetShiftTime/GetShiftTimeFraction, time-band pay lines via
            // EnumerateWorkedSegments, Grundlovsdag hours via
            // CalculateHoursAfterNoon, and all totals built from those) then
            // derives from tick times for tick rows — no drift when a site
            // flips UseOneMinuteIntervals. Read-only: the save path
            // (UpdatePlanning) copies only Shift{N} ids and numeric fields from
            // this model, never the stamps, so nothing synthesized here can be
            // echoed back into the DB.
            foreach (var timePlanning in timePlannings)
            {
                ApplyModeAtRegistrationStamps(
                    timePlanning,
                    timePlanning.RegisteredUnderOneMinuteIntervals
                        ?? oneMinuteTimeline.WasOneMinuteAt(timePlanning.Date));
            }

            // Single source of truth for the running flex balance rendered by
            // both this web grid AND the mobile period-status hero
            // (CalculateHoursSummary) — see ApplyRunningFlexChain. Forked PER ROW
            // on the mode at registration so a period spanning a one-minute flip
            // keeps recomputing its pre-flip days under 5-minute rules.
            ApplyRunningFlexChain(timePlannings, oneMinuteTimeline);

            return new OperationDataResult<List<TimePlanningWorkingHoursModel>>(
                true,
                timePlannings);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e.Message);
            logger.LogTrace(e.StackTrace);
            return new OperationDataResult<List<TimePlanningWorkingHoursModel>>(
                false,
                localizationService.GetString("ErrorWhileObtainingPlannings"));
        }
    }

    public async Task<OperationResult> CreateUpdate(TimePlanningWorkingHoursUpdateCreateModel model)
    {
        try
        {
            // Locked rows arrive here because the page posts every row it shows.
            // They are displayed read-only (Index sets IsLocked), so they are
            // skipped, not rejected: rejecting would make any range touching a
            // reconciled day unsaveable. The interceptor still guarantees that a
            // crafted POST cannot write one.
            var lockedThrough = await DayLockHelper.LockedThroughAsync(dbContext, model.SiteId);
            // Locked rows are never even loaded, so nothing below can mutate
            // one and have a later save (which saves the whole context) flush
            // it. The forward walk at the end skips locked rows on its own.
            var planRegistrations = await dbContext.PlanRegistrations
                .Where(x => x.SdkSitId == model.SiteId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .WhereOpen(lockedThrough)
                .ToListAsync();
            // Feeds cascadeTimeline below and the forward walk at the end;
            // UpdatePlanning/CreatePlanning each fetch their own copy.
            var assignedSite = await dbContext.AssignedSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(x => x.SiteId == model.SiteId);
            // ONE query for every row saved below — never per row.
            var cascadeTimeline = await OneMinuteModeTimeline.BuildAsync(dbContext, assignedSite);
            // #5489: the worker's pattern, once for every row saved below.
            var planPattern = assignedSite == null
                ? null
                : await PlanPatternPlanner.LoadActivePatternAsync(dbContext, assignedSite.Id);
            var first = true;
            foreach (var planning in model.Plannings)
            {
                planning.Date = new DateTime(planning.Date.Year, planning.Date.Month, planning.Date.Day, 0, 0, 0);
                if (DayLockHelper.IsLocked(lockedThrough, planning.Date))
                {
                    // Neither updated nor created. `first` is still cleared: the
                    // carried-over first row may be the locked one, and the next
                    // row must then be creatable as usual.
                    first = false;
                    continue;
                }

                var planRegistration = planRegistrations.FirstOrDefault(x => x.Date == planning.Date);
                if (planRegistration != null)
                {
                    await UpdatePlanning(
                        first, planRegistration, planning, model.SiteId, cascadeTimeline, planPattern);
                }
                else if (!first)
                {
                    await CreatePlanning(first, planning, model.SiteId, model.SiteId, planning.CommentWorker);
                }

                first = false;
            }

            // R4: carry the balance from the EARLIEST posted day to the worker's
            // LAST row — future pre-created rows included — re-chaining
            // Flex/SumFlex only; no later row's hours are recomputed (R2). Rows
            // the loop created are chained here too. Locked rows are passed,
            // never written, and the first open row after them seeds from the
            // lock boundary. (Posted dates were normalised to midnight above.)
            if (model.Plannings.Count > 0)
            {
                var earliestPostedDate = model.Plannings.Min(x => x.Date);
                await FlexChainRecompute.RunForwardAsync(dbContext, assignedSite, model.SiteId, earliestPostedDate);
            }


            return new OperationResult(
                true,
                localizationService.GetString("SuccessfullyCreateOrUpdatePlanning"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e.Message);
            logger.LogTrace(e.StackTrace);
            return new OperationDataResult<List<TimePlanningWorkingHoursModel>>(
                false,
                localizationService.GetString("ErrorWhileCreateUpdatePlannings"));
        }
    }

    private async Task CreatePlanning(bool first, TimePlanningWorkingHoursModel model, int sdkSiteId,
        int microtingUid, string commentWorker)
    {
        var dateTime = DateTime.Now;
        var midnight = new DateTime(dateTime.Year, dateTime.Month, dateTime.Day, 0, 0, 0);

        if (model.Date != midnight)
        {
            try
            {
                var planRegistration = new PlanRegistration
                {
                    MessageId = model.Message == 0 ? null : model.Message,
                    PlanText = model.PlanText,
                    SdkSitId = sdkSiteId,
                    Date = model.Date,
                    PlanHours = model.PlanHours,
                    CreatedByUserId = userService.UserId,
                    UpdatedByUserId = userService.UserId,
                    CommentOffice = model.CommentOffice,
                    CommentOfficeAll = model.CommentOfficeAll,
                    NettoHours = model.NettoHours,
                    PaiedOutFlex = double.Parse(model.PaidOutFlex.Replace(",", "."), CultureInfo.InvariantCulture),
                    Pause1Id = model.Shift1Pause ?? 0,
                    Pause2Id = model.Shift2Pause ?? 0,
                    Start1Id = model.Shift1Start ?? 0,
                    Start2Id = model.Shift2Start ?? 0,
                    Stop1Id = model.Shift1Stop ?? 0,
                    Stop2Id = model.Shift2Stop ?? 0,
                    Flex = model.FlexHours,
                    StatusCaseId = 0
                };

                // Write-time mode marker: this create carries Start/Stop ids, so
                // record the input mode in force at this write (null site → marker
                // stays NULL and resolves via the AssignedSiteVersions timeline).
                var assignedSite = await dbContext.AssignedSites
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync(x => x.SiteId == microtingUid);
                planRegistration.RegisteredUnderOneMinuteIntervals = assignedSite?.UseOneMinuteIntervals;

                var preTimePlanning =
                    await dbContext.PlanRegistrations.AsNoTracking()
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.Date < planRegistration.Date
                            && x.SdkSitId == planRegistration.SdkSitId).OrderByDescending(x => x.Date)
                        .FirstOrDefaultAsync();
                if (preTimePlanning != null)
                {
                    planRegistration.SumFlexStart = preTimePlanning.SumFlexEnd;
                    planRegistration.SumFlexEnd = preTimePlanning.SumFlexEnd + planRegistration.Flex -
                                                  planRegistration.PaiedOutFlex;
                }
                else
                {
                    planRegistration.SumFlexEnd = planRegistration.Flex - planRegistration.PaiedOutFlex;
                    planRegistration.SumFlexStart = 0;
                }

                await planRegistration.Create(dbContext);
            }
            // A lock refusal passes through to CreateUpdate's catch. CreateUpdate
            // skips locked days before calling this, so one only arrives when the
            // boundary moved mid-request. Swallowed, the rejected Added entry
            // stays tracked and the next save in the request fails on it anyway.
            catch (Exception e) when (e is not DayLockedException)
            {
                SentrySdk.CaptureException(e);
                logger.LogError(e.Message);
                logger.LogTrace(e.StackTrace);
            }
        }
    }

    private async Task UpdatePlanning(bool first, PlanRegistration planRegistration,
        TimePlanningWorkingHoursModel model,
        int microtingUid,
        OneMinuteModeTimeline timeline,
        PlanPattern? planPattern)
    {
        var dateTime = DateTime.Now;
        var midnight = new DateTime(dateTime.Year, dateTime.Month, dateTime.Day, 0, 0, 0);

        // The mode AT THIS ROW'S DATE (spec R3), never the site's current
        // flag: an office edit of a day before UseOneMinuteIntervalsFrom must
        // not re-register that day as one-minute (B4).
        var rowIsOneMinute = timeline.WasOneMinuteAt(planRegistration.Date);

        // The grid posts EVERY visible row, touched or not. Only a row whose
        // shift ids the office actually changed is re-registered (stamps
        // cleared, mode marker re-stamped); an untouched row keeps the stamps
        // and marker the single-day editor or the kiosk may have set on
        // purpose. Same `?? 0` mapping as the id assignments below, so a
        // posted null equals a stored 0.
        var idsChanged = false;

        if (planRegistration.Date != midnight)
        {
            planRegistration.MessageId = model.Message == 0 ? null : model.Message;
            planRegistration.PlanText = model.PlanText;
            planRegistration.Date = model.Date;
            planRegistration.PlanHours = model.PlanHours;
            planRegistration.UpdatedByUserId = userService.UserId;
            planRegistration.CommentOffice = model.CommentOffice;
            planRegistration.CommentOfficeAll = model.CommentOfficeAll;
            planRegistration.NettoHours = model.NettoHours;
            planRegistration.PaiedOutFlex = string.IsNullOrEmpty(model.PaidOutFlex)
                ? 0
                : double.Parse(model.PaidOutFlex.Replace(",", "."), CultureInfo.InvariantCulture);

            // B2 — must run BEFORE the ids below are overwritten: both compare
            // the posted ids with the stored ones.
            idsChanged = (model.Shift1Start ?? 0) != planRegistration.Start1Id
                         || (model.Shift1Stop ?? 0) != planRegistration.Stop1Id
                         || (model.Shift1Pause ?? 0) != planRegistration.Pause1Id
                         || (model.Shift2Start ?? 0) != planRegistration.Start2Id
                         || (model.Shift2Stop ?? 0) != planRegistration.Stop2Id
                         || (model.Shift2Pause ?? 0) != planRegistration.Pause2Id;

            if (idsChanged && rowIsOneMinute)
            {
                ClearStampsOfCorrectedShifts(planRegistration, model);
            }

            planRegistration.Pause1Id = model.Shift1Pause ?? 0;
            planRegistration.Pause2Id = model.Shift2Pause ?? 0;
            planRegistration.Start1Id = model.Shift1Start ?? 0;
            planRegistration.Start2Id = model.Shift2Start ?? 0;
            planRegistration.Stop1Id = model.Shift1Stop ?? 0;
            planRegistration.Stop2Id = model.Shift2Stop ?? 0;
            planRegistration.Flex = model.FlexHours;
        }

        // var preTimePlanning =
        //     await dbContext.PlanRegistrations.AsNoTracking()
        //         .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
        //         .Where(x => x.Date < planRegistration.Date
        //                     && x.SdkSitId == planRegistration.SdkSitId)
        //         .OrderByDescending(x => x.Date)
        //         .FirstOrDefaultAsync();
        // if (preTimePlanning != null)
        // {
        //     planRegistration.SumFlexStart = preTimePlanning.SumFlexEnd;
        //     planRegistration.SumFlexEnd = preTimePlanning.SumFlexEnd + planRegistration.Flex -
        //                                   planRegistration.PaiedOutFlex;
        // }
        // else
        // {
        //     planRegistration.SumFlexEnd = planRegistration.Flex - planRegistration.PaiedOutFlex;
        //     planRegistration.SumFlexStart = 0;
        // }

        var assignedSite = await dbContext.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync(x => x.SiteId == microtingUid);

        // Write-time mode marker: re-registered only when the office changed
        // this row's shift ids (idsChanged is only ever set inside the
        // Date != midnight branch) — the mode at the row's own date (B4), not
        // the site's current flag. An untouched posted row keeps its marker
        // (see idsChanged); null site → marker unchanged, the timeline
        // fallback resolves it.
        if (idsChanged && assignedSite != null)
        {
            planRegistration.RegisteredUnderOneMinuteIntervals = rowIsOneMinute;
        }

        planRegistration = await PlanRegistrationHelper
            .UpdatePlanRegistration(
                planRegistration, dbContext, assignedSite, DateTime.Now.AddMonths(-1), timeline,
                planPattern);

        await planRegistration.Update(dbContext);
    }

    /// <summary>
    /// B2. A one-minute row's hours come from its device stamps
    /// (FlexChain.ComputeNettoSecondsFromDateTimeShifts). When the office
    /// corrects a shift's ids in the grid, those stamps still hold what the
    /// device recorded and would silently override the correction in the same
    /// save. Drop the stamps of exactly what the office changed; the hours then
    /// fall back to the office's ids. A changed start OR stop drops both of that
    /// shift's work stamps, so hours and displayed times come from the same ids.
    /// Shifts 1-2 only: this path writes no other shift ids. Confined to this
    /// path — the single-day editor and the kiosk write exact stamps on purpose.
    /// Called only when some posted id differs: the grid posts every visible
    /// row, and an untouched row must keep those deliberate stamps.
    /// </summary>
    private static void ClearStampsOfCorrectedShifts(PlanRegistration pr, TimePlanningWorkingHoursModel model)
    {
        if ((model.Shift1Start ?? 0) != pr.Start1Id || (model.Shift1Stop ?? 0) != pr.Stop1Id)
        {
            pr.Start1StartedAt = null;
            pr.Stop1StoppedAt = null;
        }

        if ((model.Shift1Pause ?? 0) != pr.Pause1Id)
        {
            pr.Pause1StartedAt = null;
            pr.Pause1StoppedAt = null;
        }

        if ((model.Shift2Start ?? 0) != pr.Start2Id || (model.Shift2Stop ?? 0) != pr.Stop2Id)
        {
            pr.Start2StartedAt = null;
            pr.Stop2StoppedAt = null;
        }

        if ((model.Shift2Pause ?? 0) != pr.Pause2Id)
        {
            pr.Pause2StartedAt = null;
            pr.Pause2StoppedAt = null;
        }
    }

    public async Task<OperationDataResult<TimePlanningWorkingHourSimpleModel>> ReadSimple(DateTime dateTime, string? softwareVersion, string? model, string? manufacturer, string? osVersion)
    {
        var currentUserAsync = await userService.GetCurrentUserAsync();
        if (currentUserAsync == null)
        {
            return new OperationDataResult<TimePlanningWorkingHourSimpleModel>(false,
                localizationService.GetString("UserNotFound"), null!);
        }
        var currentUser = baseDbContext.Users
            .Single(x => x.Id == currentUserAsync.Id);
        var userEmail = (currentUser.Email ?? "").Trim().ToLower();
        var core = await coreHelper.GetCore();
        var sdkContext = core.DbContextHelper.GetDbContext();
        var sdkWorker = await sdkContext.Workers.FirstOrDefaultAsync(x =>
            x.Email.ToLower() == userEmail &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        var sdkSiteWorker = sdkWorker == null ? null : await sdkContext.SiteWorkers.FirstOrDefaultAsync(x =>
            x.WorkerId == sdkWorker.Id &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        var sdkSite = sdkSiteWorker == null ? null : await sdkContext.Sites.FirstOrDefaultAsync(x =>
            x.Id == sdkSiteWorker.SiteId &&
            x.WorkflowState != Constants.WorkflowStates.Removed);

        if (sdkSite == null)
        {
            return new OperationDataResult<TimePlanningWorkingHourSimpleModel>(false, "Site not found", null!);
        }

        var midnight = new DateTime(dateTime.Year, dateTime.Month, dateTime.Day, 0, 0, 0);

        var planRegistration = await dbContext.PlanRegistrations
            .Where(x => x.Date == midnight)
            .Where(x => x.SdkSitId == sdkSite.MicrotingUid)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync();

        if (planRegistration == null)
        {
            var preTimePlanning = await dbContext.PlanRegistrations.AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Date < midnight
                            && x.SdkSitId == sdkSite.MicrotingUid)
                .OrderByDescending(x => x.Date)
                .FirstOrDefaultAsync();
            if (preTimePlanning != null)
            {
                var newTimePlanningWorkingHoursModel = new TimePlanningWorkingHourSimpleModel
                {
                    Date = midnight.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                    YesterDay = midnight.AddDays(-1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                    Worker = sdkSite.Name,
                    PlanText = "",
                    PlanHours = 0,
                    NettoHours = 0,
                    FlexHours = 0,
                    SumFlexStart = Math.Round(preTimePlanning.SumFlexEnd, 2).ToString(CultureInfo.InvariantCulture),
                    SumFlexEnd = Math.Round(preTimePlanning.SumFlexEnd, 2).ToString(CultureInfo.InvariantCulture),
                    PaidOutFlex = 0,
                    CommentWorker = "",
                    CommentOffice = "",
                };

                return new OperationDataResult<TimePlanningWorkingHourSimpleModel>(true,
                    localizationService.GetString("PlanRegistrationLoaded"),
                    newTimePlanningWorkingHoursModel);
            }
            else
            {
                var newTimePlanningWorkingHoursModel = new TimePlanningWorkingHourSimpleModel
                {
                    Date = midnight.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                    YesterDay = midnight.AddDays(-1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                    Worker = sdkSite.Name,
                    PlanText = "",
                    PlanHours = 0,
                    NettoHours = 0,
                    FlexHours = 0,
                    SumFlexStart = "0",
                    SumFlexEnd = "0",
                    PaidOutFlex = 0,
                    CommentWorker = "",
                    CommentOffice = "",
                };

                return new OperationDataResult<TimePlanningWorkingHourSimpleModel>(true,
                    localizationService.GetString("PlanRegistrationLoaded"),
                    newTimePlanningWorkingHoursModel);
            }
        }

        var timePlanningWorkingHoursModel = new TimePlanningWorkingHourSimpleModel
        {
            Date = midnight.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            YesterDay = midnight.AddDays(-1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            Worker = sdkSite.Name,
            PlanText = planRegistration.PlanText,
            PlanHours = planRegistration.PlanHours,
            NettoHours = RoundToTwoDecimalPlaces(planRegistration.NettoHours),
            FlexHours = RoundToTwoDecimalPlaces(planRegistration.Flex),
            SumFlexStart = planRegistration.SumFlexStart == 0
                ? "0"
                : RoundToTwoDecimalPlaces(planRegistration.SumFlexStart).ToString(CultureInfo.InvariantCulture),
            SumFlexEnd = planRegistration.SumFlexEnd == 0
                ? "0"
                : RoundToTwoDecimalPlaces(planRegistration.SumFlexEnd).ToString(CultureInfo.InvariantCulture),
            PaidOutFlex = planRegistration.PaiedOutFlex,
            CommentWorker = planRegistration.WorkerComment,
            CommentOffice = planRegistration.CommentOffice,
            Start1StartedAt = RoundDownToNearestFiveMinutesAndFormat(midnight, planRegistration.Start1Id),
            Stop1StoppedAt = RoundDownToNearestFiveMinutesAndFormat(midnight, planRegistration.Stop1Id),
            Pause1TotalTime = RoundDownToNearestFiveMinutesAndFormat(midnight, planRegistration.Pause1Id),
            Start2StartedAt = RoundDownToNearestFiveMinutesAndFormat(midnight, planRegistration.Start2Id),
            Stop2StoppedAt = RoundDownToNearestFiveMinutesAndFormat(midnight, planRegistration.Stop2Id),
            Pause2TotalTime = RoundDownToNearestFiveMinutesAndFormat(midnight, planRegistration.Pause2Id)
        };

        if (model != null)
        {
            currentUser.TimeRegistrationModel = model;
            currentUser.TimeRegistrationManufacturer = manufacturer;
            currentUser.TimeRegistrationSoftwareVersion = softwareVersion;
            currentUser.TimeRegistrationOsVersion = osVersion;
            await baseDbContext.SaveChangesAsync();
        }

        return new OperationDataResult<TimePlanningWorkingHourSimpleModel>(true,
            localizationService.GetString("PlanRegistrationLoaded"),
            timePlanningWorkingHoursModel);
    }

    public async Task<OperationDataResult<TimePlanningHoursSummaryModel>> CalculateHoursSummary(DateTime startDate,
        DateTime endDate, string? softwareVersion, string? model, string? manufacturer, string? osVersion)
    {
        try
        {
            // Adjust startDate to 00:00:00 and endDate to 23:59:59
            startDate = new DateTime(startDate.Year, startDate.Month, startDate.Day, 0, 0, 0);
            endDate = new DateTime(endDate.Year, endDate.Month, endDate.Day, 23, 59, 59);

            var core = await coreHelper.GetCore();
            var sdkContext = core.DbContextHelper.GetDbContext();
            var currentUserAsync = await userService.GetCurrentUserAsync();
            if (currentUserAsync == null)
            {
                return new OperationDataResult<TimePlanningHoursSummaryModel>(false,
                    localizationService.GetString("UserNotFound"), null!);
            }
            var currentUser = baseDbContext.Users
                .Single(x => x.Id == currentUserAsync.Id);
            var userEmail = (currentUser.Email ?? "").Trim().ToLower();
            var sdkWorker = await sdkContext.Workers.FirstOrDefaultAsync(x =>
                x.Email.ToLower() == userEmail &&
                x.WorkflowState != Constants.WorkflowStates.Removed);
            var sdkSiteWorker = sdkWorker == null ? null : await sdkContext.SiteWorkers.FirstOrDefaultAsync(x =>
                x.WorkerId == sdkWorker.Id &&
                x.WorkflowState != Constants.WorkflowStates.Removed);
            var sdkSite = sdkSiteWorker == null ? null : await sdkContext.Sites.FirstOrDefaultAsync(x =>
                x.Id == sdkSiteWorker.SiteId &&
                x.WorkflowState != Constants.WorkflowStates.Removed);

            if (sdkSite == null)
            {
                return new OperationDataResult<TimePlanningHoursSummaryModel>(false, "Site not found", null!);
            }

            var planRegistrations = await dbContext.PlanRegistrations
                .Where(x => x.Date >= startDate && x.Date <= endDate)
                .Where(x => x.SdkSitId == sdkSite.MicrotingUid)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync();

            var totalPlanHours = planRegistrations.Sum(x => x.PlanHours);
            var totalNettoHours = planRegistrations.Sum(x => x.NettoHours);
            var totalPaidOutFlex = planRegistrations.Sum(x => x.PaiedOutFlex);

            // The flex balance shown on the period-status hero must agree with the
            // web grid (Index). Recompute the running balance through the SAME chain
            // (ApplyRunningFlexChain) instead of reading the stored SumFlexEnd double
            // column verbatim: on UseOneMinuteIntervals sites the forward cascade
            // rewrites that double but not the *InSeconds source of truth, so a raw
            // read drifts. Build the chain rows exactly like Index — the anchor row
            // (last planning strictly before the period) carries the opening balance
            // — then take the last in-range day's recomputed SumFlexEnd.
            var assignedSite = await dbContext.AssignedSites
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(x => x.SiteId == sdkSite.MicrotingUid);
            // Per-row mode-at-registration, mirroring Index so the mobile hero and
            // the web grid stay in agreement across a one-minute flip.
            var summaryTimeline = await OneMinuteModeTimeline.BuildAsync(dbContext, assignedSite);

            // Anchor = last non-removed planning strictly before the period; carries
            // the opening balance into the chain. Matches Index's prePlanning anchor
            // (which also excludes soft-removed rows) so mobile == web.
            var anchor = await dbContext.PlanRegistrations
                .AsNoTracking()
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Date < startDate)
                .Where(x => x.SdkSitId == sdkSite.MicrotingUid)
                .OrderBy(x => x.Date)
                .LastOrDefaultAsync();

            // Mirror Index's per-row projection for the flex-relevant fields only.
            static TimePlanningWorkingHoursModel ToFlexRow(PlanRegistration x) => new()
            {
                Date = x.Date,
                NettoHours = Math.Round(x.NettoHours, 2),
                FlexHours = Math.Round(x.Flex, 2),
                SumFlexStart = Math.Round(x.SumFlexStart, 2),
                PaidOutFlex = x.PaiedOutFlex.ToString().Replace(",", "."),
                NettoHoursInSeconds = x.NettoHoursInSeconds,
                FlexInSeconds = x.FlexInSeconds,
                SumFlexStartInSeconds = x.SumFlexStartInSeconds,
                SumFlexEndInSeconds = x.SumFlexEndInSeconds,
                PaiedOutFlexInSeconds = x.PaiedOutFlexInSeconds,
                RegisteredUnderOneMinuteIntervals = x.RegisteredUnderOneMinuteIntervals
            };

            var inRangeRows = planRegistrations
                .OrderBy(x => x.Date)
                .Select(ToFlexRow)
                .ToList();

            var chainRows = new List<TimePlanningWorkingHoursModel>();
            if (anchor != null)
            {
                chainRows.Add(ToFlexRow(anchor));
            }
            chainRows.AddRange(inRangeRows);

            ApplyRunningFlexChain(chainRows, summaryTimeline);

            // Difference = the last in-range day's recomputed SumFlexEnd (seconds
            // chain), NOT a raw column read. When the period itself has no rows,
            // fall back to the anchor's carried-forward balance.
            var endOfPeriodFlex = inRangeRows.Count > 0
                ? inRangeRows[^1].SumFlexEnd
                : (anchor != null ? chainRows[^1].SumFlexEnd : 0);

            var summary = new TimePlanningHoursSummaryModel
            {
                TotalPlanHours = totalPlanHours,
                TotalNettoHours = totalNettoHours,
                TotalPaidOutFlex = totalPaidOutFlex,
                Difference = endOfPeriodFlex
            };

            if (model != null)
            {
                currentUser.TimeRegistrationModel = model;
                currentUser.TimeRegistrationManufacturer = manufacturer;
                currentUser.TimeRegistrationSoftwareVersion = softwareVersion;
                currentUser.TimeRegistrationOsVersion = osVersion;
                await baseDbContext.SaveChangesAsync();
            }

            return new OperationDataResult<TimePlanningHoursSummaryModel>(true, summary);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e.Message);
            logger.LogTrace(e.StackTrace);
            return new OperationDataResult<TimePlanningHoursSummaryModel>(false,
                "Error while calculating hours summary");
        }
    }


    /// <summary>
    /// Production writers (e.g. <c>TimePlanningFlexService.UpdatePlanning</c>) only
    /// ever populate the legacy double <c>PaiedOutFlex</c>/<c>PaidOutFlex</c> fields;
    /// <c>PaiedOutFlexInSeconds</c> stays at its default of 0. Mirrors the identical
    /// fallback in <see cref="PlanRegistrationHelper.ApplyNettoFlexChainSecondPrecision"/>
    /// so the flag-on chain doesn't silently treat a real paid-out flex as zero.
    /// </summary>
    private static int PaiedOutFlexSecondsWithFallback(TimePlanningWorkingHoursModel model)
    {
        if (model.PaiedOutFlexInSeconds != 0)
        {
            return model.PaiedOutFlexInSeconds;
        }

        return string.IsNullOrEmpty(model.PaidOutFlex)
            ? 0
            : (int)Math.Round(
                double.Parse(model.PaidOutFlex.Replace(",", "."), CultureInfo.InvariantCulture) * 3600);
    }

    /// <summary>
    /// The legacy double paid-out-flex operand: the culture-formatted
    /// <c>PaidOutFlex</c> string parsed to hours (0 when absent). Distinct from
    /// <see cref="PaiedOutFlexSecondsWithFallback"/>, which prefers the integer
    /// seconds column — the 5-minute branch must keep reading only the string.
    /// </summary>
    private static double PaidOutFlexHours(TimePlanningWorkingHoursModel model)
        => string.IsNullOrEmpty(model.PaidOutFlex)
            ? 0
            : double.Parse(model.PaidOutFlex.Replace(",", "."), CultureInfo.InvariantCulture);

    /// <summary>
    /// The DTO-side <see cref="PlanRegistrationHelper.ClearSumFlexSeconds"/>.
    /// </summary>
    private static void ClearRowSumFlexSeconds(TimePlanningWorkingHoursModel row)
    {
        row.SumFlexStartInSeconds = 0;
        row.SumFlexEndInSeconds = 0;
    }

    /// <summary>
    /// Applies the running flex-balance chain over an ordered-by-date list of
    /// working-hours rows. Single source of truth for the flex balance rendered
    /// by both <see cref="Index"/> (web grid) and <see cref="CalculateHoursSummary"/>
    /// (mobile period-status hero) so the two never disagree.
    ///
    /// The mode is resolved PER ROW — never from the site's current flag — via
    /// <see cref="OneMinuteModeTimeline"/>, so a period spanning a one-minute
    /// flip keeps recomputing its pre-flip days under 5-minute rules instead of
    /// silently restating closed balances.
    ///
    /// For a one-minute row the chain runs in the integer <c>*InSeconds</c> columns
    /// (the source of truth) and back-derives the legacy <c>double</c> SumFlex*
    /// fields via <c>/3600.0</c>; a 5-minute row runs in the legacy rounded doubles
    /// and its <c>*InSeconds</c> DTO fields are CLEARED (ops reads a zero there as
    /// the signal that the row does not carry a seconds balance — echoing back a
    /// stale value the row happens to still hold in the database is what let the
    /// displayed balance disagree with the recomputed one). BOTH running accumulators
    /// are nonetheless kept in lockstep after every row, so the balance carries
    /// correctly across a mode boundary in either direction.
    /// </summary>
    internal void ApplyRunningFlexChain(
        List<TimePlanningWorkingHoursModel> timePlannings, OneMinuteModeTimeline timeline)
    {
        var j = 0;
        double sumFlexEnd = 0;
        // Phase 2: parallel running balance in seconds for one-minute rows.
        var sumFlexEndInSeconds = 0;
        foreach (var row in timePlannings)
        {
            var isOneMinuteRow = row.RegisteredUnderOneMinuteIntervals
                                 ?? timeline.WasOneMinuteAt(row.Date);
            if (j == 0)
            {
                if (isOneMinuteRow)
                {
                    // The anchor's opening balance falls back to the decimal
                    // SumFlexStart when the seconds column is still 0 — otherwise
                    // the whole carried-forward balance is dropped at the head of
                    // the chain. See PlanRegistrationHelper.SecondsOrDecimalFallback.
                    row.SumFlexStartInSeconds = FlexChain.SecondsOrDecimalFallback(
                        row.SumFlexStartInSeconds, row.SumFlexStart);
                    row.SumFlexStart = row.SumFlexStartInSeconds / 3600.0;
                    row.SumFlexEndInSeconds = row.SumFlexStartInSeconds
                                              + row.FlexInSeconds
                                              - PaiedOutFlexSecondsWithFallback(row);
                    row.SumFlexEnd = row.SumFlexEndInSeconds / 3600.0;
                }
                else
                {
                    row.SumFlexStart = Math.Round(row.SumFlexStart, 2);
                    row.SumFlexEnd = Math.Round(
                        row.SumFlexStart + row.FlexHours - PaidOutFlexHours(row), 2);
                    ClearRowSumFlexSeconds(row);
                }
            }
            else
            {
                if (isOneMinuteRow)
                {
                    row.SumFlexStartInSeconds = sumFlexEndInSeconds;
                    row.SumFlexStart = sumFlexEndInSeconds / 3600.0;
                    try
                    {
                        row.SumFlexEndInSeconds = row.SumFlexStartInSeconds
                                                  + row.FlexInSeconds
                                                  - PaiedOutFlexSecondsWithFallback(row);
                        row.SumFlexEnd = row.SumFlexEndInSeconds / 3600.0;
                    }
                    catch (Exception e)
                    {
                        SentrySdk.CaptureException(e);
                        logger.LogError(e.Message);
                        logger.LogTrace(e.StackTrace);
                    }
                }
                else
                {
                    row.SumFlexStart = sumFlexEnd;
                    try
                    {
                        row.SumFlexEnd = Math.Round(
                            row.SumFlexStart + row.FlexHours - PaidOutFlexHours(row), 2);
                    }
                    catch (Exception e)
                    {
                        SentrySdk.CaptureException(e);
                        logger.LogError(e.Message);
                        logger.LogTrace(e.StackTrace);
                    }

                    ClearRowSumFlexSeconds(row);
                }
            }

            // One tail for all four branches: both accumulators advance together
            // so the next row can chain off this one whichever mode it is in.
            sumFlexEnd = row.SumFlexEnd;
            sumFlexEndInSeconds = isOneMinuteRow
                ? row.SumFlexEndInSeconds
                : (int)Math.Round(sumFlexEnd * 3600);
            j++;
        }
    }

    private static double RoundToTwoDecimalPlaces(double value)
    {
        double roundedValue = Math.Round(value, 2);
        return roundedValue == -0 ? 0 : roundedValue;
    }

    private static string? RoundDownToNearestFiveMinutesAndFormat(DateTime date, int minutesToAdd)
    {
        if (minutesToAdd == 0)
        {
            return null;
        }

        var roundedDateTime = date.AddMinutes((minutesToAdd - 1) * 5);
        return roundedDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Phase 0 plumbing overload threading the UseOneMinuteIntervals flag.
    /// When true, future phases will switch to second-precision formatting
    /// from a DateTime stamp (HH:mm:ss). For Phase 0 this delegates to the
    /// existing 5-minute path so behavior is byte-identical.
    /// </summary>
    private static string? RoundDownToNearestFiveMinutesAndFormat(DateTime date, int minutesToAdd, bool useOneMinuteIntervals)
    {
        if (useOneMinuteIntervals)
        {
            // TODO Phase 4: format from DateTime stamp with second precision.
            // For Phase 0, fall through to existing 5-minute logic to preserve behavior.
        }
        return RoundDownToNearestFiveMinutesAndFormat(date, minutesToAdd);
    }

    public async Task<OperationDataResult<TimePlanningWorkingHoursModel>> Read(int sdkSiteId, DateTime dateTime,
        string token)
    {
        Console.WriteLine($"[DEBUG-GRPC-READ] Read(sdkSiteId={sdkSiteId}, dateTime={dateTime:yyyy-MM-dd}, token={token[..Math.Min(8, token.Length)]}) called");
        var result = await PlanRegistrationHelper.ReadBySiteAndDate(dbContext, sdkSiteId, dateTime, token);
        if (result == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-READ] ReadBySiteAndDate returned null for sdkSiteId={sdkSiteId}, dateTime={dateTime:yyyy-MM-dd}");
            return new OperationDataResult<TimePlanningWorkingHoursModel>(false,
                localizationService.GetString("PlanRegistrationNotFound"), null!);
        }
        Console.WriteLine($"[DEBUG-GRPC-READ] ReadBySiteAndDate returned model: Id={result.Id}, SdkSiteId={result.SdkSiteId}, Date={result.Date:yyyy-MM-dd}, Start1={result.Shift1Start}, Stop1={result.Shift1Stop}, Start1StartedAt={result.Start1StartedAt}, Stop1StoppedAt={result.Stop1StoppedAt}");
        return new OperationDataResult<TimePlanningWorkingHoursModel>(true, "Plan registration found",
            result);
    }

    public async Task<OperationDataResult<TimePlanningWorkingHoursModel>> ReadFullByCurrentUser(
        DateTime dateTime,
        string? softwareVersion, string? deviceModel, string? manufacturer, string? osVersion)
    {
        Console.WriteLine($"[DEBUG-GRPC-READ] ReadFullByCurrentUser called: dateTime={dateTime:yyyy-MM-dd}");
        var currentUserAsync = await userService.GetCurrentUserAsync();
        if (currentUserAsync == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-READ] EARLY RETURN: GetCurrentUserAsync returned null (JWT missing or invalid)");
            return new OperationDataResult<TimePlanningWorkingHoursModel>(false,
                localizationService.GetString("UserNotFound"), null!);
        }
        var currentUser = baseDbContext.Users
            .Single(x => x.Id == currentUserAsync.Id);
        Console.WriteLine($"[DEBUG-GRPC-READ] Current user: Id={currentUserAsync.Id}, email={currentUser.Email}");

        if (deviceModel != null)
        {
            currentUser.TimeRegistrationModel = deviceModel;
            currentUser.TimeRegistrationManufacturer = manufacturer;
            currentUser.TimeRegistrationSoftwareVersion = softwareVersion;
            currentUser.TimeRegistrationOsVersion = osVersion;
            await baseDbContext.SaveChangesAsync();
        }

        var userEmail = (currentUser.Email ?? "").Trim().ToLower();
        var core = await coreHelper.GetCore();
        var sdkContext = core.DbContextHelper.GetDbContext();
        var sdkWorker = await sdkContext.Workers.AsNoTracking().FirstOrDefaultAsync(x =>
            x.Email.ToLower() == userEmail &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        Console.WriteLine($"[DEBUG-GRPC-READ] sdkWorker found: {sdkWorker != null}, Id={sdkWorker?.Id}");
        var sdkSiteWorker = sdkWorker == null ? null : await sdkContext.SiteWorkers.AsNoTracking().FirstOrDefaultAsync(x =>
            x.WorkerId == sdkWorker.Id &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        Console.WriteLine($"[DEBUG-GRPC-READ] sdkSiteWorker found: {sdkSiteWorker != null}, SiteId={sdkSiteWorker?.SiteId}");
        var sdkSite = sdkSiteWorker == null ? null : await sdkContext.Sites.AsNoTracking().FirstOrDefaultAsync(x =>
            x.Id == sdkSiteWorker.SiteId &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        Console.WriteLine($"[DEBUG-GRPC-READ] sdkSite found: {sdkSite != null}, MicrotingUid={sdkSite?.MicrotingUid}");

        if (sdkSite == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-READ] EARLY RETURN: sdkSite is null");
            return new OperationDataResult<TimePlanningWorkingHoursModel>(false,
                localizationService.GetString("SiteNotFound"), null!);
        }

        Console.WriteLine($"[DEBUG-GRPC-READ] Calling ReadBySiteAndDate: sdkSiteId={sdkSite.MicrotingUid!.Value}, dateTime={dateTime:yyyy-MM-dd}, token=null");
        var result = await PlanRegistrationHelper.ReadBySiteAndDate(dbContext, sdkSite.MicrotingUid!.Value, dateTime, null);
        if (result == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-READ] ReadBySiteAndDate returned null");
            return new OperationDataResult<TimePlanningWorkingHoursModel>(false,
                localizationService.GetString("PlanRegistrationNotFound"), null!);
        }
        Console.WriteLine($"[DEBUG-GRPC-READ] ReadBySiteAndDate returned: Id={result.Id}, SdkSiteId={result.SdkSiteId}, Date={result.Date:yyyy-MM-dd}, Start1={result.Shift1Start}, Stop1={result.Shift1Stop}, Start1StartedAt={result.Start1StartedAt}, Stop1StoppedAt={result.Stop1StoppedAt}");
        return new OperationDataResult<TimePlanningWorkingHoursModel>(true, "Plan registration found",
            result);
    }

    /// <summary>
    /// Temporary, default-on, server-side guard: corrects a corrupt incoming
    /// pauseNId (the absolute-stop-tick bug on 5-minute sites) from the truthful
    /// pause timestamps before the inline netto math, so the row self-heals
    /// regardless of the client's app version. Shares the detect+correct rule
    /// with the batch repair via <see cref="PauseIdCorrection"/>. Skips 1-minute
    /// sites and obeys the <c>PauseIdSelfHealEnabled</c> kill switch (default on).
    /// </summary>
    private void SelfHealCorruptPauseIds(
        PlanRegistration pr,
        Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSite? site)
    {
        if (site is null || site.UseOneMinuteIntervals) return;       // 5-minute sites only
        if (!(options.Value.PauseIdSelfHealEnabled ?? true)) return;  // kill switch, default on

        void Heal(DateTime? start, DateTime? stop, int current, int slot, Action<int> assign)
        {
            var corrected = PauseIdCorrection.CorrectedPauseId(start, stop, current);
            if (corrected is null) return;
            assign(corrected.Value);
            var msg = $"[PauseIdSelfHeal] site {pr.SdkSitId} {pr.Date:yyyy-MM-dd} "
                    + $"pause{slot}: {current} -> {corrected.Value}";
            Console.WriteLine(msg);
            SentrySdk.CaptureMessage(msg, SentryLevel.Warning);
        }

        Heal(pr.Pause1StartedAt, pr.Pause1StoppedAt, pr.Pause1Id, 1, v => pr.Pause1Id = v);
        Heal(pr.Pause2StartedAt, pr.Pause2StoppedAt, pr.Pause2Id, 2, v => pr.Pause2Id = v);
        Heal(pr.Pause3StartedAt, pr.Pause3StoppedAt, pr.Pause3Id, 3, v => pr.Pause3Id = v);
        Heal(pr.Pause4StartedAt, pr.Pause4StoppedAt, pr.Pause4Id, 4, v => pr.Pause4Id = v);
        Heal(pr.Pause5StartedAt, pr.Pause5StoppedAt, pr.Pause5Id, 5, v => pr.Pause5Id = v);
    }

    /// <summary>
    /// The five-minute (flag-off) decimal flex chain used by the FOUR
    /// mobile/kiosk punch-clock save legs, byte-for-byte the formula they have
    /// always used — extracted only so the seconds-column clear cannot be
    /// forgotten by one of them.
    ///
    /// INTENTIONAL DIVERGENCE — do not "unify" without a separate change. This
    /// chain differs from the canonical
    /// <see cref="PlanRegistrationHelper.ApplyNettoFlexChainDecimal"/> in two
    /// ways, both deliberate here:
    ///  1. it does NOT consult <c>NettoHoursOverrideActive</c> — it always
    ///     chains on the computed netto hours, unlike the one-minute branch of
    ///     the same fork and unlike every other decimal chain site;
    ///  2. it associates the arithmetic as
    ///     <c>SumFlexStart + Flex - PaiedOutFlex</c> rather than
    ///     <c>SumFlexStart + Netto - PlanHours - PaiedOutFlex</c>, which is the
    ///     same value in exact arithmetic but can differ in the last bit of a
    ///     double.
    /// Unifying them is a candidate follow-up, out of scope here for the reason
    /// spelled out at the other gated site
    /// (TimePlanningPlanningService.UpdateByCurrentUserNam). The ONLY new
    /// behaviour here is the ClearSumFlexSeconds call.
    /// </summary>
    private static void ApplyPunchClockFlexChainDecimal(
        PlanRegistration planRegistration, PlanRegistration? preTimePlanning, double hours)
    {
        planRegistration.NettoHours = hours;
        planRegistration.Flex = hours - planRegistration.PlanHours;
        if (preTimePlanning != null)
        {
            planRegistration.SumFlexEnd =
                preTimePlanning.SumFlexEnd + planRegistration.Flex - planRegistration.PaiedOutFlex;
            planRegistration.SumFlexStart = preTimePlanning.SumFlexEnd;
        }
        else
        {
            planRegistration.SumFlexEnd = planRegistration.Flex - planRegistration.PaiedOutFlex;
            planRegistration.SumFlexStart = 0;
        }

        FlexChain.ClearSumFlexSeconds(planRegistration);
    }

    /// <summary>
    /// The write guard for both UpdateWorkingHour overloads: a failure to
    /// return when this (site, day) may NOT be written, else null. Neither
    /// overload has a try/catch, so this answers with a message instead of
    /// letting the interceptor throw.
    ///
    /// Named for what it answers, not for one of its reasons: it refuses on two
    /// distinct grounds -- the day is locked, or the site could not be resolved
    /// at all -- and only the first is a day-lock outcome. (It is also not the
    /// same method as TimePlanningPlanningService.CheckDayLockAsync, which
    /// takes a loaded PlanRegistration; an earlier audit flagged the shared
    /// name as a trap.)
    ///
    /// Locked case: the message follows the planning service's rule, the row's
    /// own Reconciled flag, so mobile says what web says for the same day
    /// (spec §11.3). The row may not be loaded yet (or may not exist), so the
    /// flag costs one cheap query, and only when the day is locked.
    ///
    /// Null site id REFUSES. null is this method's "writable, proceed" answer,
    /// so returning it for an unresolvable site would waive the freeze for
    /// exactly the caller whose day cannot be evaluated -- and for a rule whose
    /// purpose is "this day cannot be written", the unknown case must refuse,
    /// not permit. It costs nothing: the kiosk overload dereferences the same
    /// id with `!` a few hundred lines later, so a null that got past here
    /// ended as a raw InvalidOperationException instead of a message.
    /// </summary>
    private async Task<OperationResult?> RefuseIfNotWritableAsync(int? sdkSitId, DateTime date)
    {
        if (sdkSitId is not { } siteId)
        {
            return new OperationResult(false, localizationService.GetString("SiteNotFound"));
        }

        var lockedThrough = await DayLockHelper.LockedThroughAsync(dbContext, siteId);
        if (!DayLockHelper.IsLocked(lockedThrough, date))
        {
            return null;
        }

        return new OperationResult(false, localizationService.GetString(
            await DayLockHelper.LockedMessageKeyAsync(dbContext, siteId, date)));
    }

    public async Task<OperationResult> UpdateWorkingHour(TimePlanningWorkingHoursUpdateModel model)
    {
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] === UpdateWorkingHour (PERSONAL mode, 1-param) entered ===");
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] model.Date={model.Date:yyyy-MM-dd}, Shift1Start={model.Shift1Start}, Shift1Stop={model.Shift1Stop}, Shift1Pause={model.Shift1Pause}");
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] model.Start1StartedAt={model.Start1StartedAt}, model.Stop1StoppedAt={model.Stop1StoppedAt}");

        var sdkCore = await coreHelper.GetCore();
        var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
        var currentUserAsync = await userService.GetCurrentUserAsync();
        if (currentUserAsync == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] EARLY RETURN: GetCurrentUserAsync returned null (JWT missing or invalid)");
            return new OperationResult(false, localizationService.GetString("UserNotFound"));
        }
        var currentUser = baseDbContext.Users
            .Single(x => x.Id == currentUserAsync.Id);
        var userEmail = (currentUser.Email ?? "").Trim().ToLower();
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] Current user: Id={currentUserAsync.Id}, email={userEmail}");

        var sdkWorker = await sdkDbContext.Workers.FirstOrDefaultAsync(x =>
            x.Email.ToLower() == userEmail &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] sdkWorker found: {sdkWorker != null}, Id={sdkWorker?.Id}");

        var sdkSiteWorker = sdkWorker == null ? null : await sdkDbContext.SiteWorkers.FirstOrDefaultAsync(x =>
            x.WorkerId == sdkWorker.Id &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] sdkSiteWorker found: {sdkSiteWorker != null}, SiteId={sdkSiteWorker?.SiteId}");

        var sdkSite = sdkSiteWorker == null ? null : await sdkDbContext.Sites.FirstOrDefaultAsync(x =>
            x.Id == sdkSiteWorker.SiteId &&
            x.WorkflowState != Constants.WorkflowStates.Removed);
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] sdkSite found: {sdkSite != null}, MicrotingUid={sdkSite?.MicrotingUid}");

        if (sdkSite == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] EARLY RETURN: sdkSite is null, returning SiteNotFound");
            return new OperationResult(
                false,
                localizationService.GetString("SiteNotFound"));
        }

        var assignedSite = await dbContext.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync(x => x.SiteId == sdkSite.MicrotingUid);
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] assignedSite found: {assignedSite != null}, AllowEdit={assignedSite?.AllowEditOfRegistrations}, DaysBackEnabled={assignedSite?.DaysBackInTimeAllowedEditingEnabled}");

        // Guard: when both editing flags are disabled, the worker is not allowed
        // to mutate their own registrations from the mobile app — except for
        // today's registration, which is the punchclock-equivalent flow.
        var today = DateTime.Now.Date;
        if (assignedSite != null
            && !assignedSite.AllowEditOfRegistrations
            && !assignedSite.DaysBackInTimeAllowedEditingEnabled
            && model.Date.Date != today)
        {
            return new OperationResult(
                false,
                localizationService.GetString("EditingNotAllowedForWorker"));
        }

        if (await RefuseIfNotWritableAsync(sdkSite.MicrotingUid, model.Date) is { } refusal)
        {
            return refusal;
        }

        var todayAtMidnight = model.Date;
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] Querying PlanRegistrations: Date={todayAtMidnight:yyyy-MM-dd}, SdkSitId={sdkSite.MicrotingUid}");

        var planRegistration = await dbContext.PlanRegistrations
            .Where(x => x.Date == todayAtMidnight)
            .Where(x => x.SdkSitId == sdkSite.MicrotingUid)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync();
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] DB lookup result: planRegistration found={planRegistration != null}, Id={planRegistration?.Id}, WorkflowState={planRegistration?.WorkflowState}");

        if (planRegistration == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] planRegistration is NULL -- will CREATE new row for Date={model.Date:yyyy-MM-dd}, SdkSitId={sdkSite.MicrotingUid}");
            model.Date = new DateTime(model.Date.Year, model.Date.Month, model.Date.Day, 0, 0, 0);
            planRegistration = new PlanRegistration
            {
                MessageId = null,
                PlanText = "",
                Date = model.Date,
                PlanHours = 0,
                UpdatedByUserId = userService.UserId,
                CommentOffice = "",
                CommentOfficeAll = "",
                NettoHours = 0,
                PaiedOutFlex = 0,
                Pause1Id = model.Shift1Pause ?? 0,
                Pause2Id = model.Shift2Pause ?? 0,
                Start1Id = model.Shift1Start ?? 0,
                Start2Id = model.Shift2Start ?? 0,
                Stop1Id = model.Shift1Stop ?? 0,
                Stop2Id = model.Shift2Stop ?? 0,
                Start3Id = model.Shift3Start ?? 0,
                Stop3Id = model.Shift3Stop ?? 0,
                Pause3Id = model.Shift3Pause ?? 0,
                Start4Id = model.Shift4Start ?? 0,
                Stop4Id = model.Shift4Stop ?? 0,
                Pause4Id = model.Shift4Pause ?? 0,
                Start5Id = model.Shift5Start ?? 0,
                Stop5Id = model.Shift5Stop ?? 0,
                Pause5Id = model.Shift5Pause ?? 0,
                Start1StartedAt = string.IsNullOrEmpty(model.Start1StartedAt)
                    ? null
                    : DateTime.Parse(model.Start1StartedAt),
                Stop1StoppedAt = string.IsNullOrEmpty(model.Stop1StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop1StoppedAt),
                Pause1StartedAt = string.IsNullOrEmpty(model.Pause1StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause1StartedAt),
                Pause1StoppedAt = string.IsNullOrEmpty(model.Pause1StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause1StoppedAt),
                Start2StartedAt = string.IsNullOrEmpty(model.Start2StartedAt)
                    ? null
                    : DateTime.Parse(model.Start2StartedAt),
                Stop2StoppedAt = string.IsNullOrEmpty(model.Stop2StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop2StoppedAt),
                Start3StartedAt = string.IsNullOrEmpty(model.Start3StartedAt)
                    ? null
                    : DateTime.Parse(model.Start3StartedAt),
                Stop3StoppedAt = string.IsNullOrEmpty(model.Stop3StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop3StoppedAt),
                Start4StartedAt = string.IsNullOrEmpty(model.Start4StartedAt)
                    ? null
                    : DateTime.Parse(model.Start4StartedAt),
                Stop4StoppedAt = string.IsNullOrEmpty(model.Stop4StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop4StoppedAt),
                Start5StartedAt = string.IsNullOrEmpty(model.Start5StartedAt)
                    ? null
                    : DateTime.Parse(model.Start5StartedAt),
                Stop5StoppedAt = string.IsNullOrEmpty(model.Stop5StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop5StoppedAt),
                Pause10StartedAt = string.IsNullOrEmpty(model.Pause10StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause10StartedAt),
                Pause10StoppedAt = string.IsNullOrEmpty(model.Pause10StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause10StoppedAt),
                Pause11StartedAt = string.IsNullOrEmpty(model.Pause11StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause11StartedAt),
                Pause11StoppedAt = string.IsNullOrEmpty(model.Pause11StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause11StoppedAt),
                Pause12StartedAt = string.IsNullOrEmpty(model.Pause12StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause12StartedAt),
                Pause12StoppedAt = string.IsNullOrEmpty(model.Pause12StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause12StoppedAt),
                Pause13StartedAt = string.IsNullOrEmpty(model.Pause13StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause13StartedAt),
                Pause13StoppedAt = string.IsNullOrEmpty(model.Pause13StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause13StoppedAt),
                Pause14StartedAt = string.IsNullOrEmpty(model.Pause14StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause14StartedAt),
                Pause14StoppedAt = string.IsNullOrEmpty(model.Pause14StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause14StoppedAt),
                Pause15StartedAt = string.IsNullOrEmpty(model.Pause15StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause15StartedAt),
                Pause15StoppedAt = string.IsNullOrEmpty(model.Pause15StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause15StoppedAt),
                Pause16StartedAt = string.IsNullOrEmpty(model.Pause16StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause16StartedAt),
                Pause16StoppedAt = string.IsNullOrEmpty(model.Pause16StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause16StoppedAt),
                Pause17StartedAt = string.IsNullOrEmpty(model.Pause17StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause17StartedAt),
                Pause17StoppedAt = string.IsNullOrEmpty(model.Pause17StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause17StoppedAt),
                Pause18StartedAt = string.IsNullOrEmpty(model.Pause18StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause18StartedAt),
                Pause18StoppedAt = string.IsNullOrEmpty(model.Pause18StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause18StoppedAt),
                Pause19StartedAt = string.IsNullOrEmpty(model.Pause19StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause19StartedAt),
                Pause19StoppedAt = string.IsNullOrEmpty(model.Pause19StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause19StoppedAt),
                Pause100StartedAt = string.IsNullOrEmpty(model.Pause100StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause100StartedAt),
                Pause100StoppedAt = string.IsNullOrEmpty(model.Pause100StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause100StoppedAt),
                Pause101StartedAt = string.IsNullOrEmpty(model.Pause101StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause101StartedAt),
                Pause101StoppedAt = string.IsNullOrEmpty(model.Pause101StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause101StoppedAt),
                Pause102StartedAt = string.IsNullOrEmpty(model.Pause102StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause102StartedAt),
                Pause102StoppedAt = string.IsNullOrEmpty(model.Pause102StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause102StoppedAt),

                Pause2StartedAt = string.IsNullOrEmpty(model.Pause2StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause2StartedAt),
                Pause2StoppedAt = string.IsNullOrEmpty(model.Pause2StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause2StoppedAt),
                Pause20StartedAt = string.IsNullOrEmpty(model.Pause20StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause20StartedAt),
                Pause20StoppedAt = string.IsNullOrEmpty(model.Pause20StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause20StoppedAt),
                Pause21StartedAt = string.IsNullOrEmpty(model.Pause21StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause21StartedAt),
                Pause21StoppedAt = string.IsNullOrEmpty(model.Pause21StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause21StoppedAt),
                Pause22StartedAt = string.IsNullOrEmpty(model.Pause22StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause22StartedAt),
                Pause22StoppedAt = string.IsNullOrEmpty(model.Pause22StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause22StoppedAt),
                Pause23StartedAt = string.IsNullOrEmpty(model.Pause23StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause23StartedAt),
                Pause23StoppedAt = string.IsNullOrEmpty(model.Pause23StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause23StoppedAt),
                Pause24StartedAt = string.IsNullOrEmpty(model.Pause24StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause24StartedAt),
                Pause24StoppedAt = string.IsNullOrEmpty(model.Pause24StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause24StoppedAt),
                Pause25StartedAt = string.IsNullOrEmpty(model.Pause25StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause25StartedAt),
                Pause25StoppedAt = string.IsNullOrEmpty(model.Pause25StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause25StoppedAt),
                Pause26StartedAt = string.IsNullOrEmpty(model.Pause26StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause26StartedAt),
                Pause26StoppedAt = string.IsNullOrEmpty(model.Pause26StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause26StoppedAt),
                Pause27StartedAt = string.IsNullOrEmpty(model.Pause27StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause27StartedAt),
                Pause27StoppedAt = string.IsNullOrEmpty(model.Pause27StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause27StoppedAt),
                Pause28StartedAt = string.IsNullOrEmpty(model.Pause28StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause28StartedAt),
                Pause28StoppedAt = string.IsNullOrEmpty(model.Pause28StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause28StoppedAt),
                Pause29StartedAt = string.IsNullOrEmpty(model.Pause29StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause29StartedAt),
                Pause29StoppedAt = string.IsNullOrEmpty(model.Pause29StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause29StoppedAt),
                Pause200StartedAt = string.IsNullOrEmpty(model.Pause200StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause200StartedAt),
                Pause200StoppedAt = string.IsNullOrEmpty(model.Pause200StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause200StoppedAt),
                Pause201StartedAt = string.IsNullOrEmpty(model.Pause201StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause201StartedAt),
                Pause201StoppedAt = string.IsNullOrEmpty(model.Pause201StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause201StoppedAt),
                Pause202StartedAt = string.IsNullOrEmpty(model.Pause202StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause202StartedAt),
                Pause202StoppedAt = string.IsNullOrEmpty(model.Pause202StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause202StoppedAt),
                Pause3StartedAt = string.IsNullOrEmpty(model.Pause3StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause3StartedAt),
                Pause3StoppedAt = string.IsNullOrEmpty(model.Pause3StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause3StoppedAt),
                Pause4StartedAt = string.IsNullOrEmpty(model.Pause4StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause4StartedAt),
                Pause4StoppedAt = string.IsNullOrEmpty(model.Pause4StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause4StoppedAt),
                Pause5StartedAt = string.IsNullOrEmpty(model.Pause5StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause5StartedAt),
                Pause5StoppedAt = string.IsNullOrEmpty(model.Pause5StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause5StoppedAt),
                Flex = 0,
                WorkerComment = model.CommentWorker,
                SdkSitId = sdkSite.MicrotingUid!.Value,
                Shift1PauseNumber = model.Shift1PauseNumber,
                Shift2PauseNumber = model.Shift2PauseNumber,
            };


            planRegistration = PlanRegistrationHelper.CalculatePauseAutoBreakCalculationActive(assignedSite, planRegistration);

            // Self-heal a corrupt incoming pauseNId from the truthful pause
            // timestamps before the inline netto math (5-min sites, flag on).
            SelfHealCorruptPauseIds(planRegistration, assignedSite);

            // Write-time mode marker: this save carries Start/Stop registrations,
            // so record the input mode (UseOneMinuteIntervals) in force at THIS
            // write. Display/calc renders the row per this marker forever; a null
            // site leaves the marker unchanged (mode unknown → resolved via the
            // AssignedSiteVersions timeline fallback).
            if (assignedSite != null)
            {
                planRegistration.RegisteredUnderOneMinuteIntervals = assignedSite.UseOneMinuteIntervals;
            }

            double nettoMinutes = FlexChain.ComputeNettoMinutesFlagOff(planRegistration);

            double hours = nettoMinutes / 60;
            var preTimePlanning =
                await dbContext.PlanRegistrations.AsNoTracking()
                    .Where(x => x.Date < planRegistration.Date && x.SdkSitId == sdkSite.MicrotingUid)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .OrderByDescending(x => x.Date).FirstOrDefaultAsync();

            // Phase 2: when UseOneMinuteIntervals is on, recompute NettoHours
            // from DateTime deltas (precise to the second) and write
            // *InSeconds columns as the source of truth; back-derive the
            // legacy double hour fields.
            if (assignedSite != null && assignedSite.UseOneMinuteIntervals)
            {
                // Single-row save, not a loop, so resolving the predecessor here
                // is not an N+1 — and costs nothing once its marker or the site's
                // effective date can answer.
                FlexChain.ApplyNettoFlexChainSecondPrecision(
                    planRegistration, preTimePlanning,
                    await OneMinuteModeTimeline.ResolveRowModeOrNullAsync(
                        dbContext, assignedSite, preTimePlanning));
            }
            else
            {
                ApplyPunchClockFlexChainDecimal(planRegistration, preTimePlanning, hours);
            }

            Console.WriteLine($"[DEBUG-GRPC-UPDATE] PERSONAL CREATE: Before planRegistration.Create(dbContext) -- SdkSitId={planRegistration.SdkSitId}, Date={planRegistration.Date:yyyy-MM-dd}, Start1Id={planRegistration.Start1Id}, Stop1Id={planRegistration.Stop1Id}, Pause1Id={planRegistration.Pause1Id}, Start1StartedAt={planRegistration.Start1StartedAt}, Stop1StoppedAt={planRegistration.Stop1StoppedAt}, NettoHours={planRegistration.NettoHours}");
            await planRegistration.Create(dbContext).ConfigureAwait(false);
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] PERSONAL CREATE: After planRegistration.Create -- Id={planRegistration.Id}, WorkflowState={planRegistration.WorkflowState}");
        }
        else
        {
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] PERSONAL UPDATE: planRegistration EXISTS -- will UPDATE existing row Id={planRegistration.Id}, Date={planRegistration.Date:yyyy-MM-dd}, current Start1Id={planRegistration.Start1Id}, current Stop1Id={planRegistration.Stop1Id}");
            planRegistration.UpdatedByUserId = userService.UserId;
            planRegistration.Pause1Id = model.Shift1Pause ?? 0;
            planRegistration.Pause2Id = model.Shift2Pause ?? 0;
            planRegistration.Start1Id = model.Shift1Start ?? 0;
            planRegistration.Start2Id = model.Shift2Start ?? 0;
            planRegistration.Stop1Id = model.Shift1Stop ?? 0;
            planRegistration.Stop2Id = model.Shift2Stop ?? 0;
            planRegistration.Start3Id = model.Shift3Start ?? 0;
            planRegistration.Stop3Id = model.Shift3Stop ?? 0;
            planRegistration.Pause3Id = model.Shift3Pause ?? 0;
            planRegistration.Start4Id = model.Shift4Start ?? 0;
            planRegistration.Stop4Id = model.Shift4Stop ?? 0;
            planRegistration.Pause4Id = model.Shift4Pause ?? 0;
            planRegistration.Start5Id = model.Shift5Start ?? 0;
            planRegistration.Stop5Id = model.Shift5Stop ?? 0;
            planRegistration.WorkerComment = model.CommentWorker;

            planRegistration.Start1StartedAt = string.IsNullOrEmpty(model.Start1StartedAt)
                ? null
                : DateTime.Parse(model.Start1StartedAt);
            planRegistration.Stop1StoppedAt = string.IsNullOrEmpty(model.Stop1StoppedAt)
                ? null
                : DateTime.Parse(model.Stop1StoppedAt);
            planRegistration.Pause1StartedAt = string.IsNullOrEmpty(model.Pause1StartedAt)
                ? null
                : DateTime.Parse(model.Pause1StartedAt);
            planRegistration.Pause1StoppedAt = string.IsNullOrEmpty(model.Pause1StoppedAt)
                ? null
                : DateTime.Parse(model.Pause1StoppedAt);
            planRegistration.Start2StartedAt = string.IsNullOrEmpty(model.Start2StartedAt)
                ? null
                : DateTime.Parse(model.Start2StartedAt);
            planRegistration.Stop2StoppedAt = string.IsNullOrEmpty(model.Stop2StoppedAt)
                ? null
                : DateTime.Parse(model.Stop2StoppedAt);
            planRegistration.Start3StartedAt = string.IsNullOrEmpty(model.Start3StartedAt)
                ? null
                : DateTime.Parse(model.Start3StartedAt);
            planRegistration.Stop3StoppedAt = string.IsNullOrEmpty(model.Stop3StoppedAt)
                ? null
                : DateTime.Parse(model.Stop3StoppedAt);
            planRegistration.Start4StartedAt = string.IsNullOrEmpty(model.Start4StartedAt)
                ? null
                : DateTime.Parse(model.Start4StartedAt);
            planRegistration.Stop4StoppedAt = string.IsNullOrEmpty(model.Stop4StoppedAt)
                ? null
                : DateTime.Parse(model.Stop4StoppedAt);
            planRegistration.Start5StartedAt = string.IsNullOrEmpty(model.Start5StartedAt)
                ? null
                : DateTime.Parse(model.Start5StartedAt);
            planRegistration.Stop5StoppedAt = string.IsNullOrEmpty(model.Stop5StoppedAt)
                ? null
                : DateTime.Parse(model.Stop5StoppedAt);

            planRegistration.Pause10StartedAt = string.IsNullOrEmpty(model.Pause10StartedAt)
                ? null
                : DateTime.Parse(model.Pause10StartedAt);
            planRegistration.Pause10StoppedAt = string.IsNullOrEmpty(model.Pause10StoppedAt)
                ? null
                : DateTime.Parse(model.Pause10StoppedAt);
            planRegistration.Pause11StartedAt = string.IsNullOrEmpty(model.Pause11StartedAt)
                ? null
                : DateTime.Parse(model.Pause11StartedAt);
            planRegistration.Pause11StoppedAt = string.IsNullOrEmpty(model.Pause11StoppedAt)
                ? null
                : DateTime.Parse(model.Pause11StoppedAt);
            planRegistration.Pause12StartedAt = string.IsNullOrEmpty(model.Pause12StartedAt)
                ? null
                : DateTime.Parse(model.Pause12StartedAt);
            planRegistration.Pause12StoppedAt = string.IsNullOrEmpty(model.Pause12StoppedAt)
                ? null
                : DateTime.Parse(model.Pause12StoppedAt);
            planRegistration.Pause13StartedAt = string.IsNullOrEmpty(model.Pause13StartedAt)
                ? null
                : DateTime.Parse(model.Pause13StartedAt);
            planRegistration.Pause13StoppedAt = string.IsNullOrEmpty(model.Pause13StoppedAt)
                ? null
                : DateTime.Parse(model.Pause13StoppedAt);
            planRegistration.Pause14StartedAt = string.IsNullOrEmpty(model.Pause14StartedAt)
                ? null
                : DateTime.Parse(model.Pause14StartedAt);
            planRegistration.Pause14StoppedAt = string.IsNullOrEmpty(model.Pause14StoppedAt)
                ? null
                : DateTime.Parse(model.Pause14StoppedAt);
            planRegistration.Pause15StartedAt = string.IsNullOrEmpty(model.Pause15StartedAt)
                ? null
                : DateTime.Parse(model.Pause15StartedAt);
            planRegistration.Pause15StoppedAt = string.IsNullOrEmpty(model.Pause15StoppedAt)
                ? null
                : DateTime.Parse(model.Pause15StoppedAt);
            planRegistration.Pause16StartedAt = string.IsNullOrEmpty(model.Pause16StartedAt)
                ? null
                : DateTime.Parse(model.Pause16StartedAt);
            planRegistration.Pause16StoppedAt = string.IsNullOrEmpty(model.Pause16StoppedAt)
                ? null
                : DateTime.Parse(model.Pause16StoppedAt);
            planRegistration.Pause17StartedAt = string.IsNullOrEmpty(model.Pause17StartedAt)
                ? null
                : DateTime.Parse(model.Pause17StartedAt);
            planRegistration.Pause17StoppedAt = string.IsNullOrEmpty(model.Pause17StoppedAt)
                ? null
                : DateTime.Parse(model.Pause17StoppedAt);
            planRegistration.Pause18StartedAt = string.IsNullOrEmpty(model.Pause18StartedAt)
                ? null
                : DateTime.Parse(model.Pause18StartedAt);
            planRegistration.Pause18StoppedAt = string.IsNullOrEmpty(model.Pause18StoppedAt)
                ? null
                : DateTime.Parse(model.Pause18StoppedAt);
            planRegistration.Pause19StartedAt = string.IsNullOrEmpty(model.Pause19StartedAt)
                ? null
                : DateTime.Parse(model.Pause19StartedAt);
            planRegistration.Pause19StoppedAt = string.IsNullOrEmpty(model.Pause19StoppedAt)
                ? null
                : DateTime.Parse(model.Pause19StoppedAt);
            planRegistration.Pause100StartedAt = string.IsNullOrEmpty(model.Pause100StartedAt)
                ? null
                : DateTime.Parse(model.Pause100StartedAt);
            planRegistration.Pause100StoppedAt = string.IsNullOrEmpty(model.Pause100StoppedAt)
                ? null
                : DateTime.Parse(model.Pause100StoppedAt);
            planRegistration.Pause101StartedAt = string.IsNullOrEmpty(model.Pause101StartedAt)
                ? null
                : DateTime.Parse(model.Pause101StartedAt);
            planRegistration.Pause101StoppedAt = string.IsNullOrEmpty(model.Pause101StoppedAt)
                ? null
                : DateTime.Parse(model.Pause101StoppedAt);
            planRegistration.Pause102StartedAt = string.IsNullOrEmpty(model.Pause102StartedAt)
                ? null
                : DateTime.Parse(model.Pause102StartedAt);
            planRegistration.Pause102StoppedAt = string.IsNullOrEmpty(model.Pause102StoppedAt)
                ? null
                : DateTime.Parse(model.Pause102StoppedAt);

            planRegistration.Pause2StartedAt = string.IsNullOrEmpty(model.Pause2StartedAt)
                ? null
                : DateTime.Parse(model.Pause2StartedAt);
            planRegistration.Pause2StoppedAt = string.IsNullOrEmpty(model.Pause2StoppedAt)
                ? null
                : DateTime.Parse(model.Pause2StoppedAt);
            planRegistration.Pause20StartedAt = string.IsNullOrEmpty(model.Pause20StartedAt)
                ? null
                : DateTime.Parse(model.Pause20StartedAt);
            planRegistration.Pause20StoppedAt = string.IsNullOrEmpty(model.Pause20StoppedAt)
                ? null
                : DateTime.Parse(model.Pause20StoppedAt);
            planRegistration.Pause21StartedAt = string.IsNullOrEmpty(model.Pause21StartedAt)
                ? null
                : DateTime.Parse(model.Pause21StartedAt);
            planRegistration.Pause21StoppedAt = string.IsNullOrEmpty(model.Pause21StoppedAt)
                ? null
                : DateTime.Parse(model.Pause21StoppedAt);
            planRegistration.Pause22StartedAt = string.IsNullOrEmpty(model.Pause22StartedAt)
                ? null
                : DateTime.Parse(model.Pause22StartedAt);
            planRegistration.Pause22StoppedAt = string.IsNullOrEmpty(model.Pause22StoppedAt)
                ? null
                : DateTime.Parse(model.Pause22StoppedAt);
            planRegistration.Pause23StartedAt = string.IsNullOrEmpty(model.Pause23StartedAt)
                ? null
                : DateTime.Parse(model.Pause23StartedAt);
            planRegistration.Pause23StoppedAt = string.IsNullOrEmpty(model.Pause23StoppedAt)
                ? null
                : DateTime.Parse(model.Pause23StoppedAt);
            planRegistration.Pause24StartedAt = string.IsNullOrEmpty(model.Pause24StartedAt)
                ? null
                : DateTime.Parse(model.Pause24StartedAt);
            planRegistration.Pause24StoppedAt = string.IsNullOrEmpty(model.Pause24StoppedAt)
                ? null
                : DateTime.Parse(model.Pause24StoppedAt);
            planRegistration.Pause25StartedAt = string.IsNullOrEmpty(model.Pause25StartedAt)
                ? null
                : DateTime.Parse(model.Pause25StartedAt);
            planRegistration.Pause25StoppedAt = string.IsNullOrEmpty(model.Pause25StoppedAt)
                ? null
                : DateTime.Parse(model.Pause25StoppedAt);
            planRegistration.Pause26StartedAt = string.IsNullOrEmpty(model.Pause26StartedAt)
                ? null
                : DateTime.Parse(model.Pause26StartedAt);
            planRegistration.Pause26StoppedAt = string.IsNullOrEmpty(model.Pause26StoppedAt)
                ? null
                : DateTime.Parse(model.Pause26StoppedAt);
            planRegistration.Pause27StartedAt = string.IsNullOrEmpty(model.Pause27StartedAt)
                ? null
                : DateTime.Parse(model.Pause27StartedAt);
            planRegistration.Pause27StoppedAt = string.IsNullOrEmpty(model.Pause27StoppedAt)
                ? null
                : DateTime.Parse(model.Pause27StoppedAt);
            planRegistration.Pause28StartedAt = string.IsNullOrEmpty(model.Pause28StartedAt)
                ? null
                : DateTime.Parse(model.Pause28StartedAt);
            planRegistration.Pause28StoppedAt = string.IsNullOrEmpty(model.Pause28StoppedAt)
                ? null
                : DateTime.Parse(model.Pause28StoppedAt);
            planRegistration.Pause29StartedAt = string.IsNullOrEmpty(model.Pause29StartedAt)
                ? null
                : DateTime.Parse(model.Pause29StartedAt);
            planRegistration.Pause29StoppedAt = string.IsNullOrEmpty(model.Pause29StoppedAt)
                ? null
                : DateTime.Parse(model.Pause29StoppedAt);
            planRegistration.Pause200StartedAt = string.IsNullOrEmpty(model.Pause200StartedAt)
                ? null
                : DateTime.Parse(model.Pause200StartedAt);
            planRegistration.Pause200StoppedAt = string.IsNullOrEmpty(model.Pause200StoppedAt)
                ? null
                : DateTime.Parse(model.Pause200StoppedAt);
            planRegistration.Pause201StartedAt = string.IsNullOrEmpty(model.Pause201StartedAt)
                ? null
                : DateTime.Parse(model.Pause201StartedAt);
            planRegistration.Pause201StoppedAt = string.IsNullOrEmpty(model.Pause201StoppedAt)
                ? null
                : DateTime.Parse(model.Pause201StoppedAt);
            planRegistration.Pause202StartedAt = string.IsNullOrEmpty(model.Pause202StartedAt)
                ? null
                : DateTime.Parse(model.Pause202StartedAt);
            planRegistration.Pause202StoppedAt = string.IsNullOrEmpty(model.Pause202StoppedAt)
                ? null
                : DateTime.Parse(model.Pause202StoppedAt);

            planRegistration.Pause3StartedAt = string.IsNullOrEmpty(model.Pause3StartedAt)
                ? null
                : DateTime.Parse(model.Pause3StartedAt);
            planRegistration.Pause3StoppedAt = string.IsNullOrEmpty(model.Pause3StoppedAt)
                ? null
                : DateTime.Parse(model.Pause3StoppedAt);

            planRegistration.Pause4StartedAt = string.IsNullOrEmpty(model.Pause4StartedAt)
                ? null
                : DateTime.Parse(model.Pause4StartedAt);
            planRegistration.Pause4StoppedAt = string.IsNullOrEmpty(model.Pause4StoppedAt)
                ? null
                : DateTime.Parse(model.Pause4StoppedAt);

            planRegistration.Pause5StartedAt = string.IsNullOrEmpty(model.Pause5StartedAt)
                ? null
                : DateTime.Parse(model.Pause5StartedAt);
            planRegistration.Pause5StoppedAt = string.IsNullOrEmpty(model.Pause5StoppedAt)
                ? null
                : DateTime.Parse(model.Pause5StoppedAt);

            planRegistration.Shift1PauseNumber = model.Shift1PauseNumber;
            planRegistration.Shift2PauseNumber = model.Shift2PauseNumber;


            planRegistration = PlanRegistrationHelper.CalculatePauseAutoBreakCalculationActive(assignedSite, planRegistration);

            // Self-heal a corrupt incoming pauseNId from the truthful pause
            // timestamps before the inline netto math (5-min sites, flag on).
            SelfHealCorruptPauseIds(planRegistration, assignedSite);

            // Write-time mode marker: this save carries Start/Stop registrations,
            // so record the input mode (UseOneMinuteIntervals) in force at THIS
            // write. Display/calc renders the row per this marker forever; a null
            // site leaves the marker unchanged (mode unknown → resolved via the
            // AssignedSiteVersions timeline fallback).
            if (assignedSite != null)
            {
                planRegistration.RegisteredUnderOneMinuteIntervals = assignedSite.UseOneMinuteIntervals;
            }

            double nettoMinutes = FlexChain.ComputeNettoMinutesFlagOff(planRegistration);

            double hours = nettoMinutes / 60;
            var preTimePlanning =
                await dbContext.PlanRegistrations.AsNoTracking()
                    .Where(x => x.Date < planRegistration.Date && x.SdkSitId == sdkSite.MicrotingUid)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .OrderByDescending(x => x.Date).FirstOrDefaultAsync();

            // Phase 2: when UseOneMinuteIntervals is on, recompute NettoHours
            // from DateTime deltas (precise to the second) and write
            // *InSeconds columns as the source of truth; back-derive the
            // legacy double hour fields.
            if (assignedSite != null && assignedSite.UseOneMinuteIntervals)
            {
                // Single-row save, not a loop, so resolving the predecessor here
                // is not an N+1 — and costs nothing once its marker or the site's
                // effective date can answer.
                FlexChain.ApplyNettoFlexChainSecondPrecision(
                    planRegistration, preTimePlanning,
                    await OneMinuteModeTimeline.ResolveRowModeOrNullAsync(
                        dbContext, assignedSite, preTimePlanning));
            }
            else
            {
                ApplyPunchClockFlexChainDecimal(planRegistration, preTimePlanning, hours);
            }

            Console.WriteLine($"[DEBUG-GRPC-UPDATE] PERSONAL UPDATE: Before planRegistration.Update(dbContext) -- Id={planRegistration.Id}, SdkSitId={planRegistration.SdkSitId}, Date={planRegistration.Date:yyyy-MM-dd}, Start1Id={planRegistration.Start1Id}, Stop1Id={planRegistration.Stop1Id}, Pause1Id={planRegistration.Pause1Id}, Start1StartedAt={planRegistration.Start1StartedAt}, Stop1StoppedAt={planRegistration.Stop1StoppedAt}, NettoHours={planRegistration.NettoHours}");
            await planRegistration.Update(dbContext).ConfigureAwait(false);
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] PERSONAL UPDATE: After planRegistration.Update -- Id={planRegistration.Id}, WorkflowState={planRegistration.WorkflowState}");
        }

        Console.WriteLine($"[DEBUG-GRPC-UPDATE] PERSONAL mode: returning OperationResult(true)");
        return new OperationResult(true);
    }

    public async Task<OperationResult> UpdateWorkingHour(int? sdkSiteId, TimePlanningWorkingHoursUpdateModel model,
        string token)
    {
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] === UpdateWorkingHour (KIOSK mode, 3-param) entered === sdkSiteId={sdkSiteId}, Date={model.Date:yyyy-MM-dd}, token={token[..Math.Min(8, token.Length)]}...");
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK: model.Shift1Start={model.Shift1Start}, Shift1Stop={model.Shift1Stop}, Shift1Pause={model.Shift1Pause}, Start1StartedAt={model.Start1StartedAt}, Stop1StoppedAt={model.Stop1StoppedAt}");

        var registrationDevice = await dbContext.RegistrationDevices
            .Where(x => x.Token == token).FirstOrDefaultAsync();
        if (registrationDevice == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK: EARLY RETURN -- Token not found in RegistrationDevices");
            return new OperationDataResult<TimePlanningWorkingHoursModel>(false, "Token not found");
        }
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK: registrationDevice found, Id={registrationDevice.Id}");

        // Before both branches below (each repeats its own assigned-site lookup),
        // and after the token check so an unknown device learns nothing about
        // the lock.
        if (await RefuseIfNotWritableAsync(sdkSiteId, model.Date) is { } refusal)
        {
            return refusal;
        }

        registrationDevice.OsVersion = model.OsVersion;
        registrationDevice.Model = model.Model;
        registrationDevice.Manufacturer = model.Manufacturer;
        registrationDevice.SoftwareVersion = model.SoftwareVersion;

        await registrationDevice.Update(dbContext);

        var todayAtMidnight = model.Date;
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK: Querying PlanRegistrations: Date={todayAtMidnight:yyyy-MM-dd}, SdkSitId={sdkSiteId}");

        var planRegistration = await dbContext.PlanRegistrations
            .Where(x => x.Date == todayAtMidnight)
            .Where(x => x.SdkSitId == sdkSiteId)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync();
        Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK: DB lookup result: planRegistration found={planRegistration != null}, Id={planRegistration?.Id}, WorkflowState={planRegistration?.WorkflowState}");

        if (planRegistration == null)
        {
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK CREATE: planRegistration is NULL -- will CREATE new row");
            model.Date = new DateTime(model.Date.Year, model.Date.Month, model.Date.Day, 0, 0, 0);
            planRegistration = new PlanRegistration
            {
                MessageId = null,
                PlanText = "",
                Date = model.Date,
                PlanHours = 0,
                UpdatedByUserId = userService.UserId,
                CommentOffice = "",
                CommentOfficeAll = "",
                NettoHours = 0,
                PaiedOutFlex = 0,
                Pause1Id = model.Shift1Pause ?? 0,
                Pause2Id = model.Shift2Pause ?? 0,
                Start1Id = model.Shift1Start ?? 0,
                Start2Id = model.Shift2Start ?? 0,
                Stop1Id = model.Shift1Stop ?? 0,
                Stop2Id = model.Shift2Stop ?? 0,
                Start3Id = model.Shift3Start ?? 0,
                Stop3Id = model.Shift3Stop ?? 0,
                Pause3Id = model.Shift3Pause ?? 0,
                Start4Id = model.Shift4Start ?? 0,
                Stop4Id = model.Shift4Stop ?? 0,
                Pause4Id = model.Shift4Pause ?? 0,
                Start5Id = model.Shift5Start ?? 0,
                Stop5Id = model.Shift5Stop ?? 0,
                Pause5Id = model.Shift5Pause ?? 0,
                Start1StartedAt = string.IsNullOrEmpty(model.Start1StartedAt)
                    ? null
                    : DateTime.Parse(model.Start1StartedAt),
                Stop1StoppedAt = string.IsNullOrEmpty(model.Stop1StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop1StoppedAt),

                Start2StartedAt = string.IsNullOrEmpty(model.Start2StartedAt)
                    ? null
                    : DateTime.Parse(model.Start2StartedAt),
                Stop2StoppedAt = string.IsNullOrEmpty(model.Stop2StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop2StoppedAt),

                Start3StartedAt = string.IsNullOrEmpty(model.Start3StartedAt)
                    ? null
                    : DateTime.Parse(model.Start3StartedAt),
                Stop3StoppedAt = string.IsNullOrEmpty(model.Stop3StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop3StoppedAt),

                Start4StartedAt = string.IsNullOrEmpty(model.Start4StartedAt)
                    ? null
                    : DateTime.Parse(model.Start4StartedAt),
                Stop4StoppedAt = string.IsNullOrEmpty(model.Stop4StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop4StoppedAt),

                Start5StartedAt = string.IsNullOrEmpty(model.Start5StartedAt)
                    ? null
                    : DateTime.Parse(model.Start5StartedAt),
                Stop5StoppedAt = string.IsNullOrEmpty(model.Stop5StoppedAt)
                    ? null
                    : DateTime.Parse(model.Stop5StoppedAt),

                Pause1StartedAt = string.IsNullOrEmpty(model.Pause1StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause1StartedAt),
                Pause1StoppedAt = string.IsNullOrEmpty(model.Pause1StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause1StoppedAt),
                Pause10StartedAt = string.IsNullOrEmpty(model.Pause10StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause10StartedAt),
                Pause10StoppedAt = string.IsNullOrEmpty(model.Pause10StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause10StoppedAt),
                Pause11StartedAt = string.IsNullOrEmpty(model.Pause11StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause11StartedAt),
                Pause11StoppedAt = string.IsNullOrEmpty(model.Pause11StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause11StoppedAt),
                Pause12StartedAt = string.IsNullOrEmpty(model.Pause12StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause12StartedAt),
                Pause12StoppedAt = string.IsNullOrEmpty(model.Pause12StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause12StoppedAt),
                Pause13StartedAt = string.IsNullOrEmpty(model.Pause13StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause13StartedAt),
                Pause13StoppedAt = string.IsNullOrEmpty(model.Pause13StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause13StoppedAt),
                Pause14StartedAt = string.IsNullOrEmpty(model.Pause14StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause14StartedAt),
                Pause14StoppedAt = string.IsNullOrEmpty(model.Pause14StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause14StoppedAt),
                Pause15StartedAt = string.IsNullOrEmpty(model.Pause15StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause15StartedAt),
                Pause15StoppedAt = string.IsNullOrEmpty(model.Pause15StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause15StoppedAt),
                Pause16StartedAt = string.IsNullOrEmpty(model.Pause16StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause16StartedAt),
                Pause16StoppedAt = string.IsNullOrEmpty(model.Pause16StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause16StoppedAt),
                Pause17StartedAt = string.IsNullOrEmpty(model.Pause17StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause17StartedAt),
                Pause17StoppedAt = string.IsNullOrEmpty(model.Pause17StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause17StoppedAt),
                Pause18StartedAt = string.IsNullOrEmpty(model.Pause18StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause18StartedAt),
                Pause18StoppedAt = string.IsNullOrEmpty(model.Pause18StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause18StoppedAt),
                Pause19StartedAt = string.IsNullOrEmpty(model.Pause19StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause19StartedAt),
                Pause19StoppedAt = string.IsNullOrEmpty(model.Pause19StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause19StoppedAt),
                Pause100StartedAt = string.IsNullOrEmpty(model.Pause100StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause100StartedAt),
                Pause100StoppedAt = string.IsNullOrEmpty(model.Pause100StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause100StoppedAt),
                Pause101StartedAt = string.IsNullOrEmpty(model.Pause101StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause101StartedAt),
                Pause101StoppedAt = string.IsNullOrEmpty(model.Pause101StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause101StoppedAt),
                Pause102StartedAt = string.IsNullOrEmpty(model.Pause102StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause102StartedAt),
                Pause102StoppedAt = string.IsNullOrEmpty(model.Pause102StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause102StoppedAt),

                Pause2StartedAt = string.IsNullOrEmpty(model.Pause2StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause2StartedAt),
                Pause2StoppedAt = string.IsNullOrEmpty(model.Pause2StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause2StoppedAt),
                Pause20StartedAt = string.IsNullOrEmpty(model.Pause20StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause20StartedAt),
                Pause20StoppedAt = string.IsNullOrEmpty(model.Pause20StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause20StoppedAt),
                Pause21StartedAt = string.IsNullOrEmpty(model.Pause21StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause21StartedAt),
                Pause21StoppedAt = string.IsNullOrEmpty(model.Pause21StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause21StoppedAt),
                Pause22StartedAt = string.IsNullOrEmpty(model.Pause22StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause22StartedAt),
                Pause22StoppedAt = string.IsNullOrEmpty(model.Pause22StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause22StoppedAt),
                Pause23StartedAt = string.IsNullOrEmpty(model.Pause23StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause23StartedAt),
                Pause23StoppedAt = string.IsNullOrEmpty(model.Pause23StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause23StoppedAt),
                Pause24StartedAt = string.IsNullOrEmpty(model.Pause24StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause24StartedAt),
                Pause24StoppedAt = string.IsNullOrEmpty(model.Pause24StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause24StoppedAt),
                Pause25StartedAt = string.IsNullOrEmpty(model.Pause25StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause25StartedAt),
                Pause25StoppedAt = string.IsNullOrEmpty(model.Pause25StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause25StoppedAt),
                Pause26StartedAt = string.IsNullOrEmpty(model.Pause26StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause26StartedAt),
                Pause26StoppedAt = string.IsNullOrEmpty(model.Pause26StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause26StoppedAt),
                Pause27StartedAt = string.IsNullOrEmpty(model.Pause27StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause27StartedAt),
                Pause27StoppedAt = string.IsNullOrEmpty(model.Pause27StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause27StoppedAt),
                Pause28StartedAt = string.IsNullOrEmpty(model.Pause28StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause28StartedAt),
                Pause28StoppedAt = string.IsNullOrEmpty(model.Pause28StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause28StoppedAt),
                Pause29StartedAt = string.IsNullOrEmpty(model.Pause29StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause29StartedAt),
                Pause29StoppedAt = string.IsNullOrEmpty(model.Pause29StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause29StoppedAt),
                Pause200StartedAt = string.IsNullOrEmpty(model.Pause200StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause200StartedAt),
                Pause200StoppedAt = string.IsNullOrEmpty(model.Pause200StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause200StoppedAt),
                Pause201StartedAt = string.IsNullOrEmpty(model.Pause201StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause201StartedAt),
                Pause201StoppedAt = string.IsNullOrEmpty(model.Pause201StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause201StoppedAt),
                Pause202StartedAt = string.IsNullOrEmpty(model.Pause202StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause202StartedAt),
                Pause202StoppedAt = string.IsNullOrEmpty(model.Pause202StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause202StoppedAt),

                Pause3StartedAt = string.IsNullOrEmpty(model.Pause3StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause3StartedAt),
                Pause3StoppedAt = string.IsNullOrEmpty(model.Pause3StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause3StoppedAt),

                Pause4StartedAt = string.IsNullOrEmpty(model.Pause4StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause4StartedAt),
                Pause4StoppedAt = string.IsNullOrEmpty(model.Pause4StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause4StoppedAt),

                Pause5StartedAt = string.IsNullOrEmpty(model.Pause5StartedAt)
                    ? null
                    : DateTime.Parse(model.Pause5StartedAt),
                Pause5StoppedAt = string.IsNullOrEmpty(model.Pause5StoppedAt)
                    ? null
                    : DateTime.Parse(model.Pause5StoppedAt),
                Flex = 0,
                WorkerComment = model.CommentWorker,
                SdkSitId = sdkSiteId!.Value,
                RegistrationDeviceId = registrationDevice?.Id,
                Shift1PauseNumber = model.Shift1PauseNumber,
                Shift2PauseNumber = model.Shift2PauseNumber,
            };


            var assignedSite = await dbContext.AssignedSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(x => x.SiteId == sdkSiteId.Value);

            planRegistration = PlanRegistrationHelper.CalculatePauseAutoBreakCalculationActive(assignedSite, planRegistration);

            // Self-heal a corrupt incoming pauseNId from the truthful pause
            // timestamps before the inline netto math (5-min sites, flag on).
            SelfHealCorruptPauseIds(planRegistration, assignedSite);

            // Write-time mode marker: this save carries Start/Stop registrations,
            // so record the input mode (UseOneMinuteIntervals) in force at THIS
            // write. Display/calc renders the row per this marker forever; a null
            // site leaves the marker unchanged (mode unknown → resolved via the
            // AssignedSiteVersions timeline fallback).
            if (assignedSite != null)
            {
                planRegistration.RegisteredUnderOneMinuteIntervals = assignedSite.UseOneMinuteIntervals;
            }

            double nettoMinutes = FlexChain.ComputeNettoMinutesFlagOff(planRegistration);

            double hours = nettoMinutes / 60;
            var preTimePlanning =
                await dbContext.PlanRegistrations.AsNoTracking()
                    .Where(x => x.Date < planRegistration.Date && x.SdkSitId == sdkSiteId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .OrderByDescending(x => x.Date).FirstOrDefaultAsync();

            // Phase 2: when UseOneMinuteIntervals is on, recompute NettoHours
            // from DateTime deltas (precise to the second) and write
            // *InSeconds columns as the source of truth; back-derive the
            // legacy double hour fields.
            if (assignedSite != null && assignedSite.UseOneMinuteIntervals)
            {
                // Single-row save, not a loop, so resolving the predecessor here
                // is not an N+1 — and costs nothing once its marker or the site's
                // effective date can answer.
                FlexChain.ApplyNettoFlexChainSecondPrecision(
                    planRegistration, preTimePlanning,
                    await OneMinuteModeTimeline.ResolveRowModeOrNullAsync(
                        dbContext, assignedSite, preTimePlanning));
            }
            else
            {
                ApplyPunchClockFlexChainDecimal(planRegistration, preTimePlanning, hours);
            }

            Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK CREATE: Before planRegistration.Create(dbContext) -- SdkSitId={planRegistration.SdkSitId}, Date={planRegistration.Date:yyyy-MM-dd}, Start1Id={planRegistration.Start1Id}, Stop1Id={planRegistration.Stop1Id}, Pause1Id={planRegistration.Pause1Id}, Start1StartedAt={planRegistration.Start1StartedAt}, Stop1StoppedAt={planRegistration.Stop1StoppedAt}, NettoHours={planRegistration.NettoHours}");
            await planRegistration.Create(dbContext).ConfigureAwait(false);
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK CREATE: After planRegistration.Create -- Id={planRegistration.Id}, WorkflowState={planRegistration.WorkflowState}");
        }
        else
        {
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK UPDATE: planRegistration EXISTS -- will UPDATE existing row Id={planRegistration.Id}, Date={planRegistration.Date:yyyy-MM-dd}, current Start1Id={planRegistration.Start1Id}, current Stop1Id={planRegistration.Stop1Id}");
            planRegistration.UpdatedByUserId = userService.UserId;
            planRegistration.Pause1Id = model.Shift1Pause ?? 0;
            planRegistration.Pause2Id = model.Shift2Pause ?? 0;
            planRegistration.Start1Id = model.Shift1Start ?? 0;
            planRegistration.Start2Id = model.Shift2Start ?? 0;
            planRegistration.Stop1Id = model.Shift1Stop ?? 0;
            planRegistration.Stop2Id = model.Shift2Stop ?? 0;
            planRegistration.Start3Id = model.Shift3Start ?? 0;
            planRegistration.Stop3Id = model.Shift3Stop ?? 0;
            planRegistration.Pause3Id = model.Shift3Pause ?? 0;
            planRegistration.Start4Id = model.Shift4Start ?? 0;
            planRegistration.Stop4Id = model.Shift4Stop ?? 0;
            planRegistration.Pause4Id = model.Shift4Pause ?? 0;
            planRegistration.Start5Id = model.Shift5Start ?? 0;
            planRegistration.Stop5Id = model.Shift5Stop ?? 0;
            planRegistration.Pause5Id = model.Shift5Pause ?? 0;
            planRegistration.WorkerComment = model.CommentWorker;
            planRegistration.RegistrationDeviceId = registrationDevice?.Id;

            planRegistration.Start1StartedAt = string.IsNullOrEmpty(model.Start1StartedAt)
                ? null
                : DateTime.Parse(model.Start1StartedAt);
            planRegistration.Stop1StoppedAt = string.IsNullOrEmpty(model.Stop1StoppedAt)
                ? null
                : DateTime.Parse(model.Stop1StoppedAt);

            planRegistration.Start2StartedAt = string.IsNullOrEmpty(model.Start2StartedAt)
                ? null
                : DateTime.Parse(model.Start2StartedAt);
            planRegistration.Stop2StoppedAt = string.IsNullOrEmpty(model.Stop2StoppedAt)
                ? null
                : DateTime.Parse(model.Stop2StoppedAt);

            planRegistration.Start3StartedAt = string.IsNullOrEmpty(model.Start3StartedAt)
                ? null
                : DateTime.Parse(model.Start3StartedAt);
            planRegistration.Stop3StoppedAt = string.IsNullOrEmpty(model.Stop3StoppedAt)
                ? null
                : DateTime.Parse(model.Stop3StoppedAt);

            planRegistration.Start4StartedAt = string.IsNullOrEmpty(model.Start4StartedAt)
                ? null
                : DateTime.Parse(model.Start4StartedAt);
            planRegistration.Stop4StoppedAt = string.IsNullOrEmpty(model.Stop4StoppedAt)
                ? null
                : DateTime.Parse(model.Stop4StoppedAt);

            planRegistration.Start5StartedAt = string.IsNullOrEmpty(model.Start5StartedAt)
                ? null
                : DateTime.Parse(model.Start5StartedAt);
            planRegistration.Stop5StoppedAt = string.IsNullOrEmpty(model.Stop5StoppedAt)
                ? null
                : DateTime.Parse(model.Stop5StoppedAt);

            planRegistration.Pause1StartedAt = string.IsNullOrEmpty(model.Pause1StartedAt)
                ? null
                : DateTime.Parse(model.Pause1StartedAt);
            planRegistration.Pause1StoppedAt = string.IsNullOrEmpty(model.Pause1StoppedAt)
                ? null
                : DateTime.Parse(model.Pause1StoppedAt);
            planRegistration.Pause10StartedAt = string.IsNullOrEmpty(model.Pause10StartedAt)
                ? null
                : DateTime.Parse(model.Pause10StartedAt);
            planRegistration.Pause10StoppedAt = string.IsNullOrEmpty(model.Pause10StoppedAt)
                ? null
                : DateTime.Parse(model.Pause10StoppedAt);
            planRegistration.Pause11StartedAt = string.IsNullOrEmpty(model.Pause11StartedAt)
                ? null
                : DateTime.Parse(model.Pause11StartedAt);
            planRegistration.Pause11StoppedAt = string.IsNullOrEmpty(model.Pause11StoppedAt)
                ? null
                : DateTime.Parse(model.Pause11StoppedAt);
            planRegistration.Pause12StartedAt = string.IsNullOrEmpty(model.Pause12StartedAt)
                ? null
                : DateTime.Parse(model.Pause12StartedAt);
            planRegistration.Pause12StoppedAt = string.IsNullOrEmpty(model.Pause12StoppedAt)
                ? null
                : DateTime.Parse(model.Pause12StoppedAt);
            planRegistration.Pause13StartedAt = string.IsNullOrEmpty(model.Pause13StartedAt)
                ? null
                : DateTime.Parse(model.Pause13StartedAt);
            planRegistration.Pause13StoppedAt = string.IsNullOrEmpty(model.Pause13StoppedAt)
                ? null
                : DateTime.Parse(model.Pause13StoppedAt);
            planRegistration.Pause14StartedAt = string.IsNullOrEmpty(model.Pause14StartedAt)
                ? null
                : DateTime.Parse(model.Pause14StartedAt);
            planRegistration.Pause14StoppedAt = string.IsNullOrEmpty(model.Pause14StoppedAt)
                ? null
                : DateTime.Parse(model.Pause14StoppedAt);
            planRegistration.Pause15StartedAt = string.IsNullOrEmpty(model.Pause15StartedAt)
                ? null
                : DateTime.Parse(model.Pause15StartedAt);
            planRegistration.Pause15StoppedAt = string.IsNullOrEmpty(model.Pause15StoppedAt)
                ? null
                : DateTime.Parse(model.Pause15StoppedAt);
            planRegistration.Pause16StartedAt = string.IsNullOrEmpty(model.Pause16StartedAt)
                ? null
                : DateTime.Parse(model.Pause16StartedAt);
            planRegistration.Pause16StoppedAt = string.IsNullOrEmpty(model.Pause16StoppedAt)
                ? null
                : DateTime.Parse(model.Pause16StoppedAt);
            planRegistration.Pause17StartedAt = string.IsNullOrEmpty(model.Pause17StartedAt)
                ? null
                : DateTime.Parse(model.Pause17StartedAt);
            planRegistration.Pause17StoppedAt = string.IsNullOrEmpty(model.Pause17StoppedAt)
                ? null
                : DateTime.Parse(model.Pause17StoppedAt);
            planRegistration.Pause18StartedAt = string.IsNullOrEmpty(model.Pause18StartedAt)
                ? null
                : DateTime.Parse(model.Pause18StartedAt);
            planRegistration.Pause18StoppedAt = string.IsNullOrEmpty(model.Pause18StoppedAt)
                ? null
                : DateTime.Parse(model.Pause18StoppedAt);
            planRegistration.Pause19StartedAt = string.IsNullOrEmpty(model.Pause19StartedAt)
                ? null
                : DateTime.Parse(model.Pause19StartedAt);
            planRegistration.Pause19StoppedAt = string.IsNullOrEmpty(model.Pause19StoppedAt)
                ? null
                : DateTime.Parse(model.Pause19StoppedAt);
            planRegistration.Pause100StartedAt = string.IsNullOrEmpty(model.Pause100StartedAt)
                ? null
                : DateTime.Parse(model.Pause100StartedAt);
            planRegistration.Pause100StoppedAt = string.IsNullOrEmpty(model.Pause100StoppedAt)
                ? null
                : DateTime.Parse(model.Pause100StoppedAt);
            planRegistration.Pause101StartedAt = string.IsNullOrEmpty(model.Pause101StartedAt)
                ? null
                : DateTime.Parse(model.Pause101StartedAt);
            planRegistration.Pause101StoppedAt = string.IsNullOrEmpty(model.Pause101StoppedAt)
                ? null
                : DateTime.Parse(model.Pause101StoppedAt);
            planRegistration.Pause102StartedAt = string.IsNullOrEmpty(model.Pause102StartedAt)
                ? null
                : DateTime.Parse(model.Pause102StartedAt);
            planRegistration.Pause102StoppedAt = string.IsNullOrEmpty(model.Pause102StoppedAt)
                ? null
                : DateTime.Parse(model.Pause102StoppedAt);

            planRegistration.Pause2StartedAt = string.IsNullOrEmpty(model.Pause2StartedAt)
                ? null
                : DateTime.Parse(model.Pause2StartedAt);
            planRegistration.Pause2StoppedAt = string.IsNullOrEmpty(model.Pause2StoppedAt)
                ? null
                : DateTime.Parse(model.Pause2StoppedAt);
            planRegistration.Pause20StartedAt = string.IsNullOrEmpty(model.Pause20StartedAt)
                ? null
                : DateTime.Parse(model.Pause20StartedAt);
            planRegistration.Pause20StoppedAt = string.IsNullOrEmpty(model.Pause20StoppedAt)
                ? null
                : DateTime.Parse(model.Pause20StoppedAt);
            planRegistration.Pause21StartedAt = string.IsNullOrEmpty(model.Pause21StartedAt)
                ? null
                : DateTime.Parse(model.Pause21StartedAt);
            planRegistration.Pause21StoppedAt = string.IsNullOrEmpty(model.Pause21StoppedAt)
                ? null
                : DateTime.Parse(model.Pause21StoppedAt);
            planRegistration.Pause22StartedAt = string.IsNullOrEmpty(model.Pause22StartedAt)
                ? null
                : DateTime.Parse(model.Pause22StartedAt);
            planRegistration.Pause22StoppedAt = string.IsNullOrEmpty(model.Pause22StoppedAt)
                ? null
                : DateTime.Parse(model.Pause22StoppedAt);
            planRegistration.Pause23StartedAt = string.IsNullOrEmpty(model.Pause23StartedAt)
                ? null
                : DateTime.Parse(model.Pause23StartedAt);
            planRegistration.Pause23StoppedAt = string.IsNullOrEmpty(model.Pause23StoppedAt)
                ? null
                : DateTime.Parse(model.Pause23StoppedAt);
            planRegistration.Pause24StartedAt = string.IsNullOrEmpty(model.Pause24StartedAt)
                ? null
                : DateTime.Parse(model.Pause24StartedAt);
            planRegistration.Pause24StoppedAt = string.IsNullOrEmpty(model.Pause24StoppedAt)
                ? null
                : DateTime.Parse(model.Pause24StoppedAt);
            planRegistration.Pause25StartedAt = string.IsNullOrEmpty(model.Pause25StartedAt)
                ? null
                : DateTime.Parse(model.Pause25StartedAt);
            planRegistration.Pause25StoppedAt = string.IsNullOrEmpty(model.Pause25StoppedAt)
                ? null
                : DateTime.Parse(model.Pause25StoppedAt);
            planRegistration.Pause26StartedAt = string.IsNullOrEmpty(model.Pause26StartedAt)
                ? null
                : DateTime.Parse(model.Pause26StartedAt);
            planRegistration.Pause26StoppedAt = string.IsNullOrEmpty(model.Pause26StoppedAt)
                ? null
                : DateTime.Parse(model.Pause26StoppedAt);
            planRegistration.Pause27StartedAt = string.IsNullOrEmpty(model.Pause27StartedAt)
                ? null
                : DateTime.Parse(model.Pause27StartedAt);
            planRegistration.Pause27StoppedAt = string.IsNullOrEmpty(model.Pause27StoppedAt)
                ? null
                : DateTime.Parse(model.Pause27StoppedAt);
            planRegistration.Pause28StartedAt = string.IsNullOrEmpty(model.Pause28StartedAt)
                ? null
                : DateTime.Parse(model.Pause28StartedAt);
            planRegistration.Pause28StoppedAt = string.IsNullOrEmpty(model.Pause28StoppedAt)
                ? null
                : DateTime.Parse(model.Pause28StoppedAt);
            planRegistration.Pause29StartedAt = string.IsNullOrEmpty(model.Pause29StartedAt)
                ? null
                : DateTime.Parse(model.Pause29StartedAt);
            planRegistration.Pause29StoppedAt = string.IsNullOrEmpty(model.Pause29StoppedAt)
                ? null
                : DateTime.Parse(model.Pause29StoppedAt);
            planRegistration.Pause200StartedAt = string.IsNullOrEmpty(model.Pause200StartedAt)
                ? null
                : DateTime.Parse(model.Pause200StartedAt);
            planRegistration.Pause200StoppedAt = string.IsNullOrEmpty(model.Pause200StoppedAt)
                ? null
                : DateTime.Parse(model.Pause200StoppedAt);
            planRegistration.Pause201StartedAt = string.IsNullOrEmpty(model.Pause201StartedAt)
                ? null
                : DateTime.Parse(model.Pause201StartedAt);
            planRegistration.Pause201StoppedAt = string.IsNullOrEmpty(model.Pause201StoppedAt)
                ? null
                : DateTime.Parse(model.Pause201StoppedAt);
            planRegistration.Pause202StartedAt = string.IsNullOrEmpty(model.Pause202StartedAt)
                ? null
                : DateTime.Parse(model.Pause202StartedAt);
            planRegistration.Pause202StoppedAt = string.IsNullOrEmpty(model.Pause202StoppedAt)
                ? null
                : DateTime.Parse(model.Pause202StoppedAt);

            planRegistration.Shift1PauseNumber = model.Shift1PauseNumber;
            planRegistration.Shift2PauseNumber = model.Shift2PauseNumber;


            var assignedSite = await dbContext.AssignedSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(x => x.SiteId == sdkSiteId!.Value);

            planRegistration = PlanRegistrationHelper.CalculatePauseAutoBreakCalculationActive(assignedSite, planRegistration);

            // Self-heal a corrupt incoming pauseNId from the truthful pause
            // timestamps before the inline netto math (5-min sites, flag on).
            SelfHealCorruptPauseIds(planRegistration, assignedSite);

            // Write-time mode marker: this save carries Start/Stop registrations,
            // so record the input mode (UseOneMinuteIntervals) in force at THIS
            // write. Display/calc renders the row per this marker forever; a null
            // site leaves the marker unchanged (mode unknown → resolved via the
            // AssignedSiteVersions timeline fallback).
            if (assignedSite != null)
            {
                planRegistration.RegisteredUnderOneMinuteIntervals = assignedSite.UseOneMinuteIntervals;
            }

            double nettoMinutes = FlexChain.ComputeNettoMinutesFlagOff(planRegistration);

            double hours = nettoMinutes / 60;
            var preTimePlanning =
                await dbContext.PlanRegistrations.AsNoTracking()
                    .Where(x => x.Date < planRegistration.Date && x.SdkSitId == sdkSiteId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .OrderByDescending(x => x.Date).FirstOrDefaultAsync();

            // Phase 2: when UseOneMinuteIntervals is on, recompute NettoHours
            // from DateTime deltas (precise to the second) and write
            // *InSeconds columns as the source of truth; back-derive the
            // legacy double hour fields.
            if (assignedSite != null && assignedSite.UseOneMinuteIntervals)
            {
                // Single-row save, not a loop, so resolving the predecessor here
                // is not an N+1 — and costs nothing once its marker or the site's
                // effective date can answer.
                FlexChain.ApplyNettoFlexChainSecondPrecision(
                    planRegistration, preTimePlanning,
                    await OneMinuteModeTimeline.ResolveRowModeOrNullAsync(
                        dbContext, assignedSite, preTimePlanning));
            }
            else
            {
                ApplyPunchClockFlexChainDecimal(planRegistration, preTimePlanning, hours);
            }

            Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK UPDATE: Before planRegistration.Update(dbContext) -- Id={planRegistration.Id}, SdkSitId={planRegistration.SdkSitId}, Date={planRegistration.Date:yyyy-MM-dd}, Start1Id={planRegistration.Start1Id}, Stop1Id={planRegistration.Stop1Id}, Pause1Id={planRegistration.Pause1Id}, Start1StartedAt={planRegistration.Start1StartedAt}, Stop1StoppedAt={planRegistration.Stop1StoppedAt}, NettoHours={planRegistration.NettoHours}");
            await planRegistration.Update(dbContext).ConfigureAwait(false);
            Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK UPDATE: After planRegistration.Update -- Id={planRegistration.Id}, WorkflowState={planRegistration.WorkflowState}");
        }

        Console.WriteLine($"[DEBUG-GRPC-UPDATE] KIOSK mode: returning OperationResult(true)");
        return new OperationResult(true);
    }

    public async Task<OperationDataResult<Stream>> GenerateExcelDashboard(TimePlanningWorkingHoursRequestModel model)
    {
        try
        {
            var core = await coreHelper.GetCore();
            var sdkContext = core.DbContextHelper.GetDbContext();

            // Scope to the caller, from the same code the planning board, the
            // export dialog's worker count and the all-workers export use.
            // SiteId arrives straight from the query string, so without this any
            // signed-in user could export any worker's hours by guessing an id.
            //
            // Before the lookups below, not after: those throw into the catch
            // for an id that names no site, and that second, distinguishable
            // 400 body would tell the guesser which ids are real. Refusing here
            // gives the unknown id and the out-of-scope id one answer.
            var accessError = await ResolveSiteAccessErrorAsync(model.SiteId, sdkContext);
            if (accessError != null)
            {
                // Refuse outright rather than narrow: an empty or substituted
                // workbook would read as a successful export of the worker that
                // was asked for.
                return new OperationDataResult<Stream>(false,
                    localizationService.GetString(accessError));
            }

            var site = await sdkContext.Sites.FirstAsync(x => x.MicrotingUid == model.SiteId);
            var siteWorker = await sdkContext.SiteWorkers.FirstAsync(x => x.SiteId == site.Id);
            var worker = await sdkContext.Workers.FirstAsync(x => x.Id == siteWorker!.WorkerId);
            // Tag names for this site (sorted, comma-joined) — one lookup per export.
            var tagNamesBySiteUid = await GetSiteTagNames(sdkContext, [(int)site.MicrotingUid!]);
            var siteTagNames = tagNamesBySiteUid.GetValueOrDefault((int)site.MicrotingUid!, string.Empty);
            var language = await userService.GetCurrentUserLanguage();
            var assignedSite = await dbContext.AssignedSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstAsync(x => x.SiteId == site!.MicrotingUid);

            var isThirdShiftEnabled = assignedSite.ThirdShiftActive;

            var isFourthShiftEnabled = assignedSite.FourthShiftActive;

            var isFifthShiftEnabled = assignedSite.FifthShiftActive;

            // Stage 3 tick-exact parity: per-row mode-at-registration so day
            // cells render tick rows from ids and one-minute rows from stamps.
            var oneMinuteTimeline = await OneMinuteModeTimeline.BuildAsync(dbContext, assignedSite);

            // Load PayRuleSet with day rules + tiers AND day type rules + time bands
            var payRuleSet = await LoadPayRuleSetWithRulesAsync(assignedSite.PayRuleSetId);

            Thread.CurrentThread.CurrentUICulture = new CultureInfo(language.LanguageCode);
            var culture = new CultureInfo(language.LanguageCode);
            Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "results"));

            // The suffix must be unique: the timestamp only has second precision, so two
            // exports started within the same second would target the same file — and the
            // first one's returned stream still holds it open, failing the second.
            var timeStamp = $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}";
            var filePath = Path.Combine(Path.GetTempPath(), "results", $"{timeStamp}_.xlsx");

            // Fetch data early so we can pre-compute pay lines for header
            // discovery. Unscoped: the gate at the top of this method has
            // already cleared this SiteId for this caller.
            var content = await IndexUnscoped(model);
            if (!content.Success) return new OperationDataResult<Stream>(false, content.Message);

            // remove the first entry from the content.Model
            var timePlannings = content.Model.Skip(1).ToList();

            // Pre-compute pay lines for each day and collect unique pay codes.
            // Seed from the codes DECLARED by the site's pay-rule-set so the columns exist
            // even when the selected period contains no registered time at all
            // (GetDeclaredPayCodes returns an empty list when payRuleSet is null).
            var payLinesByDate = new Dictionary<DateTime, List<PlanRegistrationPayLine>>();
            var allPayCodes = GetDeclaredPayCodes(payRuleSet);

            if (payRuleSet != null)
            {
                foreach (var planning in timePlannings)
                {
                    var nettoHours = planning.NettoHoursOverrideActive
                        ? planning.NettoHoursOverride
                        : planning.NettoHours;
                    var totalSeconds = (int)(nettoHours * 3600);

                    var payLines = CalculatePayLinesForDay(
                        planning.Id ?? 0,
                        planning.Date,
                        planning,
                        totalSeconds,
                        payRuleSet);

                    payLinesByDate[planning.Date] = payLines;

                    // Defensive fallback: union in any code produced outside the declaration.
                    foreach (var pl in payLines)
                    {
                        if (!allPayCodes.Contains(pl.PayCode))
                        {
                            allPayCodes.Add(pl.PayCode);
                        }
                    }
                }
            }

            using (SpreadsheetDocument
                   document = SpreadsheetDocument.Create(filePath, SpreadsheetDocumentType.Workbook))
            {
                WorkbookPart workbookPart1 = document.AddWorkbookPart();
                OpenXMLHelper.GenerateWorkbookPart1Content(workbookPart1,
                    [new(Translations.DayOverview, "rId1"), new("Dashboard", "rId2")]);

                WorkbookStylesPart workbookStylesPart1 = workbookPart1.AddNewPart<WorkbookStylesPart>("rId4");
                OpenXMLHelper.GenerateWorkbookStylesPart1Content(workbookStylesPart1);

                ThemePart themePart1 = workbookPart1.AddNewPart<ThemePart>("rId3");
                OpenXMLHelper.GenerateThemePart1Content(themePart1);

                // Dagsoversigt (Day overview) — first tab
                WorksheetPart dayOverviewWorksheetPart = workbookPart1.AddNewPart<WorksheetPart>("rId1");
                var dayOverviewRows = timePlannings.Select(p => new DayOverviewRow
                {
                    EmployeeNo = worker.EmployeeNo ?? string.Empty,
                    WorkerName = site.Name,
                    Tags = siteTagNames,
                    Date = p.Date,
                    Planning = p,
                    // Per-row mode at registration: write-time marker first,
                    // AssignedSiteVersions timeline fallback for legacy rows
                    // (tick rows keep tick cells even after the site flips).
                    UseOneMinuteIntervals = p.RegisteredUnderOneMinuteIntervals
                                            ?? oneMinuteTimeline.WasOneMinuteAt(p.Date)
                }).ToList();
                BuildDayOverviewWorksheet(dayOverviewWorksheetPart, dayOverviewRows, culture);

                WorksheetPart worksheetPart1 = workbookPart1.AddNewPart<WorksheetPart>("rId2");

                var headers = new[]
                {
                    Translations.Employee_no,
                    Translations.Worker,
                    Translations.Tags,
                    Translations.DayOfWeek,
                    Translations.Date,
                    Translations.Week_number,
                    Translations.PlanText,
                    Translations.PlanHours,
                    Translations.Shift_1__start,
                    Translations.Shift_1__end,
                    Translations.Shift_1__pause,
                    Translations.Shift_2__start,
                    Translations.Shift_2__end,
                    Translations.Shift_2__pause
                };

                if (isThirdShiftEnabled)
                {
                    headers = headers.Concat(new[]
                    {
                        Translations.Shift_3__start,
                        Translations.Shift_3__end,
                        Translations.Shift_3__pause
                    }).ToArray();
                }

                if (isFourthShiftEnabled)
                {
                    headers = headers.Concat(new[]
                    {
                        Translations.Shift_4__start,
                        Translations.Shift_4__end,
                        Translations.Shift_4__pause
                    }).ToArray();
                }

                if (isFifthShiftEnabled)
                {
                    headers = headers.Concat(new[]
                    {
                        Translations.Shift_5__start,
                        Translations.Shift_5__end,
                        Translations.Shift_5__pause
                    }).ToArray();
                }

                headers = headers.Concat(new[]
                {
                    Translations.NettoHours,
                    Translations.Flex,
                    Translations.SumFlexStart,
                    Translations.PaidOutFlex,
                    Translations.Message,
                    Translations.Comments,
                    Translations.Comment_office
                }).ToArray();

                List<string> headerStrings = new List<string>();
                foreach (var header in headers)
                {
                    headerStrings.Add(localizationService.GetString(header));
                }

                // Add pay code columns as dynamic headers
                foreach (var payCode in allPayCodes)
                {
                    headerStrings.Add(payCode);
                }

                Worksheet worksheet1 = new Worksheet()
                    { MCAttributes = new MarkupCompatibilityAttributes() { Ignorable = "x14ac xr xr2 xr3" } };
                worksheet1.AddNamespaceDeclaration("r",
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                worksheet1.AddNamespaceDeclaration("mc", "http://schemas.openxmlformats.org/markup-compatibility/2006");
                worksheet1.AddNamespaceDeclaration("x14ac",
                    "http://schemas.microsoft.com/office/spreadsheetml/2009/9/ac");
                worksheet1.AddNamespaceDeclaration("xr",
                    "http://schemas.microsoft.com/office/spreadsheetml/2014/revision");
                worksheet1.AddNamespaceDeclaration("xr2",
                    "http://schemas.microsoft.com/office/spreadsheetml/2015/revision2");
                worksheet1.AddNamespaceDeclaration("xr3",
                    "http://schemas.microsoft.com/office/spreadsheetml/2016/revision3");
                worksheet1.SetAttribute(new OpenXmlAttribute("xr", "uid",
                    "http://schemas.microsoft.com/office/spreadsheetml/2014/revision",
                    "{00000000-0001-0000-0000-000000000000}"));

                SheetFormatProperties sheetFormatProperties1 = new SheetFormatProperties()
                    { DefaultRowHeight = 15D, DyDescent = 0.25D };

                SheetData sheetData1 = new SheetData();

                Row row1 = new Row()
                {
                    RowIndex = (UInt32Value)1U, Spans = new ListValue<StringValue>() { InnerText = "1:19" },
                    DyDescent = 0.25D
                };

                foreach (var header in headerStrings)
                {
                    var cell = new Cell()
                    {
                        CellValue = new CellValue(header),
                        DataType = CellValues.String,
                        StyleIndex = (UInt32Value)1U
                    };
                    row1.Append(cell);
                }

                sheetData1.Append(row1);

                var plr = new PlanRegistration();

                // Running totals for the totals row
                double totalPlanHours = 0;
                double totalNettoHours = 0;
                double totalFlexHours = 0;
                double totalPaidOutFlex = 0;
                var totalsByPayCode = allPayCodes.ToDictionary(p => p, p => 0.0);

                // Fill data
                int rowIndex = 2;
                foreach (var planning in timePlannings)
                {
                    var dataRow = new Row() { RowIndex = (uint)rowIndex };
                    FillDataRow(dataRow, worker, site, siteTagNames, culture, planning, plr, language, isThirdShiftEnabled, isFourthShiftEnabled, isFifthShiftEnabled, planning.RegisteredUnderOneMinuteIntervals ?? oneMinuteTimeline.WasOneMinuteAt(planning.Date));

                    // Append pay code values for this day
                    var dayPayLines = payLinesByDate.ContainsKey(planning.Date)
                        ? payLinesByDate[planning.Date]
                        : new List<PlanRegistrationPayLine>();

                    if (allPayCodes.Count > 0)
                    {
                        foreach (var payCode in allPayCodes)
                        {
                            var payLine = dayPayLines.FirstOrDefault(pl => pl.PayCode == payCode);
                            dataRow.Append(CreateHoursCell(payLine?.Hours ?? 0));
                        }
                    }

                    sheetData1.Append(dataRow);
                    rowIndex++;

                    // Accumulate totals
                    totalPlanHours += planning.PlanHours;
                    totalNettoHours += planning.NettoHoursOverrideActive
                        ? planning.NettoHoursOverride
                        : planning.NettoHours;
                    totalFlexHours += planning.FlexHours;
                    if (!string.IsNullOrEmpty(planning.PaidOutFlex)
                        && double.TryParse(planning.PaidOutFlex.Replace(",", "."),
                            NumberStyles.Any, CultureInfo.InvariantCulture, out var paidOut))
                    {
                        totalPaidOutFlex += paidOut;
                    }
                    foreach (var pl in dayPayLines)
                    {
                        if (totalsByPayCode.ContainsKey(pl.PayCode))
                        {
                            totalsByPayCode[pl.PayCode] += pl.Hours;
                        }
                    }
                }

                // Append totals row
                var totalsRow = new Row { RowIndex = (uint)rowIndex };
                totalsRow.Append(CreateCell((Resources.Translations.ResourceManager.GetString("PayRuleSetTotalRow") ?? "Total"))); // EmployeeNo column → "Total" label
                totalsRow.Append(CreateCell(string.Empty)); // Worker
                totalsRow.Append(CreateCell(string.Empty)); // Tags
                totalsRow.Append(CreateCell(string.Empty)); // DayOfWeek
                totalsRow.Append(CreateCell(string.Empty)); // Date
                totalsRow.Append(CreateCell(string.Empty)); // Week
                totalsRow.Append(CreateCell(string.Empty)); // PlanText
                totalsRow.Append(CreateHoursCell(totalPlanHours)); // PlanHours
                totalsRow.Append(CreateCell(string.Empty)); // Shift1 Start
                totalsRow.Append(CreateCell(string.Empty)); // Shift1 Stop
                totalsRow.Append(CreateCell(string.Empty)); // Shift1 Pause
                totalsRow.Append(CreateCell(string.Empty)); // Shift2 Start
                totalsRow.Append(CreateCell(string.Empty)); // Shift2 Stop
                totalsRow.Append(CreateCell(string.Empty)); // Shift2 Pause
                if (isThirdShiftEnabled)
                {
                    totalsRow.Append(CreateCell(string.Empty)); // Shift3 Start
                    totalsRow.Append(CreateCell(string.Empty)); // Shift3 Stop
                    totalsRow.Append(CreateCell(string.Empty)); // Shift3 Pause
                }
                if (isFourthShiftEnabled)
                {
                    totalsRow.Append(CreateCell(string.Empty)); // Shift4 Start
                    totalsRow.Append(CreateCell(string.Empty)); // Shift4 Stop
                    totalsRow.Append(CreateCell(string.Empty)); // Shift4 Pause
                }
                if (isFifthShiftEnabled)
                {
                    totalsRow.Append(CreateCell(string.Empty)); // Shift5 Start
                    totalsRow.Append(CreateCell(string.Empty)); // Shift5 Stop
                    totalsRow.Append(CreateCell(string.Empty)); // Shift5 Pause
                }
                totalsRow.Append(CreateHoursCell(totalNettoHours)); // NettoHours
                totalsRow.Append(CreateHoursCell(totalFlexHours)); // FlexHours
                totalsRow.Append(CreateCell(string.Empty)); // SumFlexEnd (running balance, not summable)
                totalsRow.Append(CreateHoursCell(totalPaidOutFlex)); // PaidOutFlex
                totalsRow.Append(CreateCell(string.Empty)); // Message
                totalsRow.Append(CreateCell(string.Empty)); // CommentWorker
                totalsRow.Append(CreateCell(string.Empty)); // CommentOffice
                foreach (var payCode in allPayCodes)
                {
                    totalsRow.Append(CreateHoursCell(totalsByPayCode[payCode]));
                }
                sheetData1.Append(totalsRow);
                rowIndex++;

                var columnLetter = GetColumnLetter(headerStrings.Count);
                AutoFilter autoFilter1 = new AutoFilter() { Reference = $"A1:{columnLetter}{rowIndex}" };
                autoFilter1.SetAttribute(new OpenXmlAttribute("xr", "uid",
                    "http://schemas.microsoft.com/office/spreadsheetml/2014/revision",
                    "{00000000-0001-0000-0000-000000000000}"));
                PageMargins pageMargins1 = new PageMargins()
                    { Left = 0.7D, Right = 0.7D, Top = 0.75D, Bottom = 0.75D, Header = 0.3D, Footer = 0.3D };

                worksheet1.Append(sheetFormatProperties1);
                worksheet1.Append(sheetData1);
                worksheet1.Append(autoFilter1);
                worksheet1.Append(pageMargins1);

                worksheetPart1.Worksheet = worksheet1;

            }

            ValidateExcel(filePath);

            // Return the Excel file as a Stream
            return new OperationDataResult<Stream>(true, File.Open(filePath, FileMode.Open));
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
            return new OperationDataResult<Stream>(false,
                localizationService.GetString("ErrorWhileCreatingExcelFile"));
        }
    }

    /// <summary>
    /// Resolves the tag names of the given sites (identified by their SDK
    /// <c>MicrotingUid</c> — the id every export code path already holds).
    /// One query over the SDK's <c>SiteTags</c> join table (non-removed rows
    /// only, matching the planning-filter idiom) joined with <c>Tags</c> for
    /// the names. Result: MicrotingUid → tag names sorted alphabetically
    /// (ordinal, case-insensitive) and joined with ", ". Untagged sites are
    /// absent from the dictionary.
    /// </summary>
    internal static async Task<Dictionary<int, string>> GetSiteTagNames(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext, IEnumerable<int> siteMicrotingUids)
    {
        var uids = siteMicrotingUids.ToList();
        var pairs = await sdkDbContext.SiteTags
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.Site.MicrotingUid != null && uids.Contains(x.Site.MicrotingUid.Value))
            .Select(x => new { Uid = x.Site.MicrotingUid.Value, x.Tag.Name })
            .ToListAsync();

        return pairs
            .GroupBy(x => x.Uid)
            .ToDictionary(
                g => g.Key,
                g => string.Join(", ", g.Select(t => t.Name)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)));
    }

    private void FillDataRow(Row dataRow, Worker worker, Microting.eForm.Infrastructure.Data.Entities.Site site, string siteTags, CultureInfo culture,
        TimePlanningWorkingHoursModel planning, PlanRegistration plr, Language language, bool isThirdShiftEnabled, bool isFourthShiftEnabled, bool isFifthShiftEnabled, bool useOneMinuteIntervals = false)
    {
        try {
            dataRow.Append(CreateCell(worker.EmployeeNo ?? string.Empty));
            dataRow.Append(CreateCell(site.Name));
            dataRow.Append(CreateCell(siteTags));
            dataRow.Append(CreateCell(planning.Date.ToString("dddd", culture)));
            dataRow.Append(CreateDateCell(planning.Date));
            dataRow.Append(CreateWeekNumberCell(planning.Date));
            dataRow.Append(CreateCell(planning.PlanText));
            dataRow.Append(CreateHoursCell(planning.PlanHours));
            // Phase 4: when UseOneMinuteIntervals is on, format actual stamps (start/stop)
            // from the precise DateTime stamps with second precision. Pause columns
            // render the canonical per-shift pause total (Shift{N}PauseMinutes).
            dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift1Start, planning.Start1StartedAt, useOneMinuteIntervals)));
            dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift1Stop, planning.Stop1StoppedAt, useOneMinuteIntervals)));
            dataRow.Append(CreateCell(FormatPauseMinutesAsTime(planning.Shift1PauseMinutes, planning.Shift1Pause, planning.Pause1OverrideMinutes)));
            dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift2Start, planning.Start2StartedAt, useOneMinuteIntervals)));
            dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift2Stop, planning.Stop2StoppedAt, useOneMinuteIntervals)));
            dataRow.Append(CreateCell(FormatPauseMinutesAsTime(planning.Shift2PauseMinutes, planning.Shift2Pause, planning.Pause2OverrideMinutes)));
            if (isThirdShiftEnabled)
            {
                dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift3Start, planning.Start3StartedAt, useOneMinuteIntervals)));
                dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift3Stop, planning.Stop3StoppedAt, useOneMinuteIntervals)));
                dataRow.Append(CreateCell(FormatPauseMinutesAsTime(planning.Shift3PauseMinutes, planning.Shift3Pause, planning.Pause3OverrideMinutes)));
            }
            if (isFourthShiftEnabled)
            {
                dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift4Start, planning.Start4StartedAt, useOneMinuteIntervals)));
                dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift4Stop, planning.Stop4StoppedAt, useOneMinuteIntervals)));
                dataRow.Append(CreateCell(FormatPauseMinutesAsTime(planning.Shift4PauseMinutes, planning.Shift4Pause, planning.Pause4OverrideMinutes)));
            }
            if (isFifthShiftEnabled)
            {
                dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift5Start, planning.Start5StartedAt, useOneMinuteIntervals)));
                dataRow.Append(CreateCell(GetShiftTime(plr, planning.Shift5Stop, planning.Stop5StoppedAt, useOneMinuteIntervals)));
                dataRow.Append(CreateCell(FormatPauseMinutesAsTime(planning.Shift5PauseMinutes, planning.Shift5Pause, planning.Pause5OverrideMinutes)));
            }
            dataRow.Append(CreateHoursCell(planning.NettoHoursOverrideActive ? planning.NettoHoursOverride : planning.NettoHours));
            dataRow.Append(CreateHoursCell(planning.FlexHours));
            dataRow.Append(CreateHoursCell(planning.SumFlexEnd));
            dataRow.Append(CreateHoursCell(string.IsNullOrEmpty(planning.PaidOutFlex)
                ? 0
                : double.Parse(planning.PaidOutFlex.Replace(",", "."), CultureInfo.InvariantCulture)));
            dataRow.Append(CreateCell(GetMessageText(planning.Message, language)));
            dataRow.Append(CreateCell(planning.CommentWorker?.Replace("<br>", "\n")));
            dataRow.Append(CreateCell(planning.CommentOffice?.Replace("<br>", "\n")));
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError($"Error while filling data row: {ex.Message}");
            throw;
        }
    }

    private Cell CreateCell(string? value)
    {
        return new Cell()
        {
            CellValue = new CellValue(value ?? string.Empty),
            DataType = CellValues.String // Explicitly setting the data type to string
        };
    }

    private Cell CreateNumericCell(double value)
    {
        return new Cell()
        {
            CellValue = new CellValue(value.ToString(CultureInfo.InvariantCulture)),
            DataType = CellValues.Number
        };
    }

    /// <summary>
    /// An hours or flex value: shown with two decimals (StyleIndex 4, built-in
    /// format 2 "0.00" in OpenXMLHelper's stylesheet) while the cell keeps the
    /// full-precision value, so sums and formulas in Excel stay exact (#1212,
    /// #1739). Counts use <see cref="CreateNumericCell"/> and stay integers.
    /// </summary>
    private Cell CreateHoursCell(double value)
    {
        var cell = CreateNumericCell(value);
        cell.StyleIndex = (UInt32Value)4U;
        return cell;
    }

    private Cell CreateDateCell(DateTime dateValue)
    {
        return new Cell()
        {
            CellValue = new CellValue(dateValue.ToOADate()
                .ToString(CultureInfo.InvariantCulture)), // Excel stores dates as OLE Automation date values
            DataType = CellValues.Number, // Excel treats dates as numbers
            StyleIndex = 2 // Assuming StyleIndex 2 corresponds to the date format in the stylesheet
        };
    }

    private Cell CreateWeekNumberCell(DateTime dateValue)
    {
        var culture = CultureInfo.CurrentCulture;
        var weekNumber = culture.Calendar.GetWeekOfYear(dateValue, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
        return new Cell()
        {
            CellValue = new CellValue(weekNumber.ToString()),
            DataType = CellValues.Number
        };
    }


    /// <summary>
    /// A shift pause cell is blank only when the shift has no pause at all: the
    /// canonical all-slots total is zero AND the legacy single-slot Pause{N}Id is
    /// absent (id &lt;= 0) AND the office set no Pause{N}OverrideMinutes. A
    /// present-but-zero pause (legacy id 1 -&gt; 0 min, or an explicit override of 0)
    /// still renders, preserving the "00:00"/0.0 output; a real/multi pause
    /// (minutes &gt; 0) always renders regardless of the legacy id.
    /// </summary>
    private static bool IsShiftPauseBlank(int minutes, int? legacyPauseId, int? overrideMinutes)
    {
        return minutes == 0 && (legacyPauseId ?? 0) <= 0 && !overrideMinutes.HasValue;
    }

    /// <summary>
    /// Formats a total pause duration in minutes as <c>HH:mm</c> (the Dashboard
    /// sheet's pause-cell format). Source is the canonical all-slots pause total
    /// (<c>Shift{N}PauseMinutes</c>); the legacy single-slot Pause{N}Id is used
    /// only to decide blank-vs-present-zero (see <see cref="IsShiftPauseBlank"/>).
    /// </summary>
    internal static string FormatPauseMinutesAsTime(int minutes, int? legacyPauseId, int? overrideMinutes)
    {
        if (IsShiftPauseBlank(minutes, legacyPauseId, overrideMinutes))
        {
            return "";
        }
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    /// <summary>
    /// The day-fraction (minutes / 1440) of a total pause duration for the
    /// Dagsoversigt tab, mirroring <see cref="GetShiftTimeFraction"/>'s output.
    /// The legacy single-slot Pause{N}Id only decides blank-vs-present-zero.
    /// </summary>
    internal static double? PauseMinutesAsDayFraction(int minutes, int? legacyPauseId, int? overrideMinutes)
    {
        if (IsShiftPauseBlank(minutes, legacyPauseId, overrideMinutes))
        {
            return null;
        }
        return minutes / 1440.0;
    }

    internal string GetShiftTime(PlanRegistration plr, int? shift)
    {
        if (shift is null or <= 0)
        {
            return "";
        }
        // A shift slot id encodes a 5-minute time-of-day: slot s -> (s-1)*5 minutes.
        // Computed arithmetically instead of indexing the fixed 288-entry plr.Options,
        // so cross-midnight / out-of-range slot ids (>= 290) don't overflow:
        // 288 -> 23:55, 289 -> 24:00, 290 -> 24:05, 313 -> 26:00 (don't-wrap convention).
        var minutes = (shift.Value - 1) * 5;
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    /// <summary>
    /// Phase 4 second-precision overload: when <paramref name="useOneMinuteIntervals"/>
    /// is on AND a precise <paramref name="actualStamp"/> is available, format the
    /// stamp as <c>HH:mm</c> directly (sourcing the value from
    /// <c>PlanRegistration.Start1StartedAt</c> / <c>Stop1StoppedAt</c> / etc.
    /// instead of the legacy 5-minute <c>plr.Options</c> lookup). For every
    /// other case (flag off OR no actual stamp) this delegates to the existing
    /// 2-arg method so the byte-identical 5-minute path is preserved.
    /// The flag controls input granularity, not display precision — frontend
    /// convention (<c>time-planning.model.ts</c>) is always <c>HH:mm</c>.
    /// </summary>
    internal string GetShiftTime(PlanRegistration plr, int? shift, DateTime? actualStamp, bool useOneMinuteIntervals)
    {
        if (useOneMinuteIntervals && actualStamp.HasValue)
        {
            return actualStamp.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        return GetShiftTime(plr, shift);
    }

    private string GetMessageText(int? messageId, Language language)
    {
        if (messageId == null) return string.Empty;

        var message = dbContext.Messages.SingleOrDefault(x => x.Id == messageId);
        return message == null
            ? string.Empty
            : language.LanguageCode switch
            {
                "da" => message.DaName,
                "de" => message.DeName,
                _ => message.EnName
            };
    }

    private void ValidateExcel(string fileName)
    {
        try
        {
            var validator = new OpenXmlValidator();
            int count = 0;
            StringBuilder sb = new StringBuilder();
            var doc = SpreadsheetDocument.Open(fileName, true);
            foreach (ValidationErrorInfo error in validator.Validate(doc))
            {

                count++;
                sb.Append(("Error Count : " + count) + "\r\n");
                sb.Append(("Description : " + error.Description) + "\r\n");
                sb.Append(("Path: " + error.Path?.XPath) + "\r\n");
                sb.Append(("Part: " + error.Part?.Uri) + "\r\n");
                sb.Append("\r\n-------------------------------------------------\r\n");
            }

            doc.Dispose();
            if (count <= 0) return;
            sb.Append(("Total Errors in file: " + count));
            throw new Exception(sb.ToString());
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
        }
    }

    public async Task<OperationDataResult<Stream>> GenerateExcelDashboard(
        TimePlanningWorkingHoursReportForAllWorkersRequestModel model)
    {
        try
        {
            var siteIds = await dbContext.AssignedSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Resigned == false)
                .Select(x => x.SiteId)
                .Distinct()
                .ToListAsync();

            var isThirdShiftEnabled = dbContext.AssignedSites
                .Any(x => x.ThirdShiftActive && x.WorkflowState != Constants.WorkflowStates.Removed);

            var isFourthShiftEnabled = dbContext.AssignedSites
                .Any(x => x.FourthShiftActive && x.WorkflowState != Constants.WorkflowStates.Removed);

            var isFifthShiftEnabled = dbContext.AssignedSites
                .Any(x => x.FifthShiftActive && x.WorkflowState != Constants.WorkflowStates.Removed);

            var core = await coreHelper.GetCore();
            var sdkContext = core.DbContextHelper.GetDbContext();

            // Scope to the caller, from the same code the planning board and the
            // export dialog's worker count use. Without this a manager saw "3
            // workers" in the dialog and downloaded the whole organisation —
            // and any non-admin could export every worker in the system.
            var scope = await ResolveScopeAsync(sdkContext);
            if (scope.ErrorKey != null)
            {
                return new OperationDataResult<Stream>(false,
                    localizationService.GetString(scope.ErrorKey));
            }
            // Narrowing the ids (rather than rebuilding them from the scoped
            // AssignedSites) keeps an admin's workbook byte-identical: every id
            // the query above produced is in an admin's scope, and Narrow
            // preserves order, so the sheets stay in the order they were.
            siteIds = scope.Narrow(siteIds);

            // Etiketter filter, applied before any per-site work: an empty
            // selection means "no filter", so an export started from an
            // unfiltered grid still covers every worker.
            if (model.TagIds is { Count: > 0 })
            {
                // Stricter than the planning grid's filter this is modelled on
                // (TimePlanningPlanningService.Index), which checks only the
                // SiteTag row: a soft-deleted Tag whose SiteTag survives must
                // not pull a site in here, because the dialog's worker count
                // comes from GetSiteTags, which excludes it. The count is only
                // worth showing if it predicts what the export contains.
                var sdkSitesWithAnyOfTags = await sdkContext.SiteTags
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.Tag.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.TagId != null && model.TagIds.Contains(x.TagId.Value))
                    .Where(x => x.Site.MicrotingUid != null)
                    .Select(x => x.Site.MicrotingUid!.Value)
                    .Distinct()
                    .ToListAsync();

                siteIds = siteIds
                    .Where(sdkSitesWithAnyOfTags.Contains)
                    .ToList();
            }

            // Tag names per site (sorted, comma-joined), keyed by MicrotingUid —
            // one lookup per export, shared by all sheet writers below.
            var tagNamesBySiteUid = await GetSiteTagNames(sdkContext, siteIds);
            Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "results"));
            // Unique suffix for the same reason as the single-worker export above: a
            // second-precision timestamp alone collides when two exports start together.
            var timeStamp = $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}";
            var resultDocument = Path.Combine(Path.GetTempPath(), "results", $"{timeStamp}_.xlsx");

            // Set CurrentUICulture so Translations.X resolves in the user's language for all
            // downstream header/lookup calls (matches the single-worker export at line ~2375).
            var language = await userService.GetCurrentUserLanguage();
            Thread.CurrentThread.CurrentUICulture = new CultureInfo(language.LanguageCode);
            var culture = new CultureInfo(language.LanguageCode);

            // Pre-pass: for every site, load PayRuleSet, fetch working hours, compute pay lines per day,
            // and collect the global union of pay codes used across all sites in this report.
            // Cached so the per-site sheet writing and Total sheet writing both consume the same data.
            var perSiteCache = new Dictionary<int, AllWorkersSiteCache>();
            var allPayCodes = new List<string>();
            for (int i = 0; i < siteIds.Count; i++)
            {
                var siteForCache = await sdkContext.Sites.SingleOrDefaultAsync(x =>
                    x.MicrotingUid == siteIds[i] && x.WorkflowState != Constants.WorkflowStates.Removed);
                if (siteForCache == null) continue;

                var assignedSiteForCache = await dbContext.AssignedSites
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync(x => x.SiteId == siteForCache.MicrotingUid);
                if (assignedSiteForCache == null) continue;

                var payRuleSetForCache = await LoadPayRuleSetWithRulesAsync(assignedSiteForCache.PayRuleSetId);

                // Union this site's DECLARED codes into the global list so the Total sheet
                // carries every declared column even for a period with no registered time.
                // (GetDeclaredPayCodes returns an empty list when the site has no rule-set.)
                foreach (var declaredPayCode in GetDeclaredPayCodes(payRuleSetForCache))
                {
                    if (!allPayCodes.Contains(declaredPayCode))
                    {
                        allPayCodes.Add(declaredPayCode);
                    }
                }

                // Unscoped: siteIds was narrowed to the caller's scope above, and
                // re-resolving that same scope once per site would be N round
                // trips for an answer that cannot change between them.
                var dataResult = await IndexUnscoped(new TimePlanningWorkingHoursRequestModel
                {
                    DateFrom = model.DateFrom,
                    DateTo = model.DateTo,
                    SiteId = (int)siteForCache.MicrotingUid!
                });
                if (!dataResult.Success) return new OperationDataResult<Stream>(false, dataResult.Message);

                var siteTimePlannings = dataResult.Model.Skip(1).ToList();

                var payLinesByDate = new Dictionary<DateTime, List<PlanRegistrationPayLine>>();
                if (payRuleSetForCache != null)
                {
                    foreach (var planning in siteTimePlannings)
                    {
                        var nettoHours = planning.NettoHoursOverrideActive
                            ? planning.NettoHoursOverride
                            : planning.NettoHours;
                        var totalSeconds = (int)(nettoHours * 3600);

                        var payLines = CalculatePayLinesForDay(
                            planning.Id ?? 0,
                            planning.Date,
                            planning,
                            totalSeconds,
                            payRuleSetForCache);

                        payLinesByDate[planning.Date] = payLines;
                        foreach (var pl in payLines)
                        {
                            if (!allPayCodes.Contains(pl.PayCode))
                            {
                                allPayCodes.Add(pl.PayCode);
                            }
                        }
                    }
                }

                perSiteCache[siteIds[i]] = new AllWorkersSiteCache
                {
                    Site = siteForCache,
                    AssignedSite = assignedSiteForCache,
                    PayRuleSet = payRuleSetForCache,
                    TimePlannings = siteTimePlannings,
                    PayLinesByDate = payLinesByDate,
                    // Stage 3 tick-exact parity: one timeline per site, shared by
                    // the per-site sheet and day-overview writers below.
                    OneMinuteTimeline =
                        await OneMinuteModeTimeline.BuildAsync(dbContext, assignedSiteForCache)
                };
            }

            using (var document =
                   SpreadsheetDocument.Create(resultDocument, SpreadsheetDocumentType.Workbook))
            {
                var siteIdCount = siteIds.Count;

                var worksheetNames = new List<KeyValuePair<string, string>>();
                worksheetNames.Add(new KeyValuePair<string, string>(Translations.DayOverview, "rId1"));
                worksheetNames.Add(new KeyValuePair<string, string>("Total", "rId2"));

                for (int i = 0; i < siteIdCount; i++)
                {
                    var site = await sdkContext.Sites.SingleOrDefaultAsync(x =>
                        x.MicrotingUid == siteIds[i] && x.WorkflowState != Constants.WorkflowStates.Removed);
                    if (site == null) continue;
                    worksheetNames.Add(
                        new KeyValuePair<string, string>($"{site.Name.Substring(0, Math.Min(31, site.Name.Length))}",
                            $"rId{i + 3}"));
                }

                WorkbookPart workbookPart1 = document.AddWorkbookPart();
                OpenXMLHelper.GenerateWorkbookPart1Content(workbookPart1, worksheetNames);

                WorkbookStylesPart workbookStylesPart1 =
                    workbookPart1.AddNewPart<WorkbookStylesPart>($"rId{siteIdCount + 4}");
                OpenXMLHelper.GenerateWorkbookStylesPart1Content(workbookStylesPart1);

                ThemePart themePart1 = workbookPart1.AddNewPart<ThemePart>($"rId{siteIdCount + 3}");
                OpenXMLHelper.GenerateThemePart1Content(themePart1);

                #region DayOverviewSheetSetup

                WorksheetPart dayOverviewWorksheetPart = workbookPart1.AddNewPart<WorksheetPart>("rId1");
                var dayOverviewRows = new List<DayOverviewRow>();
                for (int i = 0; i < siteIdCount; i++)
                {
                    var doSite = await sdkContext.Sites.FirstOrDefaultAsync(x => x.MicrotingUid == siteIds[i]);
                    if (doSite == null) continue;
                    var doSiteWorker = await sdkContext.SiteWorkers.FirstAsync(x => x.SiteId == doSite.Id);
                    var doWorker = await sdkContext.Workers.FirstAsync(x => x.Id == doSiteWorker.WorkerId);
                    perSiteCache.TryGetValue(siteIds[i], out var doCache);
                    var doPlannings = doCache?.TimePlannings ?? new List<TimePlanningWorkingHoursModel>();
                    foreach (var planning in doPlannings)
                    {
                        dayOverviewRows.Add(new DayOverviewRow
                        {
                            EmployeeNo = doWorker.EmployeeNo ?? string.Empty,
                            WorkerName = doSite.Name,
                            Tags = tagNamesBySiteUid.GetValueOrDefault(siteIds[i], string.Empty),
                            Date = planning.Date,
                            Planning = planning,
                            // Per-row mode at registration: write-time marker
                            // first, timeline fallback for legacy rows (tick rows
                            // keep tick cells even after the site flips).
                            UseOneMinuteIntervals =
                                planning.RegisteredUnderOneMinuteIntervals
                                ?? doCache?.OneMinuteTimeline?.WasOneMinuteAt(planning.Date)
                                ?? false
                        });
                    }
                }
                dayOverviewRows = dayOverviewRows
                    .OrderBy(r => r.Date)
                    .ThenBy(r => int.TryParse(r.EmployeeNo, out var n) ? n : int.MaxValue)
                    .ThenBy(r => r.EmployeeNo)
                    .ToList();
                BuildDayOverviewWorksheet(dayOverviewWorksheetPart, dayOverviewRows, culture);

                #endregion

                #region TotalSheetSetup

                WorksheetPart totalWorksheetPart1 = workbookPart1.AddNewPart<WorksheetPart>($"rId2");
                var seedMessages = new TimePlanningSeedMessages().Data;

                var totalHeaders = new[]
                {
                    Translations.From,
                    Translations.To,
                    Translations.Employee_no,
                    Translations.Worker,
                    Translations.Tags,
                    Translations.PlanHours,
                    Translations.NettoHours,
                    Translations.SumFlexStart,
                    Translations.Normal_Hours,
                    Translations.Hours_Sunday,
                    Translations.Hours_Holiday,
                    Translations.Comments,
                    Translations.Message,
                    Translations.Hours_Saturday
                };
                List<string> totalHeaderStrings = new List<string>();
                foreach (var header in totalHeaders)
                {
                    totalHeaderStrings.Add(localizationService.GetString(header));
                }
                // Append one column header per pay code discovered across all sites
                foreach (var payCode in allPayCodes)
                {
                    totalHeaderStrings.Add(payCode);
                }

                // Add a column header for each seed message
                var currentLanguage = await userService.GetCurrentUserLanguage();
                foreach (var seedMessage in seedMessages)
                {
                    var messageHeader = currentLanguage.LanguageCode switch
                    {
                        "da" => seedMessage.DaName,
                        "de" => seedMessage.DeName,
                        _ => seedMessage.EnName
                    };
                    totalHeaderStrings.Add(messageHeader);
                }

                Worksheet totalWorksheet1 = new Worksheet()
                    { MCAttributes = new MarkupCompatibilityAttributes() { Ignorable = "x14ac xr xr2 xr3" } };
                totalWorksheet1.AddNamespaceDeclaration("r",
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                totalWorksheet1.AddNamespaceDeclaration("mc",
                    "http://schemas.openxmlformats.org/markup-compatibility/2006");
                totalWorksheet1.AddNamespaceDeclaration("x14ac",
                    "http://schemas.microsoft.com/office/spreadsheetml/2009/9/ac");
                totalWorksheet1.AddNamespaceDeclaration("xr",
                    "http://schemas.microsoft.com/office/spreadsheetml/2014/revision");
                totalWorksheet1.AddNamespaceDeclaration("xr2",
                    "http://schemas.microsoft.com/office/spreadsheetml/2015/revision2");
                totalWorksheet1.AddNamespaceDeclaration("xr3",
                    "http://schemas.microsoft.com/office/spreadsheetml/2016/revision3");
                totalWorksheet1.SetAttribute(new OpenXmlAttribute("xr", "uid",
                    "http://schemas.microsoft.com/office/spreadsheetml/2014/revision",
                    "{00000000-0001-0000-0000-000000000000}"));

                SheetFormatProperties totalSheetFormatProperties1 = new SheetFormatProperties()
                    { DefaultRowHeight = 15D, DyDescent = 0.25D };

                SheetData totalSheetData1 = new SheetData();

                Row totalRow1 = new Row()
                {
                    RowIndex = (UInt32Value)1U, Spans = new ListValue<StringValue>() { InnerText = "1:19" },
                    DyDescent = 0.25D
                };

                foreach (var totalHeader in totalHeaderStrings)
                {
                    var cell = new Cell()
                    {
                        CellValue = new CellValue(totalHeader),
                        DataType = CellValues.String,
                        StyleIndex = (UInt32Value)1U
                    };
                    totalRow1.Append(cell);
                }

                totalSheetData1.Append(totalRow1);

                var totalRowIndex = 2;

                #endregion

                for (int i = 0; i < siteIdCount; i++)
                {
                    var site = await sdkContext.Sites.FirstOrDefaultAsync(x =>
                        x.MicrotingUid == siteIds[i]);
                    if (site == null) continue;
                    var siteWorker = await sdkContext.SiteWorkers.FirstAsync(x => x.SiteId == site.Id);
                    var worker = await sdkContext.Workers.FirstAsync(x => x.Id == siteWorker.WorkerId);
                    var siteTagNames = tagNamesBySiteUid.GetValueOrDefault(siteIds[i], string.Empty);
                    WorksheetPart worksheetPart1 = workbookPart1.AddNewPart<WorksheetPart>($"rId{i + 3}");

                    var headers = new[]
                    {
                        Translations.Employee_no,
                        Translations.Worker,
                        Translations.Tags,
                        Translations.DayOfWeek,
                        Translations.Date,
                        Translations.Week_number,
                        Translations.PlanText,
                        Translations.PlanHours,
                        Translations.Shift_1__start,
                        Translations.Shift_1__end,
                        Translations.Shift_1__pause,
                        Translations.Shift_2__start,
                        Translations.Shift_2__end,
                        Translations.Shift_2__pause
                    };

                    if (isThirdShiftEnabled)
                    {
                        headers = headers.Concat(new[]
                        {
                            Translations.Shift_3__start,
                            Translations.Shift_3__end,
                            Translations.Shift_3__pause
                        }).ToArray();
                    }

                    if (isFourthShiftEnabled)
                    {
                        headers = headers.Concat(new[]
                        {
                            Translations.Shift_4__start,
                            Translations.Shift_4__end,
                            Translations.Shift_4__pause
                        }).ToArray();
                    }

                    if (isFifthShiftEnabled)
                    {
                        headers = headers.Concat(new[]
                        {
                            Translations.Shift_5__start,
                            Translations.Shift_5__end,
                            Translations.Shift_5__pause
                        }).ToArray();
                    }

                    headers = headers.Concat(new[]
                    {
                        Translations.NettoHours,
                        Translations.Flex,
                        Translations.SumFlexStart,
                        Translations.PaidOutFlex,
                        Translations.Message,
                        Translations.Comments,
                        Translations.Comment_office
                    }).ToArray();
                    List<string> headerStrings = new List<string>();
                    foreach (var header in headers)
                    {
                        headerStrings.Add(localizationService.GetString(header));
                    }
                    // Per-worker pay-code columns: only the codes declared in THIS site's
                    // pay-rule-set (empty when the site has no rule-set). The global allPayCodes
                    // is still used by the Total sheet, which is intentionally unchanged.
                    perSiteCache.TryGetValue(siteIds[i], out var siteCacheForCodes);
                    var sitePayCodes = GetDeclaredPayCodes(siteCacheForCodes?.PayRuleSet);
                    foreach (var payCode in sitePayCodes)
                    {
                        headerStrings.Add(payCode);
                    }

                    Worksheet worksheet1 = new Worksheet()
                        { MCAttributes = new MarkupCompatibilityAttributes() { Ignorable = "x14ac xr xr2 xr3" } };
                    worksheet1.AddNamespaceDeclaration("r",
                        "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                    worksheet1.AddNamespaceDeclaration("mc",
                        "http://schemas.openxmlformats.org/markup-compatibility/2006");
                    worksheet1.AddNamespaceDeclaration("x14ac",
                        "http://schemas.microsoft.com/office/spreadsheetml/2009/9/ac");
                    worksheet1.AddNamespaceDeclaration("xr",
                        "http://schemas.microsoft.com/office/spreadsheetml/2014/revision");
                    worksheet1.AddNamespaceDeclaration("xr2",
                        "http://schemas.microsoft.com/office/spreadsheetml/2015/revision2");
                    worksheet1.AddNamespaceDeclaration("xr3",
                        "http://schemas.microsoft.com/office/spreadsheetml/2016/revision3");
                    worksheet1.SetAttribute(new OpenXmlAttribute("xr", "uid",
                        "http://schemas.microsoft.com/office/spreadsheetml/2014/revision",
                        "{00000000-0001-0000-0000-000000000000}"));

                    SheetFormatProperties sheetFormatProperties1 = new SheetFormatProperties()
                        { DefaultRowHeight = 15D, DyDescent = 0.25D };

                    SheetData sheetData1 = new SheetData();

                    Row row1 = new Row()
                    {
                        RowIndex = (UInt32Value)1U, Spans = new ListValue<StringValue>() { InnerText = "1:19" },
                        DyDescent = 0.25D
                    };

                    foreach (var header in headerStrings)
                    {
                        var cell = new Cell()
                        {
                            CellValue = new CellValue(header),
                            DataType = CellValues.String,
                            StyleIndex = (UInt32Value)1U
                        };
                        row1.Append(cell);
                    }

                    sheetData1.Append(row1);

                    // Use cached working-hours data + per-day pay lines computed in the pre-pass
                    perSiteCache.TryGetValue(siteIds[i], out var cache);
                    var timePlannings = cache?.TimePlannings ?? new List<TimePlanningWorkingHoursModel>();
                    var siteContent = new OperationDataResult<List<TimePlanningWorkingHoursModel>>(true, timePlannings);
                    var plr = new PlanRegistration();

                    // Per-site running totals
                    double siteTotalPlanHours = 0;
                    double siteTotalNettoHours = 0;
                    double siteTotalFlexHours = 0;
                    double siteTotalPaidOutFlex = 0;
                    var siteTotalsByPayCode = allPayCodes.ToDictionary(p => p, p => 0.0);

                    // Fill data
                    int rowIndex = 2;
                    foreach (var planning in timePlannings)
                    {
                        var dataRow = new Row() { RowIndex = (uint)rowIndex };
                        try
                        {
                            FillDataRow(dataRow, worker, site, siteTagNames, culture, planning, plr, language, isThirdShiftEnabled, isFourthShiftEnabled, isFifthShiftEnabled, planning.RegisteredUnderOneMinuteIntervals ?? cache?.OneMinuteTimeline?.WasOneMinuteAt(planning.Date) ?? false);

                            // Append pay code values for this day
                            var dayPayLines = (cache != null && cache.PayLinesByDate.ContainsKey(planning.Date))
                                ? cache.PayLinesByDate[planning.Date]
                                : new List<PlanRegistrationPayLine>();
                            foreach (var payCode in sitePayCodes)
                            {
                                var payLine = dayPayLines.FirstOrDefault(pl => pl.PayCode == payCode);
                                dataRow.Append(CreateHoursCell(payLine?.Hours ?? 0));
                            }

                            sheetData1.Append(dataRow);

                            // Accumulate per-site totals
                            siteTotalPlanHours += planning.PlanHours;
                            siteTotalNettoHours += planning.NettoHoursOverrideActive
                                ? planning.NettoHoursOverride
                                : planning.NettoHours;
                            siteTotalFlexHours += planning.FlexHours;
                            if (!string.IsNullOrEmpty(planning.PaidOutFlex)
                                && double.TryParse(planning.PaidOutFlex.Replace(",", "."),
                                    NumberStyles.Any, CultureInfo.InvariantCulture, out var paidOut))
                            {
                                siteTotalPaidOutFlex += paidOut;
                            }
                            foreach (var pl in dayPayLines)
                            {
                                if (siteTotalsByPayCode.ContainsKey(pl.PayCode))
                                {
                                    siteTotalsByPayCode[pl.PayCode] += pl.Hours;
                                }
                            }
                        }
                        catch (Exception e)
                        {
                            SentrySdk.CaptureException(e);
                            logger.LogError(e.Message);
                            logger.LogError(e.StackTrace);
                            logger.LogError($"Error while filling data row for site {site.Name} on row {rowIndex}: {e.Message}");
                            throw;
                        }
                        rowIndex++;
                    }

                    // Append per-site totals row at the bottom of the per-site sheet
                    var siteTotalsRow = new Row { RowIndex = (uint)rowIndex };
                    siteTotalsRow.Append(CreateCell((Resources.Translations.ResourceManager.GetString("PayRuleSetTotalRow") ?? "Total")));
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Worker
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Tags
                    siteTotalsRow.Append(CreateCell(string.Empty)); // DayOfWeek
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Date
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Week
                    siteTotalsRow.Append(CreateCell(string.Empty)); // PlanText
                    siteTotalsRow.Append(CreateHoursCell(siteTotalPlanHours)); // PlanHours
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Shift1 Start
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Shift1 Stop
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Shift1 Pause
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Shift2 Start
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Shift2 Stop
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Shift2 Pause
                    if (isThirdShiftEnabled)
                    {
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift3 Start
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift3 Stop
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift3 Pause
                    }
                    if (isFourthShiftEnabled)
                    {
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift4 Start
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift4 Stop
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift4 Pause
                    }
                    if (isFifthShiftEnabled)
                    {
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift5 Start
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift5 Stop
                        siteTotalsRow.Append(CreateCell(string.Empty)); // Shift5 Pause
                    }
                    siteTotalsRow.Append(CreateHoursCell(siteTotalNettoHours)); // NettoHours
                    siteTotalsRow.Append(CreateHoursCell(siteTotalFlexHours)); // FlexHours
                    siteTotalsRow.Append(CreateCell(string.Empty)); // SumFlexEnd (running balance, not summable)
                    siteTotalsRow.Append(CreateHoursCell(siteTotalPaidOutFlex)); // PaidOutFlex
                    siteTotalsRow.Append(CreateCell(string.Empty)); // Message
                    siteTotalsRow.Append(CreateCell(string.Empty)); // CommentWorker
                    siteTotalsRow.Append(CreateCell(string.Empty)); // CommentOffice
                    foreach (var payCode in sitePayCodes)
                    {
                        siteTotalsRow.Append(CreateHoursCell(siteTotalsByPayCode.GetValueOrDefault(payCode, 0)));
                    }
                    sheetData1.Append(siteTotalsRow);
                    rowIndex++;

                    var columnLetter = GetColumnLetter(headerStrings.Count);
                    AutoFilter autoFilter1 = new AutoFilter() { Reference = $"A1:{columnLetter}{rowIndex}" };
                    autoFilter1.SetAttribute(new OpenXmlAttribute("xr", "uid",
                        "http://schemas.microsoft.com/office/spreadsheetml/2014/revision",
                        "{00000000-0001-0000-0000-000000000000}"));
                    PageMargins pageMargins1 = new PageMargins()
                        { Left = 0.7D, Right = 0.7D, Top = 0.75D, Bottom = 0.75D, Header = 0.3D, Footer = 0.3D };

                    worksheet1.Append(sheetFormatProperties1);
                    worksheet1.Append(sheetData1);
                    worksheet1.Append(autoFilter1);
                    worksheet1.Append(pageMargins1);

                    worksheetPart1.Worksheet = worksheet1;

                    #region TotalSheetFillData

                    var totalRow = new Row() { RowIndex = (uint)totalRowIndex };
                    totalRow.Append(CreateDateCell(model.DateFrom));
                    totalRow.Append(CreateDateCell(model.DateTo));
                    totalRow.Append(CreateCell(worker.EmployeeNo ?? string.Empty));
                    totalRow.Append(CreateCell(site.Name));
                    totalRow.Append(CreateCell(siteTagNames));
                    totalRow.Append(CreateHoursCell(siteTotalPlanHours));
                    totalRow.Append(CreateHoursCell(siteTotalNettoHours));
                    totalRow.Append(CreateHoursCell(timePlannings.Count > 0 ? timePlannings.Last().SumFlexEnd : 0.0));

                    // Column J: Sunday + holiday hours (Grundlovsdag only counts hours
                    // after 12:00). Column K: statutory-holiday hours ONLY -- no Sunday
                    // term, and no Grundlovsdag noon split, because Grundlovsdag is
                    // 'overenskomstfastsat_fridag' and so is excluded outright.
                    //
                    // Reading the bare NettoHours here made column I + column J
                    // disagree with column G on any overridden Sunday or holiday.
                    //
                    // KNOWN GAP, deliberately not fixed here: Grundlovsdag is the
                    // one day that still ignores the override, because
                    // CalculateHoursAfterNoon derives from the shift stamps and a
                    // netto override carries no information about WHICH hours fell
                    // after 12:00. Splitting an override across noon is a payroll
                    // policy decision, not a code fix. On an overridden
                    // Grundlovsdag, column I + column J therefore still does not
                    // reconcile with column G.
                    var sumHoursSundayAndHoliday = 0.0;
                    var sumHoursStatutoryHoliday = 0.0;
                    foreach (var day in timePlannings)
                    {
                        var dayNettoHours = day.NettoHoursOverrideActive
                            ? day.NettoHoursOverride
                            : day.NettoHours;

                        if (PlanRegistrationHelper.IsStatutoryHoliday(day.Date))
                        {
                            sumHoursStatutoryHoliday += dayNettoHours;
                        }

                        if (day.IsSunday || PlanRegistrationHelper.IsOfficialHoliday(day.Date))
                        {
                            sumHoursSundayAndHoliday += PlanRegistrationHelper.IsGrundlovsdag(day.Date)
                                ? CalculateHoursAfterNoon(day)
                                : dayNettoHours;
                        }
                    }
                    var normalHours = siteTotalNettoHours - sumHoursSundayAndHoliday;
                    var sumHoursSaturday = timePlannings.Where(x => x.IsSaturday)
                        .Sum(x => x.NettoHoursOverrideActive ? x.NettoHoursOverride : x.NettoHours);

                    totalRow.Append(CreateHoursCell(normalHours));
                    totalRow.Append(CreateHoursCell(sumHoursSundayAndHoliday));
                    totalRow.Append(CreateHoursCell(sumHoursStatutoryHoliday));

                    var countCommentFromWorker = timePlannings.Count(x => !string.IsNullOrEmpty(x.CommentWorker));
                    var countMessages = timePlannings.Count(x => x.Message != null);
                    totalRow.Append(CreateNumericCell(countCommentFromWorker));
                    totalRow.Append(CreateNumericCell(countMessages));
                    totalRow.Append(CreateHoursCell(sumHoursSaturday));

                    // Append per-pay-code total for this worker (matches the dynamic columns added to the headers)
                    foreach (var payCode in allPayCodes)
                    {
                        totalRow.Append(CreateHoursCell(siteTotalsByPayCode.GetValueOrDefault(payCode, 0)));
                    }

                    // Add netto hours sum for each seed message
                    foreach (var seedMessage in seedMessages)
                    {
                        var messageNettoHours = timePlannings
                            .Where(x => x.Message == seedMessage.Id && x.NettoHoursOverrideActive == false)
                            .Sum(x => x.NettoHours);
                        var messageNettoHoursOverride = timePlannings
                            .Where(x => x.Message == seedMessage.Id && x.NettoHoursOverrideActive)
                            .Sum(x => x.NettoHoursOverride);

                        totalRow.Append(CreateHoursCell(messageNettoHours + messageNettoHoursOverride));
                    }

                    totalSheetData1.Append(totalRow);
                    totalRowIndex++;

                    #endregion

                }

                #region TotalSheetFinalize

                var totalColumnLetter = GetColumnLetter(totalHeaderStrings.Count);
                AutoFilter totalAutoFilter1 = new AutoFilter() { Reference = $"A1:{totalColumnLetter}{totalRowIndex}" };
                totalAutoFilter1.SetAttribute(new OpenXmlAttribute("xr", "uid",
                    "http://schemas.microsoft.com/office/spreadsheetml/2014/revision",
                    "{00000000-0001-0000-0000-000000000000}"));
                PageMargins totalPageMargins1 = new PageMargins()
                    { Left = 0.7D, Right = 0.7D, Top = 0.75D, Bottom = 0.75D, Header = 0.3D, Footer = 0.3D };

                totalWorksheet1.Append(totalSheetFormatProperties1);
                totalWorksheet1.Append(totalSheetData1);
                totalWorksheet1.Append(totalAutoFilter1);
                totalWorksheet1.Append(totalPageMargins1);

                totalWorksheetPart1.Worksheet = totalWorksheet1;

                #endregion
            }

            ValidateExcel(resultDocument);

            // Return the Excel file as a Stream
            return new OperationDataResult<Stream>(true, File.Open(resultDocument, FileMode.Open));
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
            return new OperationDataResult<Stream>(false,
                localizationService.GetString("ErrorWhileCreatingExcelFile"));
        }
    }

    public async Task<OperationResult> Import(IFormFile file)
    {
        // Method scope, so the finally below and the success exit at the bottom
        // can both read them. The two counters are incremented at DIFFERENT
        // levels, so an audit has to look in both places:
        //   unresolvableSheetsSkipped -- the sheet loop, at the third of its
        //     three `continue`s (the first two are deliberately silent; each
        //     says why).
        //   lockedDaysSkipped -- the nested ROW loop, at its locked-day
        //     `continue`. This is the counter the deleted Console.WriteLine
        //     used to report.
        var lockedDaysSkipped = 0;
        var unresolvableSheetsSkipped = 0;
        // Earliest date actually created or updated, per worker (SdkSitId),
        // with that worker's AssignedSite for the walk. Skipped rows (locked,
        // out-of-window, unparseable dates) never enter it.
        var earliestWritten = new Dictionary<int,
            (DateTime From, Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSite? Site)>();

        // R4: both legs below seed a row from its predecessor but never
        // re-chain the rows after it (future pre-created rows included).
        // Carries each written worker's balance from their earliest written
        // day to their last row — once per worker, after the rows are saved.
        // The walk skips locked days itself. The rows are already saved, so a
        // failed walk is logged for manual reconciliation and the next worker
        // still walks (as the handover and absence walks do).
        async Task CarryWrittenWorkersForward()
        {
            foreach (var (sdkSitId, (walkFrom, walkSite)) in earliestWritten)
            {
                try
                {
                    var changed = await FlexChainRecompute.RunForwardAsync(dbContext, walkSite, sdkSitId, walkFrom);
                    logger.LogInformation(
                        "[Import] flex carried for sdkSitId={SdkSitId} from {From:yyyy-MM-dd}, {Changed} row(s) changed",
                        sdkSitId, walkFrom, changed);
                }
                catch (Exception walkEx)
                {
                    // Drop this walk's pending row changes so the next worker's
                    // walk cannot flush a half-carried chain with its own save.
                    dbContext.ChangeTracker.Clear();
                    logger.LogError(walkEx,
                        "[Import] rows imported and saved, but carrying the flex balance forward FAILED for worker {SdkSitId} from {From:yyyy-MM-dd} — MANUAL RECONCILIATION required (re-save the day or re-run the walk)",
                        sdkSitId, walkFrom);
                }
            }
        }

        try
        {
            // Get core
            var core = await coreHelper.GetCore();
            var sdkContext = core.DbContextHelper.GetDbContext();

            using (var stream = new MemoryStream())
            {
                await file.CopyToAsync(stream);

                // Open the Excel document using OpenXML
                using (var spreadsheetDocument = SpreadsheetDocument.Open(stream, false))
                {
                    var workbookPart = spreadsheetDocument.WorkbookPart;
                    if (workbookPart == null)
                    {
                        return new OperationResult(false, localizationService.GetString("FileFormatError"));
                    }
                    var sheets = workbookPart.Workbook.Sheets;
                    if (sheets == null)
                    {
                        return new OperationResult(false, localizationService.GetString("FileFormatError"));
                    }

                    foreach (Sheet sheet in sheets)
                    {
                        // A malformed sheet element, not user data. Silent.
                        if (sheet.Name?.Value == null || sheet.Id?.Value == null)
                        {
                            continue;
                        }
                        var site = await sdkContext.Sites.FirstOrDefaultAsync(x => x.Name.Replace(" ", "").ToLower() == sheet.Name.Value.Replace(" ", "").ToLower());

                        // DELIBERATELY SILENT, and not the same case as the one
                        // below. A sheet whose name matches no worker may not be
                        // about a worker at all -- a cover tab, instructions, a
                        // summary -- so reporting every one would cry wolf on
                        // ordinary workbooks. (Pre-existing behaviour; if it is
                        // ever revisited, it needs its own decision about which
                        // unmatched names are worth naming.)
                        if (site == null)
                        {
                            continue;
                        }

                        // REPORTED, because the name DID match a worker: this is
                        // a real data problem the user has to hear about, not an
                        // unrelated tab. Skip the whole sheet -- a null boundary
                        // makes IsLocked false for EVERY row, which would import
                        // it with no lock check at all.
                        if (site.MicrotingUid is not { } importSiteUid)
                        {
                            unresolvableSheetsSkipped++;
                            continue;
                        }

                        // ONE timeline per sheet (= per site), built BEFORE the row
                        // loop and never per row. The update leg below may only clear
                        // a row's seconds columns once it knows the row ran in
                        // five-minute mode — see the INVERTED-SUMFLEX-SIGN note there.
                        var importAssignedSite = await dbContext.AssignedSites
                            .AsNoTracking()
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .FirstOrDefaultAsync(x => x.SiteId == importSiteUid);
                        var importTimeline =
                            await OneMinuteModeTimeline.BuildAsync(dbContext, importAssignedSite);
                        // A bulk import skips locked days (frozen means frozen)
                        // rather than failing the whole file. Once per sheet
                        // (= per site), never per row.
                        var importLockedThrough =
                            await DayLockHelper.LockedThroughAsync(dbContext, importSiteUid);

                        var worksheetPart = (WorksheetPart)workbookPart.GetPartById(sheet.Id.Value);
                        var sheetData = worksheetPart.Worksheet.Elements<SheetData>().First();

                        var rows = sheetData.Elements<Row>();
                        foreach (var row in rows)
                        {
                            // Skip header row
                            if (row.RowIndex?.Value == 1)
                            {
                                continue;
                            }

                            // Extract cell values
                            // var dateCell = row.Elements<Cell>().ElementAt(0); // First column
                            // var planHoursCell = row.Elements<Cell>().ElementAt(1); // Second column
                            // var planTextCell = row.Elements<Cell>().ElementAt(2); // Third column

                            var date = GetCellValue(workbookPart, row, 1);
                            var planHours = GetCellValue(workbookPart, row, 2);
                            var planText = GetCellValue(workbookPart, row, 3);

                            if (string.IsNullOrEmpty(planHours))
                            {
                                planHours = "0";
                            }

                            // Replace comma with dot if needed
                            if (planHours.Contains(','))
                            {
                                planHours = planHours.Replace(",", ".");
                            }

                            double parsedPlanHours = double.Parse(planHours, NumberStyles.AllowDecimalPoint,
                                NumberFormatInfo.InvariantInfo);

                            // Parse date and validate
                            if (!DateTime.TryParseExact(date, "dd.MM.yyyy", CultureInfo.InvariantCulture,
                                    DateTimeStyles.None, out var _))
                            {
                                continue;
                            }

                            var dateValue = DateTime.ParseExact(date, "dd.MM.yyyy", CultureInfo.InvariantCulture);                            if (dateValue < DateTime.Now.AddDays(-1))
                            {
                                continue;
                            }

                            if (dateValue > DateTime.Now.AddDays(180))
                            {
                                continue;
                            }

                            // Before the row is loaded, so a locked row is never
                            // tracked and no later save can flush a change into it.
                            if (DayLockHelper.IsLocked(importLockedThrough, dateValue))
                            {
                                lockedDaysSkipped++;
                                continue;
                            }

                            var preTimePlanning = await dbContext.PlanRegistrations.AsNoTracking()
                                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                .Where(x => x.Date < dateValue && x.SdkSitId == importSiteUid)
                                .OrderByDescending(x => x.Date)
                                .FirstOrDefaultAsync();

                            var planRegistration = await dbContext.PlanRegistrations.FirstOrDefaultAsync(x =>
                                x.Date == dateValue && x.SdkSitId == importSiteUid
                                && x.WorkflowState != Constants.WorkflowStates.Removed);

                            if (planRegistration == null)
                            {
                                planRegistration = new PlanRegistration
                                {
                                    Date = dateValue,
                                    PlanText = planText,
                                    PlanHours = parsedPlanHours,
                                    SdkSitId = importSiteUid,
                                    CreatedByUserId = userService.UserId,
                                    UpdatedByUserId = userService.UserId,
                                    NettoHours = 0,
                                    PaiedOutFlex = 0,
                                    Pause1Id = 0,
                                    Pause2Id = 0,
                                    Start1Id = 0,
                                    Start2Id = 0,
                                    Stop1Id = 0,
                                    Stop2Id = 0,
                                    Flex = 0,
                                    StatusCaseId = 0
                                };

                                if (preTimePlanning != null)
                                {
                                    planRegistration.SumFlexStart = preTimePlanning.SumFlexEnd;
                                    planRegistration.SumFlexEnd = preTimePlanning.SumFlexEnd + planRegistration.Flex -
                                                                  planRegistration.PaiedOutFlex;
                                    planRegistration.Flex = -planRegistration.PlanHours;
                                }
                                else
                                {
                                    planRegistration.Flex = -planRegistration.PlanHours;
                                    planRegistration.SumFlexEnd = planRegistration.Flex;
                                    planRegistration.SumFlexStart = 0;
                                }

                                await planRegistration.Create(dbContext);
                            }
                            else
                            {
                                planRegistration.PlanText = planText;
                                planRegistration.PlanHours = parsedPlanHours;
                                planRegistration.UpdatedByUserId = userService.UserId;

                                if (preTimePlanning != null)
                                {
                                    planRegistration.SumFlexStart = preTimePlanning.SumFlexEnd;
                                    planRegistration.SumFlexEnd =
                                        preTimePlanning.SumFlexEnd + planRegistration.PlanHours -
                                        planRegistration.NettoHours -
                                        planRegistration.PaiedOutFlex;
                                    planRegistration.Flex = planRegistration.NettoHours - planRegistration.PlanHours;
                                }
                                else
                                {
                                    planRegistration.SumFlexEnd =
                                        planRegistration.PlanHours - planRegistration.NettoHours -
                                        planRegistration.PaiedOutFlex;
                                    planRegistration.SumFlexStart = 0;
                                    planRegistration.Flex = planRegistration.NettoHours - planRegistration.PlanHours;
                                }

                                // KNOWN BUG, UNFIXED AND OUT OF SCOPE HERE — search
                                // tag: INVERTED-SUMFLEX-SIGN. This leg carries the
                                // same inverted SumFlexEnd sign as
                                // GoogleSheetHelper.PushToGoogleSheet's update leg;
                                // that site holds the full explanation and the reason
                                // the clear below MUST stay mode-gated. A one-minute
                                // row keeps its seconds untouched here.
                                // (The forward walk after the import re-carries
                                // every row this leg writes, so the inverted value
                                // only persists if that walk fails.)
                                if (!importTimeline.WasOneMinuteForRow(planRegistration))
                                {
                                    FlexChain.ClearSumFlexSeconds(planRegistration);
                                }

                                await planRegistration.Update(dbContext);
                            }

                            if (!earliestWritten.TryGetValue(importSiteUid, out var written)
                                || dateValue < written.From)
                            {
                                earliestWritten[importSiteUid] = (dateValue, importAssignedSite);
                            }
                        }
                    }
                }
            }

            await CarryWrittenWorkersForward();
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
            // The rows saved before the throw are still chain breaks: carry
            // them. Clear first, so the walk's save cannot flush the entity
            // that failed.
            dbContext.ChangeTracker.Clear();
            await CarryWrittenWorkersForward();
            return new OperationResult(false, ex.Message);
        }
        finally
        {
            // IN A FINALLY, so it runs on EVERY exit from this method: the
            // success path below, the catch above, and the two malformed-file
            // early returns. Placed after the catch's `return` it would have
            // been skipped exactly when it matters most -- a file that skipped
            // 40 locked days and then threw on sheet 9 would lose both counts.
            //
            // This is the channel ops actually has: it works whatever the UI
            // does with the response, and it replaces the Console.WriteLine
            // this PR removed. It logs even when both counts are zero, so
            // "skipped nothing" stays distinguishable from "never got here".
            // "ended", not "finished": on the catch path it did not finish.
            logger.LogInformation(
                "Import ended: {LockedDaysSkipped} locked day(s) skipped, {UnresolvableSheetsSkipped} sheet(s) skipped for a worker with no MicrotingUid.",
                lockedDaysSkipped, unresolvableSheetsSkipped);
        }

        // A sheet whose name matched a Site row that carries no MicrotingUid is
        // a data problem someone has to fix, not routine bookkeeping, so it also
        // raises a Sentry warning -- the same treatment GoogleSheetHelper gives
        // its own sheet problems. Only when non-zero: a zero is worth nothing
        // there. Only on the success path, too: a run that threw has already
        // reported that exception to Sentry, and the finally above carries the
        // counts, so repeating them here would be a second ticket for one run.
        if (unresolvableSheetsSkipped > 0)
        {
            SentrySdk.CaptureMessage(
                $"Import: {unresolvableSheetsSkipped} sheet(s) named a worker with no MicrotingUid and were skipped.",
                SentryLevel.Warning);
        }

        // Then the user-facing message: one success exit, naming each skip with
        // its reason -- the rule ReconcileThrough already follows. A bare
        // "Imported" over a reconciled month reads as "your corrections are in"
        // while the locked rows still hold their old numbers, so the user
        // re-imports the same file forever. Each part is a whole sentence, so
        // they join in any language without having to agree grammatically.
        var summary = new List<string> { localizationService.GetString("Imported") };
        if (lockedDaysSkipped > 0)
        {
            summary.Add(localizationService.GetString(
                "ImportLockedDaysSkipped", lockedDaysSkipped));
        }
        if (unresolvableSheetsSkipped > 0)
        {
            summary.Add(localizationService.GetString(
                "ImportUnresolvableSheetsSkipped", unresolvableSheetsSkipped));
        }
        return new OperationResult(true, string.Join(" ", summary));
    }

    private string GetCellValue(WorkbookPart workbookPart, Row row, int columnIndex)
    {
        // Get the column letter for the given columnIndex (e.g., A, B, C)
        var columnLetter = GetColumnLetter(columnIndex);

        // Create the cell reference (e.g., A1, B1, C1)
        var cellReference = columnLetter + row.RowIndex?.Value;

        // Find the cell with the matching CellReference
        var cell = row.Elements<Cell>().FirstOrDefault(c => c.CellReference?.Value == cellReference);

        if (cell == null || cell.CellValue == null)
        {
            return string.Empty; // Handle empty or missing cells
        }

        // Check if the cell is using a Shared String Table
        if (cell.DataType != null && cell.DataType.Value == CellValues.SharedString)
        {
            var sharedStringTablePart = workbookPart.GetPartsOfType<SharedStringTablePart>().FirstOrDefault();
            if (sharedStringTablePart != null)
            {
                var sharedStringTable = sharedStringTablePart.SharedStringTable;
                if (sharedStringTable != null)
                {
                    return sharedStringTable.ElementAt(int.Parse(cell.CellValue.Text)).InnerText;
                }
            }
        }

        // Check if the cell has a StyleIndex (to determine if it's a date)
        if (cell.StyleIndex != null)
        {
            var stylesPart = workbookPart.WorkbookStylesPart;
            if (stylesPart?.Stylesheet?.CellFormats != null)
            {
                var cellFormat = stylesPart.Stylesheet.CellFormats.ElementAt((int)cell.StyleIndex.Value) as CellFormat;
                var isDate = IsDateFormat(stylesPart, cellFormat);

                // If it's a date format, interpret the numeric value as a date
                if (isDate && double.TryParse(cell.CellValue.Text, out var oaDate))
                {
                    var dateValue = DateTime.FromOADate(oaDate);
                    return dateValue.ToString("dd.MM.yyyy"); // Format as a date
                }
            }
        }

        // Handle other numbers or strings
        return cell.CellValue.Text;
    }

    private bool IsDateFormat(WorkbookStylesPart stylesPart, CellFormat? cellFormat)
    {
        if (cellFormat == null || cellFormat.NumberFormatId == null)
        {
            return false;
        }

        // Check if the format ID is a known date format in Excel
        var dateFormatIds = new HashSet<uint> { 14, 15, 16, 17, 22, 164 }; // Common Excel date format IDs

        if (dateFormatIds.Contains(cellFormat.NumberFormatId.Value))
        {
            return true;
        }

        // Look for custom number formats defined in the workbook
        var numberFormats = stylesPart.Stylesheet.NumberingFormats?.Elements<NumberingFormat>();
        if (numberFormats != null)
        {
            var format = numberFormats.FirstOrDefault(nf => nf.NumberFormatId?.Value == cellFormat.NumberFormatId.Value);
            if (format?.FormatCode?.Value != null)
            {
                // Check if the custom format code looks like a date format
                var formatCode = format.FormatCode.Value.ToLower();
                return formatCode.Contains("m") || formatCode.Contains("d") || formatCode.Contains("y");
            }
        }

        return false;
    }

    /// <summary>
    /// Calculate hours worked after 12:00 (noon) for a given day.
    /// Used for Grundlovsdag where only afternoon hours count as holiday hours.
    /// </summary>
    private double CalculateHoursAfterNoon(TimePlanningWorkingHoursModel day)
    {
        var noonTime = new DateTime(day.Date.Year, day.Date.Month, day.Date.Day, 12, 0, 0);
        double totalSecondsAfterNoon = 0;

        // Helper to calculate overlap with period after noon
        double CalculateOverlap(DateTime? start, DateTime? stop)
        {
            if (!start.HasValue || !stop.HasValue || start >= stop)
                return 0;

            // If the entire period is before noon, no overlap
            if (stop <= noonTime)
                return 0;

            // Calculate the overlapping portion
            var effectiveStart = start < noonTime ? noonTime : start.Value;
            var effectiveEnd = stop.Value;

            return (effectiveEnd - effectiveStart).TotalSeconds;
        }

        // Calculate overlap for each shift
        totalSecondsAfterNoon += CalculateOverlap(day.Start1StartedAt, day.Stop1StoppedAt);
        totalSecondsAfterNoon += CalculateOverlap(day.Start2StartedAt, day.Stop2StoppedAt);
        totalSecondsAfterNoon += CalculateOverlap(day.Start3StartedAt, day.Stop3StoppedAt);
        totalSecondsAfterNoon += CalculateOverlap(day.Start4StartedAt, day.Stop4StoppedAt);
        totalSecondsAfterNoon += CalculateOverlap(day.Start5StartedAt, day.Stop5StoppedAt);

        // Subtract pauses that occur after noon. EnumeratePauseIntervals is the union
        // of EnumerateShiftPauseIntervals, the shared slot map, so this method and the
        // pause-aware pay-line segmentation (EnumerateWorkedSegments) can never drift
        // apart on, say, a newly added sub-slot.
        foreach (var (pauseStart, pauseStop) in EnumeratePauseIntervals(day))
        {
            totalSecondsAfterNoon -= CalculateOverlap(pauseStart, pauseStop);
        }

        // Convert to hours and ensure non-negative
        return Math.Max(0, totalSecondsAfterNoon / 3600.0);
    }

    /// <summary>
    /// Fills the day model's pause data from its registration, under the row's mode at
    /// registration: the canonical per-shift pause minutes
    /// (<see cref="FlexChain.ComputeShiftPauseSeconds"/>), the office overrides, and every
    /// pause stamp listed by <see cref="EnumeratePauseIntervals"/>, so the stamp consumers
    /// downstream (pay-line segmentation and Grundlovsdag afternoon hours) see the pauses
    /// the netto excludes.
    ///
    /// On a 5-minute (tick) row the stamps are floored to the 5-minute grid, exactly as
    /// the canonical pause counts them (floor(stop) - floor(start)): cutting the exact
    /// stamps would remove time the netto never subtracted, e.g. a 12:01-12:04 pause
    /// that counts as 0.
    /// </summary>
    internal static void PopulateCanonicalPauses(PlanRegistration source, TimePlanningWorkingHoursModel day,
        bool isOneMinute)
    {
        day.Shift1PauseMinutes = FlexChain.ComputeShiftPauseSeconds(source, 1, isOneMinute) / 60;
        day.Shift2PauseMinutes = FlexChain.ComputeShiftPauseSeconds(source, 2, isOneMinute) / 60;
        day.Shift3PauseMinutes = FlexChain.ComputeShiftPauseSeconds(source, 3, isOneMinute) / 60;
        day.Shift4PauseMinutes = FlexChain.ComputeShiftPauseSeconds(source, 4, isOneMinute) / 60;
        day.Shift5PauseMinutes = FlexChain.ComputeShiftPauseSeconds(source, 5, isOneMinute) / 60;
        day.Pause1OverrideMinutes = source.Pause1OverrideMinutes;
        day.Pause2OverrideMinutes = source.Pause2OverrideMinutes;
        day.Pause3OverrideMinutes = source.Pause3OverrideMinutes;
        day.Pause4OverrideMinutes = source.Pause4OverrideMinutes;
        day.Pause5OverrideMinutes = source.Pause5OverrideMinutes;

        const long fiveMinutes = 5 * TimeSpan.TicksPerMinute;
        Func<DateTime?, DateTime?> stamp = isOneMinute
            ? value => value
            : value => value?.AddTicks(-(value.Value.Ticks % fiveMinutes));

        day.Pause1StartedAt = stamp(source.Pause1StartedAt);
        day.Pause1StoppedAt = stamp(source.Pause1StoppedAt);
        day.Pause2StartedAt = stamp(source.Pause2StartedAt);
        day.Pause2StoppedAt = stamp(source.Pause2StoppedAt);
        day.Pause3StartedAt = stamp(source.Pause3StartedAt);
        day.Pause3StoppedAt = stamp(source.Pause3StoppedAt);
        day.Pause4StartedAt = stamp(source.Pause4StartedAt);
        day.Pause4StoppedAt = stamp(source.Pause4StoppedAt);
        day.Pause5StartedAt = stamp(source.Pause5StartedAt);
        day.Pause5StoppedAt = stamp(source.Pause5StoppedAt);
        day.Pause10StartedAt = stamp(source.Pause10StartedAt);
        day.Pause10StoppedAt = stamp(source.Pause10StoppedAt);
        day.Pause11StartedAt = stamp(source.Pause11StartedAt);
        day.Pause11StoppedAt = stamp(source.Pause11StoppedAt);
        day.Pause12StartedAt = stamp(source.Pause12StartedAt);
        day.Pause12StoppedAt = stamp(source.Pause12StoppedAt);
        day.Pause13StartedAt = stamp(source.Pause13StartedAt);
        day.Pause13StoppedAt = stamp(source.Pause13StoppedAt);
        day.Pause14StartedAt = stamp(source.Pause14StartedAt);
        day.Pause14StoppedAt = stamp(source.Pause14StoppedAt);
        day.Pause15StartedAt = stamp(source.Pause15StartedAt);
        day.Pause15StoppedAt = stamp(source.Pause15StoppedAt);
        day.Pause16StartedAt = stamp(source.Pause16StartedAt);
        day.Pause16StoppedAt = stamp(source.Pause16StoppedAt);
        day.Pause17StartedAt = stamp(source.Pause17StartedAt);
        day.Pause17StoppedAt = stamp(source.Pause17StoppedAt);
        day.Pause18StartedAt = stamp(source.Pause18StartedAt);
        day.Pause18StoppedAt = stamp(source.Pause18StoppedAt);
        day.Pause19StartedAt = stamp(source.Pause19StartedAt);
        day.Pause19StoppedAt = stamp(source.Pause19StoppedAt);
        day.Pause20StartedAt = stamp(source.Pause20StartedAt);
        day.Pause20StoppedAt = stamp(source.Pause20StoppedAt);
        day.Pause21StartedAt = stamp(source.Pause21StartedAt);
        day.Pause21StoppedAt = stamp(source.Pause21StoppedAt);
        day.Pause22StartedAt = stamp(source.Pause22StartedAt);
        day.Pause22StoppedAt = stamp(source.Pause22StoppedAt);
        day.Pause23StartedAt = stamp(source.Pause23StartedAt);
        day.Pause23StoppedAt = stamp(source.Pause23StoppedAt);
        day.Pause24StartedAt = stamp(source.Pause24StartedAt);
        day.Pause24StoppedAt = stamp(source.Pause24StoppedAt);
        day.Pause25StartedAt = stamp(source.Pause25StartedAt);
        day.Pause25StoppedAt = stamp(source.Pause25StoppedAt);
        day.Pause26StartedAt = stamp(source.Pause26StartedAt);
        day.Pause26StoppedAt = stamp(source.Pause26StoppedAt);
        day.Pause27StartedAt = stamp(source.Pause27StartedAt);
        day.Pause27StoppedAt = stamp(source.Pause27StoppedAt);
        day.Pause28StartedAt = stamp(source.Pause28StartedAt);
        day.Pause28StoppedAt = stamp(source.Pause28StoppedAt);
        day.Pause29StartedAt = stamp(source.Pause29StartedAt);
        day.Pause29StoppedAt = stamp(source.Pause29StoppedAt);
        day.Pause100StartedAt = stamp(source.Pause100StartedAt);
        day.Pause100StoppedAt = stamp(source.Pause100StoppedAt);
        day.Pause101StartedAt = stamp(source.Pause101StartedAt);
        day.Pause101StoppedAt = stamp(source.Pause101StoppedAt);
        day.Pause102StartedAt = stamp(source.Pause102StartedAt);
        day.Pause102StoppedAt = stamp(source.Pause102StoppedAt);
        day.Pause200StartedAt = stamp(source.Pause200StartedAt);
        day.Pause200StoppedAt = stamp(source.Pause200StoppedAt);
        day.Pause201StartedAt = stamp(source.Pause201StartedAt);
        day.Pause201StoppedAt = stamp(source.Pause201StoppedAt);
        day.Pause202StartedAt = stamp(source.Pause202StartedAt);
        day.Pause202StoppedAt = stamp(source.Pause202StoppedAt);
    }

    /// <summary>
    /// Every pause interval of the day: the union of
    /// <see cref="EnumerateShiftPauseIntervals"/> over shifts 1..5. Used by
    /// <see cref="CalculateHoursAfterNoon"/>.
    /// </summary>
    internal static IEnumerable<(DateTime? Start, DateTime? Stop)> EnumeratePauseIntervals(
        TimePlanningWorkingHoursModel day)
        => Enumerable.Range(1, 5).SelectMany(shift => EnumerateShiftPauseIntervals(day, shift));

    /// <summary>
    /// The single source of truth for WHICH model fields hold a pause interval, and
    /// which shift owns each — the same slot map as
    /// <c>FlexChain.ComputeShiftPauseSeconds</c>:
    ///  - shift 1: Pause1 (primary), Pause10..Pause19, Pause100..Pause102 (legacy);
    ///  - shift 2: Pause2 (primary), Pause20..Pause29, Pause200..Pause202 (legacy);
    ///  - shifts 3..5: their single Pause{N} slot.
    ///
    /// Yields the raw nullable pairs (real wall-clock stamps, mirroring the shift
    /// Start/Stop stamps); callers decide how to interpret unset or non-positive
    /// intervals. Pay-line segmentation (<see cref="EnumerateWorkedSegments"/>) reads it
    /// per shift and Grundlovsdag math (<see cref="CalculateHoursAfterNoon"/>) through
    /// <see cref="EnumeratePauseIntervals"/>, so they agree by construction.
    /// </summary>
    internal static IEnumerable<(DateTime? Start, DateTime? Stop)> EnumerateShiftPauseIntervals(
        TimePlanningWorkingHoursModel day, int shift)
    {
        switch (shift)
        {
            case 1:
                yield return (day.Pause1StartedAt, day.Pause1StoppedAt);
                yield return (day.Pause10StartedAt, day.Pause10StoppedAt);
                yield return (day.Pause11StartedAt, day.Pause11StoppedAt);
                yield return (day.Pause12StartedAt, day.Pause12StoppedAt);
                yield return (day.Pause13StartedAt, day.Pause13StoppedAt);
                yield return (day.Pause14StartedAt, day.Pause14StoppedAt);
                yield return (day.Pause15StartedAt, day.Pause15StoppedAt);
                yield return (day.Pause16StartedAt, day.Pause16StoppedAt);
                yield return (day.Pause17StartedAt, day.Pause17StoppedAt);
                yield return (day.Pause18StartedAt, day.Pause18StoppedAt);
                yield return (day.Pause19StartedAt, day.Pause19StoppedAt);
                yield return (day.Pause100StartedAt, day.Pause100StoppedAt);
                yield return (day.Pause101StartedAt, day.Pause101StoppedAt);
                yield return (day.Pause102StartedAt, day.Pause102StoppedAt);
                break;
            case 2:
                yield return (day.Pause2StartedAt, day.Pause2StoppedAt);
                yield return (day.Pause20StartedAt, day.Pause20StoppedAt);
                yield return (day.Pause21StartedAt, day.Pause21StoppedAt);
                yield return (day.Pause22StartedAt, day.Pause22StoppedAt);
                yield return (day.Pause23StartedAt, day.Pause23StoppedAt);
                yield return (day.Pause24StartedAt, day.Pause24StoppedAt);
                yield return (day.Pause25StartedAt, day.Pause25StoppedAt);
                yield return (day.Pause26StartedAt, day.Pause26StoppedAt);
                yield return (day.Pause27StartedAt, day.Pause27StoppedAt);
                yield return (day.Pause28StartedAt, day.Pause28StoppedAt);
                yield return (day.Pause29StartedAt, day.Pause29StoppedAt);
                yield return (day.Pause200StartedAt, day.Pause200StoppedAt);
                yield return (day.Pause201StartedAt, day.Pause201StoppedAt);
                yield return (day.Pause202StartedAt, day.Pause202StoppedAt);
                break;
            case 3:
                yield return (day.Pause3StartedAt, day.Pause3StoppedAt);
                break;
            case 4:
                yield return (day.Pause4StartedAt, day.Pause4StoppedAt);
                break;
            case 5:
                yield return (day.Pause5StartedAt, day.Pause5StoppedAt);
                break;
        }
    }

    private string GetColumnLetter(int columnIndex)
    {
        string columnLetter = "";
        while (columnIndex > 0)
        {
            int modulo = (columnIndex - 1) % 26;
            columnLetter = Convert.ToChar(65 + modulo) + columnLetter;
            columnIndex = (columnIndex - modulo) / 26;
        }

        return columnLetter;
    }

    /// <summary>
    /// Classify the date and return the day code for pay rule matching.
    /// Returns: SUNDAY, SATURDAY, HOLIDAY, GRUNDLOVSDAG, or WEEKDAY
    /// </summary>
    internal static string GetDayCodeForDate(DateTime date)
    {
        // Check if it's Grundlovsdag (June 5th) - highest priority
        if (date.Month == 6 && date.Day == 5)
        {
            return "GRUNDLOVSDAG";
        }

        // Check against holiday configuration for official holidays
        if (PlanRegistrationHelper.IsOfficialHoliday(date))
        {
            return "HOLIDAY";
        }

        if (date.DayOfWeek == DayOfWeek.Sunday)
        {
            return "SUNDAY";
        }

        if (date.DayOfWeek == DayOfWeek.Saturday)
        {
            return "SATURDAY";
        }

        return "WEEKDAY";
    }

    /// <summary>
    /// Resolves the <see cref="DayType"/> for a given date and pre-computed day code.
    /// Returns false for GRUNDLOVSDAG (no DayType equivalent — only tier rules apply).
    /// HOLIDAY → DayType.Holiday regardless of weekday.
    /// </summary>
    internal static bool TryGetDayType(DateTime date, string dayCode, out DayType dayType)
    {
        if (dayCode == "GRUNDLOVSDAG")
        {
            dayType = DayType.Monday; // unused
            return false;
        }

        if (dayCode == "HOLIDAY")
        {
            dayType = DayType.Holiday;
            return true;
        }

        switch (date.DayOfWeek)
        {
            case DayOfWeek.Monday: dayType = DayType.Monday; return true;
            case DayOfWeek.Tuesday: dayType = DayType.Tuesday; return true;
            case DayOfWeek.Wednesday: dayType = DayType.Wednesday; return true;
            case DayOfWeek.Thursday: dayType = DayType.Thursday; return true;
            case DayOfWeek.Friday: dayType = DayType.Friday; return true;
            case DayOfWeek.Saturday: dayType = DayType.Saturday; return true;
            case DayOfWeek.Sunday: dayType = DayType.Sunday; return true;
            default: dayType = DayType.Monday; return false;
        }
    }

    /// <summary>
    /// The segment-only projection of <see cref="EnumerateShifts"/>: each populated
    /// shift's (startSecondOfDay, stopSecondOfDay) pair.
    /// </summary>
    internal static IEnumerable<(int Start, int Stop)> EnumerateShiftSegments(TimePlanningWorkingHoursModel dayModel)
        => EnumerateShifts(dayModel).Select(shift => shift.Segment);

    /// <summary>
    /// Yields each populated shift's (startSecondOfDay, stopSecondOfDay) segment for
    /// time-band pay line attribution, with its shift number, canonical pause seconds
    /// (<c>Shift{N}PauseMinutes</c>), whether the office set a Pause{N}OverrideMinutes,
    /// and whether the shift runs past midnight (for <see cref="EnumerateWorkedSegments"/>).
    ///
    /// Source of truth is the real DateTime in Start{N}StartedAt / Stop{N}StoppedAt.
    /// The Shift{N}Start / Shift{N}Stop slot fields (1-based 5-minute indices into
    /// PlanRegistration.Options) are LEGACY — kept in sync alongside the real timestamps
    /// purely for backwards compatibility with old consumers, and never used for payroll
    /// calculations here. If a shift has no real timestamps populated, it has no
    /// recorded clock time and contributes no time-band pay lines.
    /// </summary>
    private static IEnumerable<((int Start, int Stop) Segment, int Shift, int PauseSeconds, bool HasOverride,
        bool CrossesMidnight)> EnumerateShifts(TimePlanningWorkingHoursModel dayModel)
    {
        var shifts = new (DateTime? Start, DateTime? Stop, int PauseMinutes, int? OverrideMinutes)[]
        {
            (dayModel.Start1StartedAt, dayModel.Stop1StoppedAt, dayModel.Shift1PauseMinutes, dayModel.Pause1OverrideMinutes),
            (dayModel.Start2StartedAt, dayModel.Stop2StoppedAt, dayModel.Shift2PauseMinutes, dayModel.Pause2OverrideMinutes),
            (dayModel.Start3StartedAt, dayModel.Stop3StoppedAt, dayModel.Shift3PauseMinutes, dayModel.Pause3OverrideMinutes),
            (dayModel.Start4StartedAt, dayModel.Stop4StoppedAt, dayModel.Shift4PauseMinutes, dayModel.Pause4OverrideMinutes),
            (dayModel.Start5StartedAt, dayModel.Stop5StoppedAt, dayModel.Shift5PauseMinutes, dayModel.Pause5OverrideMinutes),
        };

        for (var i = 0; i < shifts.Length; i++)
        {
            var (start, stop, pauseMinutes, overrideMinutes) = shifts[i];
            var segment = ResolveShiftSeconds(start, stop);
            if (segment.HasValue)
            {
                // A stop at exactly next-day 00:00 (e.g. Stop Id 289 = 24:00) ends ON
                // this day; only a stop later than that runs past midnight.
                var crossesMidnight = stop!.Value.Date > start!.Value.Date && stop.Value.TimeOfDay > TimeSpan.Zero;
                yield return (segment.Value, i + 1, pauseMinutes * 60, overrideMinutes.HasValue, crossesMidnight);
            }
        }
    }

    /// <summary>
    /// Resolves a single shift's (start, stop) seconds-of-day from real wall-clock
    /// DateTime values. Returns null when either timestamp is missing or the duration
    /// is non-positive. For shifts that span midnight, the stop is clamped to end of day
    /// because pay rules are scoped per-day.
    /// </summary>
    internal static (int Start, int Stop)? ResolveShiftSeconds(DateTime? realStart, DateTime? realStop)
    {
        if (!realStart.HasValue || !realStop.HasValue)
        {
            return null;
        }

        var startSec = (int)realStart.Value.TimeOfDay.TotalSeconds;
        var stopSec = realStop.Value.Date > realStart.Value.Date
            ? 86400
            : (int)realStop.Value.TimeOfDay.TotalSeconds;

        return stopSec > startSec ? (startSec, stopSec) : null;
    }

    /// <summary>
    /// Stage 3 tick-exact parity: rewrites one day-model's Start/Stop stamps to
    /// the mode the row was REGISTERED under (per-row, from
    /// <see cref="OneMinuteModeTimeline"/>), so every stamp consumer — the web
    /// grid DTO, Excel day cells, time-band pay lines
    /// (<see cref="EnumerateWorkedSegments"/>) and Grundlovsdag holiday math
    /// (<see cref="CalculateHoursAfterNoon"/>) — derives from tick times for
    /// tick rows and from exact stamps for one-minute rows:
    ///  - tick row:      stamp := Id-derived (midnight + (Id*5 - 5) min; NULL when Id == 0)
    ///  - one-minute row: stamp := exact stamp ?? Id-derived fallback
    /// Pause stamps are not touched here: pauses have no Id-derived time, and
    /// <see cref="PopulateCanonicalPauses"/> already put them on the same mode
    /// (floored to the 5-minute grid for tick rows) when it copied them.
    /// Note the Id 289 (= 24:00, don't-wrap convention) derives to next-day
    /// 00:00, which <see cref="ResolveShiftSeconds"/> clamps back to 86400s —
    /// the Excel cells still render "24:00" because their per-row mode routes
    /// tick rows through the Id-based formatting path.
    /// </summary>
    internal static void ApplyModeAtRegistrationStamps(TimePlanningWorkingHoursModel day, bool rowIsOneMinute)
    {
        var midnight = day.Date.Date;
        DateTime? FromId(int? id) => id is > 0 ? midnight.AddMinutes((id.Value * 5) - 5) : null;

        if (rowIsOneMinute)
        {
            day.Start1StartedAt ??= FromId(day.Shift1Start);
            day.Stop1StoppedAt ??= FromId(day.Shift1Stop);
            day.Start2StartedAt ??= FromId(day.Shift2Start);
            day.Stop2StoppedAt ??= FromId(day.Shift2Stop);
            day.Start3StartedAt ??= FromId(day.Shift3Start);
            day.Stop3StoppedAt ??= FromId(day.Shift3Stop);
            day.Start4StartedAt ??= FromId(day.Shift4Start);
            day.Stop4StoppedAt ??= FromId(day.Shift4Stop);
            day.Start5StartedAt ??= FromId(day.Shift5Start);
            day.Stop5StoppedAt ??= FromId(day.Shift5Stop);
        }
        else
        {
            day.Start1StartedAt = FromId(day.Shift1Start);
            day.Stop1StoppedAt = FromId(day.Shift1Stop);
            day.Start2StartedAt = FromId(day.Shift2Start);
            day.Stop2StoppedAt = FromId(day.Shift2Stop);
            day.Start3StartedAt = FromId(day.Shift3Start);
            day.Stop3StoppedAt = FromId(day.Shift3Stop);
            day.Start4StartedAt = FromId(day.Shift4Start);
            day.Stop4StoppedAt = FromId(day.Shift4Stop);
            day.Start5StartedAt = FromId(day.Shift5Start);
            day.Stop5StoppedAt = FromId(day.Shift5Stop);
        }
    }

    /// <summary>
    /// Aggregates pay lines with the same PayCode by summing seconds and hours.
    /// Preserves PlanRegistrationId / PayRuleSetId / CalculatedAt from the first occurrence.
    /// </summary>
    private static List<PlanRegistrationPayLine> MergeByPayCode(List<PlanRegistrationPayLine> lines)
    {
        return lines
            .GroupBy(l => l.PayCode)
            .Select(g => new PlanRegistrationPayLine
            {
                PlanRegistrationId = g.First().PlanRegistrationId,
                PayCode = g.Key,
                PayrollCode = g.First().PayrollCode,
                HoursInSeconds = g.Sum(x => x.HoursInSeconds),
                Hours = g.Sum(x => x.Hours),
                PayRuleSetId = g.First().PayRuleSetId,
                CalculatedAt = g.First().CalculatedAt
            })
            .ToList();
    }

    /// <summary>
    /// Returns the pay codes DECLARED by a pay-rule-set, in structural order
    /// (day-rule tiers by Order, then day-type default codes and their time-band codes,
    /// then the holiday code), de-duplicated (first-seen wins), skipping null/empty codes.
    /// Returns an empty list when payRuleSet is null.
    /// </summary>
    internal static List<string> GetDeclaredPayCodes(PayRuleSet? payRuleSet)
    {
        var codes = new List<string>();
        if (payRuleSet == null)
        {
            return codes;
        }

        void Add(string code)
        {
            if (!string.IsNullOrWhiteSpace(code) && !codes.Contains(code))
            {
                codes.Add(code);
            }
        }

        if (payRuleSet.DayRules != null)
        {
            foreach (var dayRule in payRuleSet.DayRules)
            {
                if (dayRule.Tiers == null) continue;
                foreach (var tier in dayRule.Tiers.OrderBy(t => t.Order))
                {
                    Add(tier.PayCode);
                }
            }
        }

        if (payRuleSet.DayTypeRules != null)
        {
            foreach (var dayTypeRule in payRuleSet.DayTypeRules)
            {
                Add(dayTypeRule.DefaultPayCode);
                if (dayTypeRule.TimeBandRules == null) continue;
                foreach (var timeBand in dayTypeRule.TimeBandRules)
                {
                    Add(timeBand.PayCode);
                }
            }
        }

        Add(payRuleSet.HolidayPaidOffPayCode);

        return codes;
    }

    /// <summary>
    /// Calculates pay lines for a single day, choosing time-band rules when defined
    /// for the day's DayType, otherwise falling back to tier-based logic on totalSeconds.
    /// Returns an empty list if payRuleSet is null.
    /// </summary>
    /// <param name="planRegistrationId">PlanRegistration ID to stamp on the pay lines</param>
    /// <param name="date">The date the work was performed</param>
    /// <param name="dayModel">Day model with shift Start/Stop seconds for time-band routing</param>
    /// <param name="totalSeconds">Pre-computed total worked seconds (after override + pause adjustment) for tier path</param>
    /// <param name="payRuleSet">The PayRuleSet to apply (loaded with DayRules+Tiers AND DayTypeRules+TimeBandRules)</param>
    /// <summary>
    /// Internal cache used by the all-workers Excel export so the per-site sheet
    /// generation and the Total sheet generation share a single computed pay-line dataset.
    /// </summary>
    private sealed class AllWorkersSiteCache
    {
        public Microting.eForm.Infrastructure.Data.Entities.Site Site { get; set; }
        public AssignedSite AssignedSite { get; set; }
        public PayRuleSet? PayRuleSet { get; set; }
        public List<TimePlanningWorkingHoursModel> TimePlannings { get; set; }
        public Dictionary<DateTime, List<PlanRegistrationPayLine>> PayLinesByDate { get; set; }
        /// <summary>Per-site mode-at-registration timeline (built once in the pre-pass).</summary>
        public OneMinuteModeTimeline OneMinuteTimeline { get; set; }
    }

    private sealed class DayOverviewRow
    {
        public string EmployeeNo { get; set; }
        public string WorkerName { get; set; }
        /// <summary>Sorted, comma-joined tag names of the row's site (empty when untagged).</summary>
        public string Tags { get; set; } = string.Empty;
        public DateTime Date { get; set; }
        public TimePlanningWorkingHoursModel Planning { get; set; }
        public bool UseOneMinuteIntervals { get; set; }
    }

    internal double? GetShiftTimeFraction(int? shift, DateTime? actualStamp, bool useOneMinuteIntervals)
    {
        if (useOneMinuteIntervals && actualStamp.HasValue)
        {
            return actualStamp.Value.TimeOfDay.TotalMinutes / 1440.0;
        }
        if (!shift.HasValue || shift.Value <= 0)
        {
            return null;
        }
        if (shift.Value == 289)
        {
            return 1.0; // 24:00 — end of day; renders as 00:00 under hh:mm (known minor edge)
        }
        return (shift.Value - 1) * 5 / 1440.0;
    }

    private Cell DayOverviewStringCell(int col, uint rowIdx, string value)
    {
        return new Cell
        {
            CellReference = $"{GetColumnLetter(col)}{rowIdx}",
            CellValue = new CellValue(value ?? string.Empty),
            DataType = CellValues.String
        };
    }

    private Cell DayOverviewNumberCell(int col, uint rowIdx, double value, uint? styleIndex)
    {
        var cell = new Cell
        {
            CellReference = $"{GetColumnLetter(col)}{rowIdx}",
            CellValue = new CellValue(value.ToString(CultureInfo.InvariantCulture)),
            DataType = CellValues.Number
        };
        if (styleIndex.HasValue)
        {
            cell.StyleIndex = styleIndex.Value;
        }
        return cell;
    }

    private Cell DayOverviewDateCell(int col, uint rowIdx, DateTime date)
    {
        return new Cell
        {
            CellReference = $"{GetColumnLetter(col)}{rowIdx}",
            CellValue = new CellValue(date.ToOADate().ToString(CultureInfo.InvariantCulture)),
            DataType = CellValues.Number,
            StyleIndex = (UInt32Value)5U // dd/mm/yyyy
        };
    }

    private Cell DayOverviewTimeCell(int col, uint rowIdx, double? fraction)
    {
        var cell = new Cell
        {
            CellReference = $"{GetColumnLetter(col)}{rowIdx}",
            DataType = CellValues.Number,
            StyleIndex = (UInt32Value)3U // hh:mm
        };
        if (fraction.HasValue)
        {
            cell.CellValue = new CellValue(fraction.Value.ToString(CultureInfo.InvariantCulture));
        }
        return cell;
    }

    private void BuildDayOverviewWorksheet(WorksheetPart worksheetPart, List<DayOverviewRow> rows, CultureInfo culture)
    {
        const int colCount = 22;
        var headers = new[]
        {
            Translations.Employee_no, Translations.Worker, Translations.Tags, Translations.DayOfWeek,
            Translations.Date, Translations.Week_number,
            Translations.Shift_1__start, Translations.Shift_1__end, Translations.Shift_1__pause,
            Translations.Shift_2__start, Translations.Shift_2__end, Translations.Shift_2__pause,
            Translations.Shift_3__start, Translations.Shift_3__end, Translations.Shift_3__pause,
            Translations.Shift_4__start, Translations.Shift_4__end, Translations.Shift_4__pause,
            Translations.Shift_5__start, Translations.Shift_5__end, Translations.Shift_5__pause,
            Translations.NettoHours
        };

        var worksheet = new Worksheet()
            { MCAttributes = new MarkupCompatibilityAttributes() { Ignorable = "x14ac xr xr2 xr3" } };
        worksheet.AddNamespaceDeclaration("r", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
        worksheet.AddNamespaceDeclaration("mc", "http://schemas.openxmlformats.org/markup-compatibility/2006");
        worksheet.AddNamespaceDeclaration("x14ac", "http://schemas.microsoft.com/office/spreadsheetml/2009/9/ac");
        worksheet.AddNamespaceDeclaration("xr", "http://schemas.microsoft.com/office/spreadsheetml/2014/revision");
        worksheet.AddNamespaceDeclaration("xr2", "http://schemas.microsoft.com/office/spreadsheetml/2015/revision2");
        worksheet.AddNamespaceDeclaration("xr3", "http://schemas.microsoft.com/office/spreadsheetml/2016/revision3");

        var sheetFormatProperties = new SheetFormatProperties() { DefaultRowHeight = 15D, DyDescent = 0.25D };

        var columns = new Columns();
        columns.Append(new Column() { Min = 1U, Max = 1U, Width = 18D, CustomWidth = true });
        columns.Append(new Column() { Min = 2U, Max = 2U, Width = 15D, CustomWidth = true });
        columns.Append(new Column() { Min = 3U, Max = 3U, Width = 15D, CustomWidth = true }); // Tags
        columns.Append(new Column() { Min = 4U, Max = 4U, Width = 10D, CustomWidth = true });
        columns.Append(new Column() { Min = 5U, Max = 5U, Width = 11D, CustomWidth = true });
        columns.Append(new Column() { Min = 6U, Max = 6U, Width = 8D, CustomWidth = true });
        columns.Append(new Column() { Min = 7U, Max = 21U, Width = 13.5D, CustomWidth = true });
        columns.Append(new Column() { Min = 22U, Max = 22U, Width = 12D, CustomWidth = true });

        var sheetData = new SheetData();

        var headerRow = new Row() { RowIndex = (UInt32Value)1U };
        for (int c = 0; c < colCount; c++)
        {
            headerRow.Append(new Cell
            {
                CellReference = $"{GetColumnLetter(c + 1)}1",
                CellValue = new CellValue(headers[c]),
                DataType = CellValues.String,
                StyleIndex = (UInt32Value)1U
            });
        }
        sheetData.Append(headerRow);

        uint rowIndex = 2;
        foreach (var row in rows)
        {
            var dataRow = new Row() { RowIndex = rowIndex };
            int c = 1;
            dataRow.Append(DayOverviewStringCell(c++, rowIndex, row.EmployeeNo));
            dataRow.Append(DayOverviewStringCell(c++, rowIndex, row.WorkerName));
            dataRow.Append(DayOverviewStringCell(c++, rowIndex, row.Tags));
            dataRow.Append(DayOverviewStringCell(c++, rowIndex, row.Date.ToString("dddd", culture)));
            dataRow.Append(DayOverviewDateCell(c++, rowIndex, row.Date));
            var weekNumber = culture.Calendar.GetWeekOfYear(row.Date, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
            dataRow.Append(DayOverviewNumberCell(c++, rowIndex, weekNumber, null));

            var p = row.Planning;
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift1Start, p.Start1StartedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift1Stop, p.Stop1StoppedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, PauseMinutesAsDayFraction(p.Shift1PauseMinutes, p.Shift1Pause, p.Pause1OverrideMinutes)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift2Start, p.Start2StartedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift2Stop, p.Stop2StoppedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, PauseMinutesAsDayFraction(p.Shift2PauseMinutes, p.Shift2Pause, p.Pause2OverrideMinutes)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift3Start, p.Start3StartedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift3Stop, p.Stop3StoppedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, PauseMinutesAsDayFraction(p.Shift3PauseMinutes, p.Shift3Pause, p.Pause3OverrideMinutes)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift4Start, p.Start4StartedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift4Stop, p.Stop4StoppedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, PauseMinutesAsDayFraction(p.Shift4PauseMinutes, p.Shift4Pause, p.Pause4OverrideMinutes)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift5Start, p.Start5StartedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, GetShiftTimeFraction(p.Shift5Stop, p.Stop5StoppedAt, row.UseOneMinuteIntervals)));
            dataRow.Append(DayOverviewTimeCell(c++, rowIndex, PauseMinutesAsDayFraction(p.Shift5PauseMinutes, p.Shift5Pause, p.Pause5OverrideMinutes)));

            var netto = p.NettoHoursOverrideActive ? p.NettoHoursOverride : p.NettoHours;
            dataRow.Append(DayOverviewNumberCell(c, rowIndex, netto, (UInt32Value)4U));

            sheetData.Append(dataRow);
            rowIndex++;
        }

        uint lastRow = rowIndex - 1; // header-only when no data => 1
        string reference = $"A1:{GetColumnLetter(colCount)}{lastRow}";

        var pageMargins = new PageMargins() { Left = 0.7D, Right = 0.7D, Top = 0.75D, Bottom = 0.75D, Header = 0.3D, Footer = 0.3D };

        worksheet.Append(sheetFormatProperties);
        worksheet.Append(columns);
        worksheet.Append(sheetData);
        worksheet.Append(pageMargins);

        var tableDefinitionPart = worksheetPart.AddNewPart<TableDefinitionPart>("rIdDayOverviewTable");
        var table = new Table()
        {
            Id = (UInt32Value)1U,
            Name = "DayOverview",
            DisplayName = "DayOverview",
            Reference = reference,
            TotalsRowShown = false
        };
        table.Append(new AutoFilter() { Reference = reference });
        var tableColumns = new TableColumns() { Count = (UInt32Value)(uint)colCount };
        for (uint tc = 1; tc <= colCount; tc++)
        {
            tableColumns.Append(new TableColumn() { Id = (UInt32Value)tc, Name = headers[tc - 1] });
        }
        table.Append(tableColumns);
        table.Append(new TableStyleInfo()
        {
            Name = "TableStyleMedium2",
            ShowFirstColumn = false,
            ShowLastColumn = false,
            ShowRowStripes = true,
            ShowColumnStripes = false
        });
        tableDefinitionPart.Table = table;

        var tableParts = new TableParts() { Count = (UInt32Value)1U };
        tableParts.Append(new TablePart() { Id = "rIdDayOverviewTable" });
        worksheet.Append(tableParts);

        worksheetPart.Worksheet = worksheet;
    }

    /// <summary>
    /// The pay rule set with its live day rules + tiers and day-type rules + time bands —
    /// everything <see cref="CalculatePayLinesForDay"/> reads. Null when <paramref name="payRuleSetId"/> is null.
    /// </summary>
    private async Task<PayRuleSet?> LoadPayRuleSetWithRulesAsync(int? payRuleSetId)
    {
        if (!payRuleSetId.HasValue)
        {
            return null;
        }

        return await dbContext.PayRuleSets
            .Include(p => p.DayRules.Where(d => d.WorkflowState != Constants.WorkflowStates.Removed))
            .ThenInclude(d => d.Tiers.Where(t => t.WorkflowState != Constants.WorkflowStates.Removed))
            .Include(p => p.DayTypeRules.Where(d => d.WorkflowState != Constants.WorkflowStates.Removed))
            .ThenInclude(d => d.TimeBandRules.Where(b => b.WorkflowState != Constants.WorkflowStates.Removed))
            .FirstOrDefaultAsync(p => p.Id == payRuleSetId.Value);
    }

    /// <summary>
    /// The pay lines of a period for the payroll push, computed exactly like the all-workers
    /// Excel export (pay rule set applied to netto, or to the netto override when active) plus
    /// one absence line per paid absence day (see <see cref="PayrollAbsenceLines"/>).
    /// Lines are merged per (registration, pay code) and zero-hour lines dropped. Sites outside
    /// the signed-in caller's scope are left out.
    /// </summary>
    public async Task<OperationDataResult<PayrollPayLineSet>> CalculatePayrollPayLines(
        IReadOnlyCollection<int> sdkSiteIds, DateTime periodStart, DateTime periodEnd)
    {
        try
        {
            var from = periodStart.Date;
            var to = periodEnd.Date;
            var core = await coreHelper.GetCore();
            await using var sdkContext = core.DbContextHelper.GetDbContext();
            var scope = await ResolveScopeAsync(sdkContext);
            if (scope.ErrorKey != null)
            {
                return new OperationDataResult<PayrollPayLineSet>(false, localizationService.GetString(scope.ErrorKey));
            }

            var scopedSiteIds = scope.Narrow(sdkSiteIds.Distinct().ToList());
            var result = new List<PayrollPayLine>();
            foreach (var siteId in scopedSiteIds)
            {
                // IndexUnscoped reads the SDK site with FirstAsync; a site gone from the SDK has no grid.
                if (!await sdkContext.Sites.AnyAsync(x => x.MicrotingUid == siteId))
                {
                    continue;
                }

                var assignedSite = await dbContext.AssignedSites
                    .AsNoTracking()
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync(x => x.SiteId == siteId);
                if (assignedSite == null)
                {
                    continue;
                }

                var payRuleSet = await LoadPayRuleSetWithRulesAsync(assignedSite.PayRuleSetId);

                // Unscoped: the caller's scope was applied to the whole site list above.
                var grid = await IndexUnscoped(new TimePlanningWorkingHoursRequestModel
                {
                    DateFrom = from,
                    DateTo = to,
                    SiteId = siteId
                });
                if (!grid.Success)
                {
                    return new OperationDataResult<PayrollPayLineSet>(false, grid.Message);
                }

                var registrations = await dbContext.PlanRegistrations
                    .AsNoTracking()
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.SdkSitId == siteId && x.Date >= from && x.Date <= to)
                    .ToDictionaryAsync(x => x.Id);

                // Only real registrations inside the period: the grid also carries the
                // carried-over previous day (Id 0) and placeholder days without a row.
                foreach (var day in grid.Model)
                {
                    if (day.Id is not > 0 || !registrations.TryGetValue(day.Id.Value, out var registration))
                    {
                        continue;
                    }

                    var nettoHours = day.NettoHoursOverrideActive ? day.NettoHoursOverride : day.NettoHours;
                    var totalSeconds = (int)(nettoHours * 3600);

                    var dayLines = CalculatePayLinesForDay(registration.Id, day.Date, day, totalSeconds, payRuleSet)
                        .Select(l => new PayrollPayLine(siteId, registration.Id, registration.Date, l.PayCode,
                            l.PayrollCode, l.HoursInSeconds))
                        .ToList();
                    var absence = PayrollAbsenceLines.ForRegistration(registration, totalSeconds);
                    if (absence != null)
                    {
                        dayLines.Add(absence);
                    }

                    result.AddRange(dayLines
                        .Where(l => !string.IsNullOrEmpty(l.PayCode))
                        .GroupBy(l => l.PayCode)
                        .Select(g => g.First() with { HoursInSeconds = g.Sum(l => l.HoursInSeconds) })
                        .Where(l => l.HoursInSeconds > 0));
                }
            }

            return new OperationDataResult<PayrollPayLineSet>(true, new PayrollPayLineSet(scopedSiteIds, result));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "CalculatePayrollPayLines: catch");
            return new OperationDataResult<PayrollPayLineSet>(false,
                localizationService.GetString("ErrorWhileObtainingPlannings"));
        }
    }

    internal static List<PlanRegistrationPayLine> CalculatePayLinesForDay(
        int planRegistrationId,
        DateTime date,
        TimePlanningWorkingHoursModel dayModel,
        int totalSeconds,
        PayRuleSet? payRuleSet)
    {
        if (payRuleSet == null)
        {
            return new List<PlanRegistrationPayLine>();
        }

        var calculatedAtUtc = DateTime.UtcNow;
        var dayCode = GetDayCodeForDate(date);

        // Does this rule set opt in to the sequential normal-time/overtime reading of
        // tier 1? Identity, not shape — see PayRuleSetLock.IsNormalTimeSplitPresetName
        // for why the shape test was wrong and which presets it wrongly caught.
        var usesNormalTimeSplit = PayRuleSetLock.IsNormalTimeSplitPresetName(payRuleSet.Name);

        // Grundlovsdag noon split. TryGetDayType returns false for GRUNDLOVSDAG, so the
        // day has no DayType to hang time bands on and this cannot be expressed in the
        // preset data — it is implemented here instead.
        if (usesNormalTimeSplit && dayCode == "GRUNDLOVSDAG")
        {
            var grundlovsdagLines = CalculateGrundlovsdagPayLines(
                planRegistrationId, dayModel, totalSeconds, payRuleSet, calculatedAtUtc);

            if (grundlovsdagLines != null)
            {
                return MapDefaultToNormal(MergeByPayCode(grundlovsdagLines));
            }
        }

        // Time-band path: if PayRuleSet defines time-band rules for the day type, use them.
        if (TryGetDayType(date, dayCode, out var dayType))
        {
            var hasTimeBandRule = payRuleSet.DayTypeRules?
                .Any(r => r.DayType == dayType
                    && r.TimeBandRules != null
                    && r.TimeBandRules.Any()) ?? false;

            if (hasTimeBandRule)
            {
                // WHY the split below: clock-time supplements (Saturday-afternoon
                // animal care, Sunday/holiday) are payable per § 50 stk. 4 d only
                // "For arbejde I NORMAL ARBEJDSTID". Minutes worked beyond the daily
                // norm are overtime and are paid by the overtime steps INSTEAD of the
                // supplement — never both. So normal time is attributed by clock
                // position (bands) and the overflow purely by duration (tiers 2..n).
                //
                // Before this, the routing was exclusive: any band for the day meant
                // the tiers never ran and every overtime minute was silently lost.
                var orderedTiers = payRuleSet.DayRules?
                    .SingleOrDefault(dr => dr.DayCode == dayCode)?
                    .Tiers?
                    .OrderBy(t => t.Order)
                    .ToList();

                // The split is OPT-IN BY RULE-SET IDENTITY (usesNormalTimeSplit), not by
                // rule-set shape. Reinterpreting tier 1 as a normal-time boundary is only
                // correct for the two § 50 praktikant presets; thirteen other preset/day
                // combinations have the same shape but encode tier 1 as a MIRROR of their
                // clock split, and reinterpreting those would award afternoon supplements
                // to morning-only Saturdays. See PayRuleSetLock.IsNormalTimeSplitPresetName.
                //
                // Every other rule set — and any opted-in day whose rule lacks a real
                // overtime progression (>1 tier with an explicit boundary on tier 1) —
                // falls through to the historical bands-only behaviour below, unchanged.
                //
                // AND THE NAME IS NOT ENOUGH ON ITS OWN. Preset definitions are
                // copy-at-create-time snapshots, so a customer who created this rule set
                // BEFORE the tiers were corrected still holds the OLD rows under the very
                // same name — e.g. the old Staldarbejde SATURDAY rule was
                // [21600 SAT_NORMAL, null SAT_ANIMAL_AFTERNOON], a MIRROR of the clock
                // bands rather than a normal-time boundary. Reading that as a boundary
                // truncates the bands at 21600 s and pays the overflow as
                // SAT_ANIMAL_AFTERNOON — a fixed kr/dag afternoon supplement — to a worker
                // who went home at noon. HasNormalTimeBoundaryShape therefore requires the
                // tiers to actually encode the corrected boundary + overtime progression;
                // stale rows fall through to the historical path untouched. A data
                // migration of those rows is the durable fix — see PayRuleSetLock.
                if (usesNormalTimeSplit
                    && orderedTiers is { Count: > 1 }
                    && PayRuleSetLock.HasNormalTimeBoundaryShape(orderedTiers)
                    && orderedTiers[0].UpToSeconds is { } normalSeconds)
                {
                    var bandSeconds = Math.Min(totalSeconds, normalSeconds);
                    var overtimeSeconds = Math.Max(0, totalSeconds - normalSeconds);

                    var splitResults = new List<PlanRegistrationPayLine>();

                    // Normal time keeps its clock position — the segments are
                    // truncated, not rescaled, so e.g. a Saturday shift straddling
                    // 12:00 still splits at 12:00.
                    foreach (var (start, stop) in EnumerateShiftSegmentsTruncated(dayModel, bandSeconds))
                    {
                        splitResults.AddRange(PayLineGenerator.GenerateTimeBandPayLines(
                            planRegistrationId, dayType, start, stop, payRuleSet, calculatedAtUtc));
                    }

                    if (overtimeSeconds > 0)
                    {
                        splitResults.AddRange(GenerateOvertimeTierPayLines(
                            planRegistrationId, orderedTiers, normalSeconds, overtimeSeconds,
                            payRuleSet, calculatedAtUtc));
                    }

                    return MapDefaultToNormal(MergeByPayCode(splitResults));
                }

                // Bands attribute WORKED time only: pause seconds are never paid.
                // An active netto override is the effective netto, so the bands
                // never pay more than it.
                var workedSegments = dayModel.NettoHoursOverrideActive
                    ? EnumerateShiftSegmentsTruncated(dayModel, totalSeconds)
                    : EnumerateWorkedSegments(dayModel);

                var bandResults = new List<PlanRegistrationPayLine>();
                foreach (var (start, stop) in workedSegments)
                {
                    bandResults.AddRange(PayLineGenerator.GenerateTimeBandPayLines(
                        planRegistrationId, dayType, start, stop, payRuleSet, calculatedAtUtc));
                }
                return MapDefaultToNormal(MergeByPayCode(bandResults));
            }
        }

        // Tier path: existing behavior — split totalSeconds across DayRule tiers.
        if (totalSeconds <= 0)
        {
            return new List<PlanRegistrationPayLine>();
        }

        return MapDefaultToNormal(PayLineGenerator.GeneratePayLines(
            planRegistrationId, dayCode, totalSeconds, payRuleSet, calculatedAtUtc));
    }

    /// <summary>
    /// The pause intervals of the day as non-overlapping, ascending seconds-of-day
    /// ranges. Built from the given raw intervals (one shift's, see
    /// <see cref="EnumerateShiftPauseIntervals"/>) and resolved with the same <see cref="ResolveShiftSeconds"/> rules as the shifts,
    /// so a pause running past midnight is clamped to end-of-day exactly as a shift is.
    ///
    /// Overlapping or duplicated pause rows are merged, so a second that is covered by
    /// two pause slots is only ever removed once.
    /// </summary>
    private static List<(int Start, int Stop)> BuildMergedPauseSegments(
        IEnumerable<(DateTime? Start, DateTime? Stop)> intervals)
    {
        var pauses = new List<(int Start, int Stop)>();

        foreach (var (start, stop) in intervals)
        {
            var resolved = ResolveShiftSeconds(start, stop);
            if (resolved.HasValue)
            {
                pauses.Add(resolved.Value);
            }
        }

        if (pauses.Count <= 1)
        {
            return pauses;
        }

        pauses.Sort((a, b) => a.Start.CompareTo(b.Start));

        var merged = new List<(int Start, int Stop)> { pauses[0] };
        for (var i = 1; i < pauses.Count; i++)
        {
            var last = merged[^1];
            var current = pauses[i];

            if (current.Start <= last.Stop)
            {
                merged[^1] = (last.Start, Math.Max(last.Stop, current.Stop));
            }
            else
            {
                merged.Add(current);
            }
        }

        return merged;
    }

    /// <summary>
    /// Yields the WORKED (netto) portions of the day as seconds-of-day ranges: the shift
    /// segments of <see cref="EnumerateShiftSegments"/> with each shift's canonical pause
    /// removed, so per shift the emitted seconds are exactly
    /// max(0, span - canonical pause) (<c>Shift{N}PauseMinutes</c>, i.e.
    /// <c>FlexChain.ComputeShiftPauseSeconds</c>: override, else stamps, else legacy id).
    ///
    /// The stamps only POSITION the pause, they never size it: a shift cuts its OWN
    /// stamps (<see cref="EnumerateShiftPauseIntervals"/>) and is then capped at its
    /// canonical netto, the remainder trimmed from the shift's end. With a
    /// Pause{N}OverrideMinutes the stamps are not cut at all (the override replaces
    /// them), so the whole override is trimmed from the end. A shift running past
    /// midnight is only cut, never capped: its span is clamped to this day while its
    /// pause may lie on the next one.
    ///
    /// WHY this exists: shift segments are GROSS (pauses included) while every seconds
    /// budget in the pay engine — <c>totalSeconds</c> comes straight from netto hours — is
    /// NETTO. Consuming a netto budget against gross segments charges pause time to the
    /// budget, which pulls the normal-time boundary earlier in the day and silently steals
    /// afternoon-supplement minutes from the worker.
    ///
    /// The emitted ranges keep their real clock positions, so band attribution is
    /// unaffected; only the pause seconds are removed.
    /// </summary>
    internal static IEnumerable<(int Start, int Stop)> EnumerateWorkedSegments(
        TimePlanningWorkingHoursModel dayModel)
    {
        foreach (var ((start, stop), shift, pauseSeconds, hasOverride, crossesMidnight) in EnumerateShifts(dayModel))
        {
            List<(int Start, int Stop)> pauses = hasOverride && !crossesMidnight
                ? []
                : BuildMergedPauseSegments(EnumerateShiftPauseIntervals(dayModel, shift));
            var worked = CutOutPauses(start, stop, pauses);
            if (!crossesMidnight)
            {
                worked = Truncate(worked, stop - start - pauseSeconds);
            }

            foreach (var segment in worked)
            {
                yield return segment;
            }
        }
    }

    /// <summary>The parts of one shift segment not covered by the merged pause segments.</summary>
    private static IEnumerable<(int Start, int Stop)> CutOutPauses(
        int start, int stop, List<(int Start, int Stop)> pauses)
    {
        var cursor = start;

        foreach (var (pauseStart, pauseStop) in pauses)
        {
            if (pauseStop <= cursor)
            {
                continue;
            }

            if (pauseStart >= stop)
            {
                break;
            }

            if (pauseStart > cursor)
            {
                yield return (cursor, pauseStart);
            }

            cursor = pauseStop;

            if (cursor >= stop)
            {
                break;
            }
        }

        if (cursor < stop)
        {
            yield return (cursor, stop);
        }
    }

    /// <summary>
    /// Yields only the first <paramref name="budgetSeconds"/> of the given ordered
    /// segments: the segment crossing the budget is split (its stop pulled back),
    /// later segments are dropped. Clock positions are kept, never rescaled.
    /// </summary>
    private static IEnumerable<(int Start, int Stop)> Truncate(
        IEnumerable<(int Start, int Stop)> segments, int budgetSeconds)
    {
        var remaining = budgetSeconds;

        foreach (var (start, stop) in segments)
        {
            if (remaining <= 0)
            {
                yield break;
            }

            var duration = stop - start;
            if (duration <= remaining)
            {
                remaining -= duration;
                yield return (start, stop);
            }
            else
            {
                yield return (start, start + remaining);
                yield break;
            }
        }
    }

    /// <summary>
    /// Walks <see cref="EnumerateWorkedSegments"/> in order and yields only the first
    /// <paramref name="budgetSeconds"/> of WORKED time. The segment that crosses the
    /// budget boundary is split (its stop is pulled back); later segments are dropped.
    ///
    /// WHY truncate rather than scale: the surviving seconds must keep their real
    /// clock position, because the time bands they are attributed against are defined
    /// in seconds-of-day (e.g. the Saturday 12:00 animal-care boundary).
    ///
    /// WHY worked and not gross segments: the budget handed in is derived from netto
    /// hours, so pause seconds must not consume it — see
    /// <see cref="EnumerateWorkedSegments"/>. Pause time is never emitted, so it can
    /// never be band-attributed as if it had been worked either.
    /// </summary>
    internal static IEnumerable<(int Start, int Stop)> EnumerateShiftSegmentsTruncated(
        TimePlanningWorkingHoursModel dayModel,
        int budgetSeconds)
        => Truncate(EnumerateWorkedSegments(dayModel), budgetSeconds);

    /// <summary>12:00 as a second-of-day — the Grundlovsdag half-day boundary (§ 29).</summary>
    private const int NoonSecondOfDay = 43200;

    /// <summary>
    /// Grundlovsdag (5 June) for the opted-in § 50 praktikant presets.
    ///
    /// § 29 makes it a half day: minutes before 12:00 are ordinary working time, minutes
    /// from 12:00 follow søgnehelligdag treatment. GRUNDLOVSDAG has no
    /// <see cref="DayType"/> (<see cref="TryGetDayType"/> returns false), so the split
    /// cannot be expressed as preset time bands and is applied here instead.
    ///
    /// PRECEDENCE — the two rules do not conflict, they compose, in this order:
    ///
    ///  1. THE NORMAL-TIME BOUNDARY WINS FIRST AND ABSOLUTELY. Only the first
    ///     <c>tier 1 UpToSeconds</c> (26640 s) of WORKED time is eligible for any
    ///     day-classification code at all. Everything beyond it is overtime and goes to
    ///     the GRUNDLOVSDAG tiers 2..n — exactly as on a banded day. Overtime minutes
    ///     never carry NORMAL nor the søgnehelligdag code, which is the same
    ///     "supplements only for arbejde i normal arbejdstid" rule as § 50 stk. 4 d.
    ///
    ///  2. WITHIN those normal-time seconds, the 12:00 split decides the code by CLOCK
    ///     POSITION: before noon → tier 1's pay code (ordinary working time, "NORMAL");
    ///     from noon → the preset's søgnehelligdag treatment.
    ///
    ///  3. "SØGNEHELLIGDAG TREATMENT" IS READ FROM THE PRESET'S OWN SUNDAY RULE rather
    ///     than hard-coded, because that is precisely what the phrase means — treat the
    ///     minute as if the day were a Sunday. Staldarbejde has an all-day Sunday band, so
    ///     afternoon minutes become ANIMAL_SUN_HOLIDAY. Andet arbejde has no Sunday bands,
    ///     so its SUNDAY tier ladder runs (first 7200 s OVERTIME_50, remainder
    ///     OVERTIME_80) over the afternoon normal-time seconds only, restarting at zero.
    ///
    /// Andet arbejde is the case worth spelling out: its afternoon ladder and the daily
    /// overtime overflow both emit OVERTIME_50/OVERTIME_80. That is addition, not a
    /// conflict — the two minute sets are disjoint by construction (step 1 partitions the
    /// day before step 2 ever runs), so MergeByPayCode simply sums them and the
    /// conservation invariant still holds.
    ///
    /// Returns null when the preset's GRUNDLOVSDAG rule does not describe a normal-time
    /// boundary followed by an overtime progression; the caller then falls through to the
    /// historical routing rather than inventing a boundary.
    /// </summary>
    private static List<PlanRegistrationPayLine>? CalculateGrundlovsdagPayLines(
        int planRegistrationId,
        TimePlanningWorkingHoursModel dayModel,
        int totalSeconds,
        PayRuleSet payRuleSet,
        DateTime calculatedAtUtc)
    {
        var orderedTiers = payRuleSet.DayRules?
            .SingleOrDefault(dr => dr.DayCode == "GRUNDLOVSDAG")?
            .Tiers?
            .OrderBy(t => t.Order)
            .ToList();

        // The name identifies the AGREEMENT, but the DB row may PREDATE the tier
        // correction: preset definitions are copy-at-create-time snapshots, so a customer
        // who created this rule set earlier still holds the old GRUNDLOVSDAG tiers under
        // the same name — Andet arbejde's were [7200 OVERTIME_50, null OVERTIME_80], a
        // plain Sunday-style ladder with no normal-time boundary in it at all. Reading
        // 7200 s as "normal time ends here" would move the noon split and shrink the
        // ordinary-working-time half of the day to two hours. HasNormalTimeBoundaryShape
        // confirms the tiers really encode the corrected boundary; when they do not we
        // return null and the caller keeps the historical routing. A data migration of the
        // stale rows is the durable fix — see PayRuleSetLock.
        if (orderedTiers is not { Count: > 1 }
            || !PayRuleSetLock.HasNormalTimeBoundaryShape(orderedTiers)
            || orderedTiers[0].UpToSeconds is not { } normalSeconds)
        {
            return null;
        }

        var result = new List<PlanRegistrationPayLine>();

        // Step 1: partition the day at the normal-time boundary.
        var normalTimeSeconds = Math.Min(totalSeconds, normalSeconds);
        var overtimeSeconds = Math.Max(0, totalSeconds - normalSeconds);

        // Step 2: split the normal-time seconds at 12:00 by real clock position.
        var morningTier = orderedTiers[0];
        var afternoonSegments = new List<(int Start, int Stop)>();

        foreach (var (start, stop) in EnumerateShiftSegmentsTruncated(dayModel, normalTimeSeconds))
        {
            var morningStop = Math.Min(stop, NoonSecondOfDay);
            if (morningStop > start)
            {
                result.Add(new PlanRegistrationPayLine
                {
                    PlanRegistrationId = planRegistrationId,
                    PayCode = morningTier.PayCode,
                    PayrollCode = morningTier.PayrollCode,
                    HoursInSeconds = morningStop - start,
                    Hours = (morningStop - start) / 3600.0,
                    PayRuleSetId = payRuleSet.Id,
                    CalculatedAt = calculatedAtUtc
                });
            }

            var afternoonStart = Math.Max(start, NoonSecondOfDay);
            if (stop > afternoonStart)
            {
                afternoonSegments.Add((afternoonStart, stop));
            }
        }

        // Step 3: the afternoon normal-time seconds get the preset's Sunday treatment.
        var afternoonSeconds = afternoonSegments.Sum(s => s.Stop - s.Start);
        if (afternoonSeconds > 0)
        {
            var hasSundayBands = payRuleSet.DayTypeRules?
                .Any(r => r.DayType == DayType.Sunday
                    && r.TimeBandRules != null
                    && r.TimeBandRules.Any()) ?? false;

            if (hasSundayBands)
            {
                foreach (var (start, stop) in afternoonSegments)
                {
                    result.AddRange(PayLineGenerator.GenerateTimeBandPayLines(
                        planRegistrationId, DayType.Sunday, start, stop, payRuleSet, calculatedAtUtc));
                }
            }
            else
            {
                result.AddRange(PayLineGenerator.GeneratePayLines(
                    planRegistrationId, "SUNDAY", afternoonSeconds, payRuleSet, calculatedAtUtc));
            }
        }

        // Step 1 (continued): everything past the boundary is plain overtime.
        if (overtimeSeconds > 0)
        {
            result.AddRange(GenerateOvertimeTierPayLines(
                planRegistrationId, orderedTiers, normalSeconds, overtimeSeconds,
                payRuleSet, calculatedAtUtc));
        }

        return result;
    }

    /// <summary>
    /// Attributes overtime seconds across the day rule's tiers FROM TIER 2 ONWARD,
    /// with the same cumulative-threshold semantics as
    /// <see cref="PayLineGenerator.GeneratePayLines"/>: each tier absorbs up to
    /// (UpToSeconds - cumulative) seconds, and a null UpToSeconds absorbs the rest.
    ///
    /// WHY here and not in the base generator: GeneratePayLines takes a whole
    /// PayRuleSet plus a day code and always starts at tier 1, so it cannot be asked
    /// for "tiers 2..n". Tier 1 is skipped because it has already been fully consumed
    /// by the normal-time bands (this method is only called when worked time exceeds
    /// the tier-1 boundary), hence <paramref name="cumulativeSeconds"/> starts at that
    /// boundary.
    /// </summary>
    private static List<PlanRegistrationPayLine> GenerateOvertimeTierPayLines(
        int planRegistrationId,
        IReadOnlyList<PayTierRule> orderedTiers,
        int cumulativeSeconds,
        int overtimeSeconds,
        PayRuleSet payRuleSet,
        DateTime calculatedAtUtc)
    {
        var result = new List<PlanRegistrationPayLine>();
        var remainingSeconds = overtimeSeconds;

        for (var i = 1; i < orderedTiers.Count; i++)
        {
            if (remainingSeconds <= 0)
            {
                break;
            }

            var tier = orderedTiers[i];

            int tierSeconds;
            if (tier.UpToSeconds.HasValue)
            {
                var tierCap = tier.UpToSeconds.Value - cumulativeSeconds;
                tierSeconds = Math.Min(remainingSeconds, tierCap);
            }
            else
            {
                tierSeconds = remainingSeconds;
            }

            if (tierSeconds > 0)
            {
                result.Add(new PlanRegistrationPayLine
                {
                    PlanRegistrationId = planRegistrationId,
                    PayCode = tier.PayCode,
                    PayrollCode = tier.PayrollCode,
                    HoursInSeconds = tierSeconds,
                    Hours = tierSeconds / 3600.0,
                    PayRuleSetId = payRuleSet.Id,
                    CalculatedAt = calculatedAtUtc
                });

                remainingSeconds -= tierSeconds;
                cumulativeSeconds += tierSeconds;
            }
        }

        return result;
    }

    /// <summary>
    /// Rewrites the base package's no-rule fallback pay code "DEFAULT" to "NORMAL".
    ///
    /// WHY here: <see cref="PayLineGenerator"/> emits "DEFAULT" when no PayDayRule /
    /// PayDayTypeRule matches the day, but the agreed semantics are that unmatched
    /// minutes are ordinary working time. The base package cannot be changed from this
    /// dev mode, so CalculatePayLinesForDay — the single exit point for pay-line
    /// calculation — applies the mapping. TODO: move this into PayLineGenerator at the
    /// next base release and drop this helper.
    /// Re-merges only when something was actually rewritten, so a day that produced
    /// both "NORMAL" and "DEFAULT" lines does not end up with two "NORMAL" rows.
    /// </summary>
    private static List<PlanRegistrationPayLine> MapDefaultToNormal(List<PlanRegistrationPayLine> lines)
    {
        var rewrote = false;

        foreach (var line in lines)
        {
            if (line.PayCode == "DEFAULT")
            {
                line.PayCode = "NORMAL";
                rewrote = true;
            }
        }

        return rewrote ? MergeByPayCode(lines) : lines;
    }
}