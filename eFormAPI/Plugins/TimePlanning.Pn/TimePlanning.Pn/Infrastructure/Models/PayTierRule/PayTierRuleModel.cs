// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.PayTierRule;

public class PayTierRuleModel
{
    public int? Id { get; set; }  // Changed to nullable to accept null from Angular for new entities
    public int PayDayRuleId { get; set; }
    public int Order { get; set; }
    public int? UpToSeconds { get; set; }
    public string PayCode { get; set; }
}
