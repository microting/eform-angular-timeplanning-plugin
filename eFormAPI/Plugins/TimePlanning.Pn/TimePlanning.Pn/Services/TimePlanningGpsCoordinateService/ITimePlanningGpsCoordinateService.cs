// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.TimePlanningGpsCoordinateService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.GpsCoordinate;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface ITimePlanningGpsCoordinateService
{
    Task<OperationDataResult<List<GpsCoordinateModel>>> Index(int planRegistrationId);
    
    Task<OperationDataResult<GpsCoordinateModel>> GetById(int id);
    
    Task<OperationResult> Create(GpsCoordinateCreateModel model);
    
    Task<OperationResult> Update(GpsCoordinateUpdateModel model);
    
    Task<OperationResult> Delete(int id);
}
