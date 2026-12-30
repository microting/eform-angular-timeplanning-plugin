// Copyright (c) 2007 - 2025 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.Planning;

using System;
using System.Collections.Generic;

public class PlanRegistrationVersionModel
{
    public int Version { get; set; }
    public DateTime UpdatedAt { get; set; }
    public int? UpdatedByUserId { get; set; }
    public string UpdatedByUserName { get; set; }
    public List<FieldChange> Changes { get; set; } = [];
}

public class FieldChange
{
    public string FieldName { get; set; }
    public string FromValue { get; set; }
    public string ToValue { get; set; }
    public string FieldType { get; set; } // "standard", "gps", "snapshot"
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string PictureHash { get; set; }
    public string RegistrationType { get; set; }
}
