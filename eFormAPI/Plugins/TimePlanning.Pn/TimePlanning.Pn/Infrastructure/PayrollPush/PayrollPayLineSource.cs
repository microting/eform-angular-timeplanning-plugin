#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using TimePlanning.Pn.Services.TimePlanningWorkingHoursService;

namespace TimePlanning.Pn.Infrastructure.PayrollPush;

/// <summary>
/// Delegates to <see cref="ITimePlanningWorkingHoursService.CalculatePayrollPayLines"/>, which owns
/// the netto/override and pay-rule logic, so the push and the Excel export never drift apart.
/// </summary>
public sealed class PayrollPayLineSource(ITimePlanningWorkingHoursService workingHoursService) : IPayrollPayLineSource
{
    public Task<OperationDataResult<PayrollPayLineSet>> GetLinesAsync(
        IReadOnlyCollection<int> sdkSiteIds, DateTime periodStart, DateTime periodEnd) =>
        workingHoursService.CalculatePayrollPayLines(sdkSiteIds, periodStart, periodEnd);
}
