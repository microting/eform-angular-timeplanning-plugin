// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.AbsenceRequest;

public class AbsenceRequestDecisionModel
{
    /// <summary>
    /// Ignored: the deciding manager is the authenticated caller. Kept so
    /// existing clients (web, flutter-time gRPC) can keep sending it.
    /// </summary>
    public int ManagerSdkSitId { get; set; }
    public string? DecisionComment { get; set; }
}
