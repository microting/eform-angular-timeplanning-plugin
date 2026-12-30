// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.BreakPolicy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BreakPolicyService;

/// <summary>
/// Controller for break policy CRUD operations
/// </summary>
[Authorize]
[Route("api/time-planning-pn/break-policies")]
public class BreakPolicyController : Controller
{
    private readonly IBreakPolicyService _breakPolicyService;

    public BreakPolicyController(IBreakPolicyService breakPolicyService)
    {
        _breakPolicyService = breakPolicyService;
    }

    [HttpGet]
    [Authorize(Roles = EformRole.Admin)]
    public async Task<OperationDataResult<BreakPoliciesListModel>> Index(
        [FromQuery] BreakPoliciesRequestModel requestModel)
    {
        return await _breakPolicyService.Index(requestModel);
    }

    [HttpGet("{id}")]
    [Authorize(Roles = EformRole.Admin)]
    public async Task<OperationDataResult<BreakPolicyModel>> Read(int id)
    {
        return await _breakPolicyService.Read(id);
    }

    [HttpPost]
    [Authorize(Roles = EformRole.Admin)]
    public async Task<OperationResult> Create([FromBody] BreakPolicyCreateModel model)
    {
        return await _breakPolicyService.Create(model);
    }

    [HttpPut("{id}")]
    [Authorize(Roles = EformRole.Admin)]
    public async Task<OperationResult> Update(int id, [FromBody] BreakPolicyUpdateModel model)
    {
        return await _breakPolicyService.Update(id, model);
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = EformRole.Admin)]
    public async Task<OperationResult> Delete(int id)
    {
        return await _breakPolicyService.Delete(id);
    }
}
