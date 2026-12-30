// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.WorkingHours.Index;

using System;

/// <summary>
/// TimePlanningWorkingHoursModel
/// </summary>
public class TimePlanningWorkingHourSimpleModel
{
    public string Date { get; set; } = null!;
    public string YesterDay { get; set; } = null!;
    public string Worker { get; set; } = null!;
    public string PlanText { get; set; } = null!;
    public double PlanHours { get; set; }
    public double NettoHours { get; set; }
    public double FlexHours { get; set; }
    public string SumFlexStart { get; set; } = null!;
    public string SumFlexEnd { get; set; } = null!;
    public double PaidOutFlex { get; set; }
    public string Message { get; set; } = null!;
    public string CommentWorker { get; set; } = null!;
    public string CommentOffice { get; set; } = null!;
    public string? Start1StartedAt { get; set; }
    public string? Stop1StoppedAt { get; set; }
    public string? Pause1StartedAt { get; set; }
    public string? Pause1StoppedAt { get; set; }
    public string? Pause1TotalTime { get; set; }
    public string? Start2StartedAt { get; set; }
    public string? Stop2StoppedAt { get; set; }
    public string? Pause2StartedAt { get; set; }
    public string? Pause2StoppedAt { get; set; }
    public string? Pause2TotalTime { get; set; }
}