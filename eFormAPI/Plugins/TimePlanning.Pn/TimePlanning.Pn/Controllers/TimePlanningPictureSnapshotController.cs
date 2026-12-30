// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace TimePlanning.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.PictureSnapshot;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.TimePlanningPictureSnapshotService;

[Route("api/time-planning-pn/picture-snapshots")]
public class TimePlanningPictureSnapshotController : ControllerBase
{
    private readonly ITimePlanningPictureSnapshotService _pictureSnapshotService;

    public TimePlanningPictureSnapshotController(ITimePlanningPictureSnapshotService pictureSnapshotService)
    {
        _pictureSnapshotService = pictureSnapshotService;
    }

    [HttpGet]
    [Route("")]
    public async Task<OperationDataResult<List<PictureSnapshotModel>>> Index([FromQuery] int planRegistrationId)
    {
        return await _pictureSnapshotService.Index(planRegistrationId);
    }

    [HttpGet]
    [Route("{id}")]
    public async Task<OperationDataResult<PictureSnapshotModel>> GetById(int id)
    {
        return await _pictureSnapshotService.GetById(id);
    }

    [HttpGet]
    [Route("{id}/file")]
    public async Task<IActionResult> GetFile(int id)
    {
        var result = await _pictureSnapshotService.GetFile(id);

        if (!result.Success)
        {
            return new BadRequestObjectResult(result);
        }

        return new FileContentResult(result.Model, "image/jpeg");
    }

    [HttpPost]
    [Route("")]
    [AllowAnonymous]
    public async Task<OperationResult> Create(PictureSnapshotCreateModel model, string? token, IFormFile file)
    {
        // Log request details
        var contentType = Request.ContentType;
        var hasBody = Request.ContentLength > 0;

        Console.WriteLine($"Content-Type: {contentType}");
        Console.WriteLine($"Content-Length: {Request.ContentLength}");
        Console.WriteLine($"Has Body: {hasBody}");
        Console.WriteLine($"Model is null: {model == null}");
        Console.WriteLine($"File is null: {file == null}");
        if (model != null)
        {
            Console.WriteLine($"Model fileName: {model.FileName}");
            Console.WriteLine($"Model Date: {model.Date}");
            Console.WriteLine($"Model SdkSiteId: {model.SdkSiteId}");
        }

        return await _pictureSnapshotService.Create(model, file, token);
    }

    [HttpPut]
    [Route("")]
    public async Task<OperationResult> Update([FromBody] PictureSnapshotUpdateModel model)
    {
        return await _pictureSnapshotService.Update(model);
    }

    [HttpDelete]
    [Route("{id}")]
    public async Task<OperationResult> Delete(int id)
    {
        return await _pictureSnapshotService.Delete(id);
    }
}
