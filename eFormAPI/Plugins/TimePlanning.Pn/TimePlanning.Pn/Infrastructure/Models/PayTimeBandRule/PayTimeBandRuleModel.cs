// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.PayTimeBandRule;

public class PayTimeBandRuleModel
{
    public int? Id { get; set; }
    public int PayDayTypeRuleId { get; set; }
    public int StartSecondOfDay { get; set; }
    public int EndSecondOfDay { get; set; }
    public string PayCode { get; set; }
    public int Priority { get; set; }
}