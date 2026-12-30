// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.PayRuleSet;

using System.Collections.Generic;
using PayTierRule;

/// <summary>
/// Day-specific pay rule model (nested in PayRuleSet)
/// </summary>
public class PayDayRuleModel
{
    public int? Id { get; set; }  // Changed to nullable to accept null from Angular for new entities
    public int PayRuleSetId { get; set; }
    public string DayCode { get; set; } // SUNDAY, SATURDAY, WEEKDAY, HOLIDAY, GRUNDLOVSDAG
    public List<PayTierRuleModel> PayTierRules { get; set; } = new List<PayTierRuleModel>();
}
