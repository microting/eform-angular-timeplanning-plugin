// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.PayTimeBandRule;

public class PayTimeBandRulesRequestModel
{
    public int Offset { get; set; }
    public int PageSize { get; set; } = 30;
    public int? PayDayTypeRuleId { get; set; } // Optional filter by PayDayTypeRule
}
