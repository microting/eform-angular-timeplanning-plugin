// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.BreakPolicy;

using System.Collections.Generic;

/// <summary>
/// Model for list of break policies with pagination
/// </summary>
public class BreakPoliciesListModel
{
    public int Total { get; set; }
    public List<BreakPolicySimpleModel> BreakPolicies { get; set; }
}
