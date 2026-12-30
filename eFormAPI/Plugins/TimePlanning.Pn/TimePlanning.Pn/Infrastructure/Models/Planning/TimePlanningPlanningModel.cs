// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

namespace TimePlanning.Pn.Infrastructure.Models.Planning;

public class TimePlanningPlanningModel
{
    public int SiteId { get; set; }
    public string SiteName { get; set; }
    public string AvatarUrl { get; set; }
    public int PlannedHours { get; set; }
    public int PlannedMinutes { get; set; }
    public int CurrentWorkedHours { get; set; }
    public int CurrentWorkedMinutes { get; set; }
    public int PercentageCompleted { get; set; }
    public string SoftwareVersion { get; set; }
    public string DeviceModel { get; set; }
    public string DeviceManufacturer { get; set; }
    public bool SoftwareVersionIsValid { get; set; }
    /// <summary>
    /// Phase 4: per-row mirror of <c>AssignedSite.UseOneMinuteIntervals</c>.
    /// The web admin plannings table reads this to decide whether to display
    /// actual stamps (<c>start1StartedAt</c> etc.) at <c>HH:mm:ss</c> rather
    /// than the legacy <c>HH:mm</c>. Default <c>false</c> preserves byte-
    /// identical behavior on rows whose site has the flag off.
    /// </summary>
    public bool UseOneMinuteIntervals { get; set; }
    /// <summary>
    /// SDK site tags ({Id, Name}) for the row's site — the same tags the
    /// dashboard's Etiketter filter operates on. Empty list when the site
    /// has no tags.
    /// </summary>
    public List<CommonDictionaryModel> Tags { get; set; }
    /// <summary>
    /// Per-row mirror of <c>AssignedSite.PayRuleSetId</c>; null when the site
    /// has no pay rule set selected.
    /// </summary>
    public int? PayRuleSetId { get; set; }
    /// <summary>
    /// Resolved <c>PayRuleSet.Name</c> for <see cref="PayRuleSetId"/>; null
    /// when no pay rule set is selected (or the referenced set no longer exists).
    /// </summary>
    public string PayRuleSetName { get; set; }
    // Per-row mirrors of the AssignedSite time-registration settings that the
    // dashboard's settings icon strip renders (same source as UseOneMinuteIntervals).
    public bool UsePunchClock { get; set; }
    public bool AllowAcceptOfPlannedHours { get; set; }
    public bool AllowPersonalTimeRegistration { get; set; }
    public bool OverMidnight { get; set; }
    public bool AutoBreakCalculationActive { get; set; }
    public bool ThirdShiftActive { get; set; }
    public bool FourthShiftActive { get; set; }
    public bool FifthShiftActive { get; set; }
    /// <summary>The worker's newest reconciled day -- every day at or before this
    /// is locked, and only this day can be unlocked. Null when nothing is
    /// reconciled. Sent once per row so the client compares dates instead of
    /// scanning cells.</summary>
    public DateTime? LockedThrough { get; set; }
    public List<TimePlanningPlanningPrDayModel> PlanningPrDayModels { get; set; }
}