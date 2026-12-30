// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.Planning;

using System;

public class TimePlanningPlanningUpdateModel
{
    public int SiteId { get; set; }
    public DateTime Date { get; set; }
    public string PlanText { get; set; }
    public double PlanHours { get; set; }
    public int? Message { get; set; }
}