// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.ContentHandover;

using System;

public class ContentHandoverRequestModel
{
    public int Id { get; set; }
    public int FromSdkSitId { get; set; }
    public int ToSdkSitId { get; set; }
    public DateTime Date { get; set; }
    public int FromPlanRegistrationId { get; set; }
    public int ToPlanRegistrationId { get; set; }
    public string Status { get; set; } = null!;
    public DateTime RequestedAtUtc { get; set; }
    public DateTime? RespondedAtUtc { get; set; }
    public string? RequestComment { get; set; }
    public string? DecisionComment { get; set; }
    public int? ShiftIndex { get; set; }
    public int? ShiftStartTime { get; set; }
    public int? ShiftEndTime { get; set; }
    public string? FromWorkerName { get; set; }
    public string? ToWorkerName { get; set; }
}
