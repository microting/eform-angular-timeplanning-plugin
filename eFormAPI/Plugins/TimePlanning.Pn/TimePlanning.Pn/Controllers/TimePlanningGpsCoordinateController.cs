// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.GpsCoordinate;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.TimePlanningGpsCoordinateService;

[Route("api/time-planning-pn/gps-coordinates")]
public class TimePlanningGpsCoordinateController
{
    private readonly ITimePlanningGpsCoordinateService _gpsCoordinateService;

    public TimePlanningGpsCoordinateController(ITimePlanningGpsCoordinateService gpsCoordinateService)
    {
        _gpsCoordinateService = gpsCoordinateService;
    }

    [HttpGet]
    [Route("")]
    public async Task<OperationDataResult<List<GpsCoordinateModel>>> Index([FromQuery] int planRegistrationId)
    {
        return await _gpsCoordinateService.Index(planRegistrationId);
    }

    [HttpGet]
    [Route("{id}")]
    public async Task<OperationDataResult<GpsCoordinateModel>> GetById(int id)
    {
        return await _gpsCoordinateService.GetById(id);
    }

    [HttpPost]
    [Route("")]
    public async Task<OperationResult> Create([FromBody] GpsCoordinateCreateModel model)
    {
        return await _gpsCoordinateService.Create(model);
    }

    [HttpPut]
    [Route("")]
    public async Task<OperationResult> Update([FromBody] GpsCoordinateUpdateModel model)
    {
        return await _gpsCoordinateService.Update(model);
    }

    [HttpDelete]
    [Route("{id}")]
    public async Task<OperationResult> Delete(int id)
    {
        return await _gpsCoordinateService.Delete(id);
    }
}
