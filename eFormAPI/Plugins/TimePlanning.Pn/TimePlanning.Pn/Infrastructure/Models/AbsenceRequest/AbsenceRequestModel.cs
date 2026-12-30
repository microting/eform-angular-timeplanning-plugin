// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.AbsenceRequest;

using System;
using System.Collections.Generic;

public class AbsenceRequestModel
{
    public int Id { get; set; }
    public int RequestedBySdkSitId { get; set; }
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }
    public string Status { get; set; } = null!;
    public DateTime RequestedAtUtc { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public int? DecidedBySdkSitId { get; set; }
    public string? RequestComment { get; set; }
    public string? DecisionComment { get; set; }
    public List<AbsenceRequestDayModel> Days { get; set; } = [];
    public string? RequestedByWorkerName { get; set; }
    public string? DecidedByWorkerName { get; set; }
}
