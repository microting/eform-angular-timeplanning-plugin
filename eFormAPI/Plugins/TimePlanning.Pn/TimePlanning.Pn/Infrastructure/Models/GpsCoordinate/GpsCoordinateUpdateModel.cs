// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;

namespace TimePlanning.Pn.Infrastructure.Models.GpsCoordinate;

public class GpsCoordinateUpdateModel
{
    public int Id { get; set; }
    public int SdkSiteId { get; set; }
    public DateTime Date { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string RegistrationType { get; set; }
}
