// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.PayTimeBandRuleService;

using System.Threading.Tasks;
using Infrastructure.Models.PayTimeBandRule;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface IPayTimeBandRuleService
{
    Task<OperationDataResult<PayTimeBandRulesListModel>> Index(PayTimeBandRulesRequestModel requestModel);
    Task<OperationDataResult<PayTimeBandRuleModel>> Read(int id);
    Task<OperationResult> Create(PayTimeBandRuleCreateModel model);
    Task<OperationResult> Update(int id, PayTimeBandRuleUpdateModel model);
    Task<OperationResult> Delete(int id);
}
