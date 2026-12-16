#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace TimePlanning.Pn.Infrastructure.PayrollPush;

/// <summary>
/// One pay line of one registration, computed in memory for a payroll push.
/// At most one line per (PlanRegistrationId, PayCode).
/// </summary>
public sealed record PayrollPayLine(
    int SdkSiteId,
    int PlanRegistrationId,
    DateTime Date,
    string PayCode,
    string? PayrollCode,
    int HoursInSeconds)
{
    /// <summary>The code matched against the payroll system's types: PayrollCode, else PayCode.</summary>
    public string MappingKey => PayrollCode ?? PayCode;
}

/// <summary>
/// A period's pay lines plus the SDK sites they were computed for: the requested sites narrowed to
/// the signed-in caller's scope. Only those sites may have their transfer-log rows acted on.
/// </summary>
public sealed record PayrollPayLineSet(IReadOnlyCollection<int> SdkSiteIds, List<PayrollPayLine> Lines);

/// <summary>
/// Supplies the pay lines of a period, computed the same way the Excel export computes them
/// (pay rule set + netto or netto override), plus absence lines.
/// </summary>
public interface IPayrollPayLineSource
{
    Task<OperationDataResult<PayrollPayLineSet>> GetLinesAsync(
        IReadOnlyCollection<int> sdkSiteIds, DateTime periodStart, DateTime periodEnd);
}
