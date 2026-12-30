// Copyright (c) 2007 - 2025 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.Planning;

using System.Collections.Generic;

public class PlanRegistrationVersionHistoryModel
{
    public int PlanRegistrationId { get; set; }
    public bool GpsEnabled { get; set; }
    public bool SnapshotEnabled { get; set; }
    public List<PlanRegistrationVersionModel> Versions { get; set; } = [];
}
