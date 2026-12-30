// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.BreakPolicyService;

using System.Threading.Tasks;
using Infrastructure.Models.BreakPolicy;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

/// <summary>
/// Service interface for break policy operations
/// </summary>
public interface IBreakPolicyService
{
    Task<OperationDataResult<BreakPoliciesListModel>> Index(BreakPoliciesRequestModel requestModel);
    Task<OperationDataResult<BreakPolicyModel>> Read(int id);
    Task<OperationResult> Create(BreakPolicyCreateModel model);
    Task<OperationResult> Update(int id, BreakPolicyUpdateModel model);
    Task<OperationResult> Delete(int id);
}
