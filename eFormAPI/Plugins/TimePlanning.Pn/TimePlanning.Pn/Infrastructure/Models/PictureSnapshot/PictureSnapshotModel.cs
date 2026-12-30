// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.PictureSnapshot;

public class PictureSnapshotModel
{
    public int Id { get; set; }
    public int PlanRegistrationId { get; set; }
    public string PictureHash { get; set; }
    public string RegistrationType { get; set; }
    public string FileUrl { get; set; }
}
