// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.AbsenceRequest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.AbsenceRequestService;

[Route("api/time-planning-pn/absence-requests")]
public class AbsenceRequestsController(IAbsenceRequestService absenceRequestService) : Controller
{
    private readonly IAbsenceRequestService _absenceRequestService = absenceRequestService;

    [HttpPost]
    public async Task<OperationDataResult<AbsenceRequestModel>> Create([FromBody] AbsenceRequestCreateModel model)
    {
        return await _absenceRequestService.CreateAsync(model);
    }

    [HttpPost]
    [Route("{id}/approve")]
    public async Task<OperationResult> Approve(int id, [FromBody] AbsenceRequestDecisionModel model)
    {
        // The web: an administrator may decide for any worker (the app may not).
        return await _absenceRequestService.ApproveAsync(id, model, adminMayDecide: true);
    }

    [HttpPost]
    [Route("{id}/reject")]
    public async Task<OperationResult> Reject(int id, [FromBody] AbsenceRequestDecisionModel model)
    {
        return await _absenceRequestService.RejectAsync(id, model, adminMayDecide: true);
    }

    [HttpPost]
    [Route("{id}/cancel")]
    public async Task<OperationResult> Cancel(int id)
    {
        // A body sent by older clients is ignored; the requester comes from the JWT.
        return await _absenceRequestService.CancelAsync(id);
    }

    [HttpGet]
    [Route("inbox")]
    public async Task<OperationDataResult<List<AbsenceRequestModel>>> GetInbox()
    {
        // Caller's SDK site is derived from the JWT inside the service.
        return await _absenceRequestService.GetInboxAsync(adminMayDecide: true);
    }

    [HttpGet]
    [Route("mine")]
    public async Task<OperationDataResult<List<AbsenceRequestModel>>> GetMine()
    {
        // Caller's SDK site is derived from the JWT inside the service.
        return await _absenceRequestService.GetMineAsync();
    }

    [HttpGet]
    [Authorize(Roles = EformRole.Admin)]
    [Route("all")]
    public async Task<OperationDataResult<List<AbsenceRequestModel>>> GetAll(
        string? status, string? fromDate, string? toDate, int? sdkSiteId,
        int page = 0, int pageSize = 100)
    {
        return await _absenceRequestService.GetAllAsync(status, fromDate, toDate, sdkSiteId, page, pageSize);
    }
}
