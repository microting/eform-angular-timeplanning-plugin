// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.WorkingHours.Index;

using System;

/// <summary>
/// TimePlanningWorkingHoursRequestModel
/// </summary>
public class TimePlanningWorkingHoursRequestModel
{
    public int SiteId { get; set; }

    public DateTime DateFrom { get; set; }

    public DateTime DateTo { get; set; }
}