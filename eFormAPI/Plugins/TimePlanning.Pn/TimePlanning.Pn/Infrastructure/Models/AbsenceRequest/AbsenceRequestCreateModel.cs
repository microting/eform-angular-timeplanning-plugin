// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.AbsenceRequest;

using System;

public class AbsenceRequestCreateModel
{
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }
    public int MessageId { get; set; }
    public string? RequestComment { get; set; }
}
