// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Models.BreakPolicy;

/// <summary>
/// Represents a day-of-week specific break policy rule
/// </summary>
public class BreakPolicyRuleModel
{
    public int? Id { get; set; }
    public int? BreakPolicyId { get; set; }
    
    /// <summary>
    /// Day of week (0-6: Sunday-Saturday)
    /// </summary>
    public int DayOfWeek { get; set; }
    
    /// <summary>
    /// Paid break time in minutes per day
    /// </summary>
    public int PaidBreakMinutes { get; set; }
    
    /// <summary>
    /// Unpaid break time in minutes per day
    /// </summary>
    public int UnpaidBreakMinutes { get; set; }
}
