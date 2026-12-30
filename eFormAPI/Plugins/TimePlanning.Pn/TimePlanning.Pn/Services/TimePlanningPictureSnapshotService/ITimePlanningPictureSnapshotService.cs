// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using Microsoft.AspNetCore.Http;

namespace TimePlanning.Pn.Services.TimePlanningPictureSnapshotService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.PictureSnapshot;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface ITimePlanningPictureSnapshotService
{
    Task<OperationDataResult<List<PictureSnapshotModel>>> Index(int planRegistrationId);

    Task<OperationDataResult<PictureSnapshotModel>> GetById(int id);

    Task<OperationDataResult<byte[]>> GetFile(int id);

    Task<OperationResult> Create(PictureSnapshotCreateModel model, IFormFile file, string? token);

    Task<OperationResult> Update(PictureSnapshotUpdateModel model);

    Task<OperationResult> Delete(int id);
}
