// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;

namespace TimePlanning.Pn.Infrastructure.Models.PictureSnapshot;

public class PictureSnapshotCreateModel
{
    public int SdkSiteId { get; set; }
    public DateTime Date { get; set; }
    public string PictureHash { get; set; }
    public string RegistrationType { get; set; }
    public byte[] FileContent { get; set; }
    public string FileName { get; set; }
    public string FileHash { get; set; }
}
