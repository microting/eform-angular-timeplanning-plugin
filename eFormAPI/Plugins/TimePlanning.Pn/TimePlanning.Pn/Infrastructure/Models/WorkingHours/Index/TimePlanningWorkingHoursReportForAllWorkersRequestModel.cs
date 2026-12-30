// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.WorkingHours.Index;

using System;
using System.Collections.Generic;

public class TimePlanningWorkingHoursReportForAllWorkersRequestModel
{
    public DateTime DateFrom { get; set; }

    public DateTime DateTo { get; set; }

    /// <summary>SDK site tags to narrow the export to. Empty means no filter —
    /// the same contract the planning grid's Etiketter filter uses, so an export
    /// started from an unfiltered grid still covers every worker.</summary>
    public List<int> TagIds { get; set; } = new();
}