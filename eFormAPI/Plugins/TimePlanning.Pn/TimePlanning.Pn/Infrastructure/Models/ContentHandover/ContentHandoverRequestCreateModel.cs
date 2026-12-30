// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.ContentHandover;

using System.Collections.Generic;

public class ContentHandoverRequestCreateModel
{
    public int ToSdkSitId { get; set; }
    public string? RequestComment { get; set; }
    public List<int> ShiftIndices { get; set; } = new();
}
