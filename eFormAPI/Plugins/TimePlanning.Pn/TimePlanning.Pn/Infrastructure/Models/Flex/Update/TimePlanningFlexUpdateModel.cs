// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.Flex.Update;

using System;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

public class TimePlanningFlexUpdateModel
{
    public DateTime Date { get; set; }

    public CommonDictionaryModel Worker { get; set; }

    public double SumFlexStart { get; set; }

    public double SumFlexEnd { get; set; }

    public double PaidOutFlex { get; set; }

    public string CommentOffice { get; set; }

    public string CommentOfficeAll { get; set; }
}