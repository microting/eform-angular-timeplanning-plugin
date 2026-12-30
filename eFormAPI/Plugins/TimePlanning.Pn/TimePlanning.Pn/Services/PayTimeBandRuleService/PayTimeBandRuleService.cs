// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.PayTimeBandRuleService;

using System;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Helpers;
using Infrastructure.Models.PayTimeBandRule;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using TimePlanning.Pn.Services.TimePlanningLocalizationService;

public class PayTimeBandRuleService : IPayTimeBandRuleService
{
    private readonly TimePlanningPnDbContext _dbContext;
    private readonly ILogger<PayTimeBandRuleService> _logger;
    private readonly ITimePlanningLocalizationService _localizationService;

    public PayTimeBandRuleService(
        TimePlanningPnDbContext dbContext,
        ILogger<PayTimeBandRuleService> logger,
        ITimePlanningLocalizationService localizationService)
    {
        _dbContext = dbContext;
        _logger = logger;
        _localizationService = localizationService;
    }

    /// <summary>
    /// A pay time band rule belongs to a PayDayTypeRule, which belongs to a
    /// PayRuleSet. Locked overenskomst presets are read-only, and the guard on
    /// PayRuleSetService only covers the rule set row itself — without this
    /// check a locked preset could be rewritten one child row at a time.
    /// </summary>
    private async Task<bool> OwningPayRuleSetIsLocked(int payDayTypeRuleId)
    {
        var payRuleSetName = await _dbContext.PayDayTypeRules
            .Where(pdtr => pdtr.Id == payDayTypeRuleId)
            .Select(pdtr => pdtr.PayRuleSet.Name)
            .FirstOrDefaultAsync();

        return payRuleSetName != null && PayRuleSetLock.IsLockedPresetName(payRuleSetName);
    }

    public async Task<OperationDataResult<PayTimeBandRulesListModel>> Index(PayTimeBandRulesRequestModel requestModel)
    {
        try
        {
            var query = _dbContext.PayTimeBandRules
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (requestModel.PayDayTypeRuleId.HasValue)
            {
                query = query.Where(x => x.PayDayTypeRuleId == requestModel.PayDayTypeRuleId.Value);
            }

            var total = await query.CountAsync();

            var rules = await query
                .OrderBy(r => r.StartSecondOfDay) // Order by start time
                .Skip(requestModel.Offset)
                .Take(requestModel.PageSize)
                .Select(r => new PayTimeBandRuleSimpleModel
                {
                    Id = r.Id,
                    StartSecondOfDay = r.StartSecondOfDay,
                    EndSecondOfDay = r.EndSecondOfDay,
                    PayCode = r.PayCode
                })
                .ToListAsync();

            return new OperationDataResult<PayTimeBandRulesListModel>(
                true,
                new PayTimeBandRulesListModel
                {
                    Total = total,
                    PayTimeBandRules = rules
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting pay time band rules");
            return new OperationDataResult<PayTimeBandRulesListModel>(
                false,
                $"Error: {ex.Message}");
        }
    }

    public async Task<OperationDataResult<PayTimeBandRuleModel>> Read(int id)
    {
        try
        {
            var rule = await _dbContext.PayTimeBandRules
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (rule == null)
            {
                return new OperationDataResult<PayTimeBandRuleModel>(
                    false,
                    "Pay time band rule not found");
            }

            var model = new PayTimeBandRuleModel
            {
                Id = rule.Id,
                PayDayTypeRuleId = rule.PayDayTypeRuleId,
                StartSecondOfDay = rule.StartSecondOfDay,
                EndSecondOfDay = rule.EndSecondOfDay,
                PayCode = rule.PayCode,
                Priority = rule.Priority
            };

            return new OperationDataResult<PayTimeBandRuleModel>(true, model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error reading pay time band rule {id}");
            return new OperationDataResult<PayTimeBandRuleModel>(
                false,
                $"Error: {ex.Message}");
        }
    }

    public async Task<OperationResult> Create(PayTimeBandRuleCreateModel model)
    {
        try
        {
            if (await OwningPayRuleSetIsLocked(model.PayDayTypeRuleId))
            {
                return new OperationResult(false, _localizationService.GetString("CannotEditLockedPreset"));
            }

            var rule = new PayTimeBandRule
            {
                PayDayTypeRuleId = model.PayDayTypeRuleId,
                StartSecondOfDay = model.StartSecondOfDay,
                EndSecondOfDay = model.EndSecondOfDay,
                PayCode = model.PayCode,
                Priority = model.Priority,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                WorkflowState = Constants.WorkflowStates.Created
            };

            await rule.Create(_dbContext);

            return new OperationResult(true, "Pay time band rule created successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating pay time band rule");
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }

    public async Task<OperationResult> Update(int id, PayTimeBandRuleUpdateModel model)
    {
        try
        {
            var rule = await _dbContext.PayTimeBandRules
                .FirstOrDefaultAsync(r => r.Id == id && r.WorkflowState != Constants.WorkflowStates.Removed);

            if (rule == null)
            {
                return new OperationResult(false, "Pay time band rule not found");
            }

            if (await OwningPayRuleSetIsLocked(rule.PayDayTypeRuleId))
            {
                return new OperationResult(false, _localizationService.GetString("CannotEditLockedPreset"));
            }

            rule.StartSecondOfDay = model.StartSecondOfDay;
            rule.EndSecondOfDay = model.EndSecondOfDay;
            rule.PayCode = model.PayCode;
            rule.Priority = model.Priority;
            rule.UpdatedAt = DateTime.UtcNow;

            await rule.Update(_dbContext);

            return new OperationResult(true, "Pay time band rule updated successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error updating pay time band rule {id}");
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }

    public async Task<OperationResult> Delete(int id)
    {
        try
        {
            var rule = await _dbContext.PayTimeBandRules
                .FirstOrDefaultAsync(r => r.Id == id && r.WorkflowState != Constants.WorkflowStates.Removed);

            if (rule == null)
            {
                return new OperationResult(false, "Pay time band rule not found");
            }

            if (await OwningPayRuleSetIsLocked(rule.PayDayTypeRuleId))
            {
                return new OperationResult(false, _localizationService.GetString("CannotEditLockedPreset"));
            }

            await rule.Delete(_dbContext);

            return new OperationResult(true, "Pay time band rule deleted successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error deleting pay time band rule {id}");
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }
}