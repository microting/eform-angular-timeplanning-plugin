// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ContentHandover;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.ContentHandoverService;

[Route("api/time-planning-pn")]
public class ContentHandoverController(IContentHandoverService contentHandoverService) : Controller
{
    private readonly IContentHandoverService _contentHandoverService = contentHandoverService;

    [HttpPost]
    [Route("plan-registrations/{id}/handover-requests")]
    public async Task<OperationDataResult<System.Collections.Generic.List<ContentHandoverRequestModel>>> Create(
        int id,
        [FromBody] ContentHandoverRequestCreateModel model)
    {
        return await _contentHandoverService.CreateAsync(id, model);
    }

    [HttpPost]
    [Route("handover-requests/{id}/accept")]
    public async Task<OperationResult> Accept(int id, [FromBody] ContentHandoverDecisionModel model)
    {
        // Caller's SDK site is derived from the JWT inside the service.
        return await _contentHandoverService.AcceptAsync(id, model);
    }

    [HttpPost]
    [Route("handover-requests/{id}/reject")]
    public async Task<OperationResult> Reject(int id, [FromBody] ContentHandoverDecisionModel model)
    {
        // Caller's SDK site is derived from the JWT inside the service.
        return await _contentHandoverService.RejectAsync(id, model);
    }

    [HttpPost]
    [Route("handover-requests/{id}/cancel")]
    public async Task<OperationResult> Cancel(int id)
    {
        // Caller's SDK site is derived from the JWT inside the service.
        return await _contentHandoverService.CancelAsync(id);
    }

    [HttpGet]
    [Route("handover-requests/inbox")]
    public async Task<OperationDataResult<List<ContentHandoverRequestModel>>> GetInbox()
    {
        // Caller's SDK site is derived from the JWT inside the service.
        return await _contentHandoverService.GetInboxAsync();
    }

    [HttpGet]
    [Route("handover-requests/mine")]
    public async Task<OperationDataResult<List<ContentHandoverRequestModel>>> GetMine()
    {
        // Caller's SDK site is derived from the JWT inside the service.
        return await _contentHandoverService.GetMineAsync();
    }

    [HttpGet]
    [Authorize(Roles = EformRole.Admin)]
    [Route("handover-requests/all")]
    public async Task<OperationDataResult<List<ContentHandoverRequestModel>>> GetAll(
        string? status, string? fromDate, string? toDate, int? sdkSiteId,
        int page = 0, int pageSize = 100)
    {
        return await _contentHandoverService.GetAllAsync(status, fromDate, toDate, sdkSiteId, page, pageSize);
    }
}
