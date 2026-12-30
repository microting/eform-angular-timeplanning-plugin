// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Flex.Index;
using Infrastructure.Models.Flex.Update;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.TimePlanningFlexService;

[Route("api/time-planning-pn/flex")]
public class TimePlanningFlexController
{
    private readonly ITimePlanningFlexService _flexService;

    public TimePlanningFlexController(ITimePlanningFlexService flexService)
    {
        _flexService = flexService;
    }

    [HttpGet]
    [Route("index")]
    public async Task<OperationDataResult<List<TimePlanningFlexIndexModel>>> Index()
    {
        return await _flexService.Index();
    }

    [HttpPut]
    public async Task<OperationResult> Update([FromBody]List<TimePlanningFlexUpdateModel> model)
    {
        return await _flexService.UpdateCreate(model);
    }
}