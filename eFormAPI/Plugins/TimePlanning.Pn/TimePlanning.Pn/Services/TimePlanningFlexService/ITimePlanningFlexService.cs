// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace TimePlanning.Pn.Services.TimePlanningFlexService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Flex.Index;
using Infrastructure.Models.Flex.Update;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

/// <summary>
/// Interface ITimePlanningFlexService
/// </summary>
public interface ITimePlanningFlexService
{
    Task<OperationDataResult<List<TimePlanningFlexIndexModel>>> Index();

    Task<OperationResult> UpdateCreate(List<TimePlanningFlexUpdateModel> model);
}