using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using TimePlanning.Pn.Models.PayrollExport;

namespace TimePlanning.Pn.Services.IntectPushService;

public interface IIntectPushService
{
    Task<OperationDataResult<IntectPushResultModel>> Push(DateTime periodStart, DateTime periodEnd, CancellationToken ct = default);
    Task<OperationResult> TestConnection(CancellationToken ct = default);
    Task<OperationDataResult<List<IntectEmployeeMatchModel>>> GetEmployeeMatches(CancellationToken ct = default);
    Task<OperationResult> UpdateEmployeeMatches(List<IntectEmployeeMatchUpdateModel> matches);
}
