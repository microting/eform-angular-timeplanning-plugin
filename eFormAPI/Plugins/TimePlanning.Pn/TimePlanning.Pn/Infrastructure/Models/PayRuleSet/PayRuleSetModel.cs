// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.PayRuleSet;

using System.Collections.Generic;
using TimePlanning.Pn.Infrastructure.Models.PayDayTypeRule;

/// <summary>
/// Full pay rule set model with nested day rules
/// </summary>
public class PayRuleSetModel
{
    public int Id { get; set; }
    public string Name { get; set; }
    public List<PayDayRuleModel> PayDayRules { get; set; }
    public List<PayDayTypeRuleModel> PayDayTypeRules { get; set; }
}