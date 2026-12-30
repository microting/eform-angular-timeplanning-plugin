// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.BreakPolicy;

/// <summary>
/// Request model for break policies list with pagination
/// </summary>
public class BreakPoliciesRequestModel
{
    public int Offset { get; set; }
    public int PageSize { get; set; } = 30;
}
