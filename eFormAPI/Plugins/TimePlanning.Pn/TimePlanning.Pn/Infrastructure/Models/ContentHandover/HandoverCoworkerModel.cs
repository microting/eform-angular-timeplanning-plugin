// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.ContentHandover;

public class HandoverCoworkerModel
{
    public int SdkSiteId { get; set; }
    public string SiteName { get; set; } = string.Empty;
    public int PlanRegistrationId { get; set; }
}
