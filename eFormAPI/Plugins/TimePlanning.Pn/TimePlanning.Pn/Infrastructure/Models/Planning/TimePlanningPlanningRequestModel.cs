// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.Planning;

using System;
using System.Collections.Generic;

/// <summary>
/// Class TimePlanningPlanningRequestModel.
/// </summary>
public class TimePlanningPlanningRequestModel
{
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public int? SiteId { get; set; }
    public bool IsSortDsc { get; set; }
    public string Sort { get; set; }
    public bool ShowResignedSites { get; set; }
    public List<int> TagIds { get; set; }
}