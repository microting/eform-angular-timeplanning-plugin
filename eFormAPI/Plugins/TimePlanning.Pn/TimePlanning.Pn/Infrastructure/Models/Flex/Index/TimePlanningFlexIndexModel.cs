// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.Flex.Index;

using System;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

/// <summary>
/// TimePlanningFlexIndexModel
/// </summary>
public class TimePlanningFlexIndexModel
{
    public int SdkSiteId { get; set; }
    public DateTime Date { get; set; }
    public CommonDictionaryModel Worker { get; set; }
    public double SumFlex { get; set; }
    public double PaidOutFlex { get; set; }
    public string CommentOffice { get; set; }
}