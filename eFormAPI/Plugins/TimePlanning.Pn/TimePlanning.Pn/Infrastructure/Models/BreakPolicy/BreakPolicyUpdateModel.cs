// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.BreakPolicy;

using System.Collections.Generic;

/// <summary>
/// Model for updating an existing break policy
/// </summary>
public class BreakPolicyUpdateModel
{
    public string Name { get; set; }
    public string Description { get; set; }
    public List<BreakPolicyRuleModel> BreakPolicyRules { get; set; } = new List<BreakPolicyRuleModel>();
}
