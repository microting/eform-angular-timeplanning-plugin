using System;
using System.Collections.Generic;

namespace TimePlanning.Pn.Models.PayrollExport;

public class IntectPushResultModel
{
    public int Sent { get; set; }
    public int Updated { get; set; }
    public int Deleted { get; set; }
    public int Unchanged { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    /// <summary>Ordered by WorkerName, Date, PayCode.</summary>
    public List<IntectPushLineModel> Lines { get; set; } = new();
}

public class IntectPushLineModel
{
    public int SdkSiteId { get; set; }
    public string WorkerName { get; set; }
    public DateTime Date { get; set; }
    public string PayCode { get; set; }
    public decimal Hours { get; set; }
    /// <summary>One of <see cref="IntectPushOutcome"/>.</summary>
    public string Outcome { get; set; }
    public string Reason { get; set; }
}

public static class IntectPushOutcome
{
    public const string Sent = "Sent";
    public const string Updated = "Updated";
    public const string Deleted = "Deleted";
    public const string Unchanged = "Unchanged";
    public const string Skipped = "Skipped";
    public const string Failed = "Failed";
}
