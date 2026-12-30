// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.Settings;

using System.Collections.Generic;

public class TimePlanningSettingsModel
{
    public string GoogleSheetId { get; set; }
    public int MondayBreakMinutesDivider { get; set; }
    public int MondayBreakMinutesPrDivider { get; set; }
    public int TuesdayBreakMinutesDivider { get; set; }
    public int TuesdayBreakMinutesPrDivider { get; set; }
    public int WednesdayBreakMinutesDivider { get; set; }
    public int WednesdayBreakMinutesPrDivider { get; set; }
    public int ThursdayBreakMinutesDivider { get; set; }
    public int ThursdayBreakMinutesPrDivider { get; set; }
    public int FridayBreakMinutesDivider { get; set; }
    public int FridayBreakMinutesPrDivider { get; set; }
    public int SaturdayBreakMinutesDivider { get; set; }
    public int SaturdayBreakMinutesPrDivider { get; set; }
    public int SundayBreakMinutesDivider { get; set; }
    public int SundayBreakMinutesPrDivider { get; set; }
    public bool AutoBreakCalculationActive { get; set; }
    public bool ForceLoadAllPlanningsFromGoogleSheet { get; set; }
    public int MondayBreakMinutesUpperLimit { get; set; }
    public int TuesdayBreakMinutesUpperLimit { get; set; }
    public int WednesdayBreakMinutesUpperLimit { get; set; }
    public int ThursdayBreakMinutesUpperLimit { get; set; }
    public int FridayBreakMinutesUpperLimit { get; set; }
    public int SaturdayBreakMinutesUpperLimit { get; set; }
    public int SundayBreakMinutesUpperLimit { get; set; }
    public int DayOfPayment { get; set; }
    public bool ShowCalculationsAsNumber { get; set; }
    public bool DaysBackInTimeAllowedEditingEnabled { get; set; } = false;
    public int DaysBackInTimeAllowedEditing { get; set; } = 2;
    public bool GpsEnabled { get; set; }
    public bool SnapshotEnabled { get; set; }
}