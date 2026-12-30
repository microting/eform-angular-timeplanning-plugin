// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.WorkingHours.UpdateCreate;

using System.Collections.Generic;
using Index;

public class TimePlanningWorkingHoursUpdateCreateModel
{
    public int SiteId { get; set; }

    public List<TimePlanningWorkingHoursModel> Plannings { get; set; }
        = new();
}