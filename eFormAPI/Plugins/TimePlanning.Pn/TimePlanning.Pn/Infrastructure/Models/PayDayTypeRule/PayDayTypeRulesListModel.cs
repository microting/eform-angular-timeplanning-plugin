// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.PayDayTypeRule;

using System.Collections.Generic;

public class PayDayTypeRulesListModel
{
    public int Total { get; set; }
    public List<PayDayTypeRuleSimpleModel> PayDayTypeRules { get; set; }
}
