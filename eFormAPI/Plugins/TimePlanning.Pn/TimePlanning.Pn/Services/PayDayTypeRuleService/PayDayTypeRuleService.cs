// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.PayDayTypeRuleService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Helpers;
using Infrastructure.Models.PayDayTypeRule;
using Infrastructure.Models.PayTimeBandRule;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using TimePlanning.Pn.Services.TimePlanningLocalizationService;

public class PayDayTypeRuleService : IPayDayTypeRuleService
{
    private readonly TimePlanningPnDbContext _dbContext;
    private readonly ILogger<PayDayTypeRuleService> _logger;
    private readonly ITimePlanningLocalizationService _localizationService;

    public PayDayTypeRuleService(
        TimePlanningPnDbContext dbContext,
        ILogger<PayDayTypeRuleService> logger,
        ITimePlanningLocalizationService localizationService)
    {
        _dbContext = dbContext;
        _logger = logger;
        _localizationService = localizationService;
    }

    /// <summary>
    /// A pay day type rule belongs directly to a PayRuleSet. Locked
    /// overenskomst presets are read-only, and the guard on PayRuleSetService
    /// only covers the rule set row itself — without this check a locked preset
    /// could be rewritten one child row at a time.
    /// </summary>
    private async Task<bool> OwningPayRuleSetIsLocked(int payRuleSetId)
    {
        var payRuleSetName = await _dbContext.PayRuleSets
            .Where(prs => prs.Id == payRuleSetId)
            .Select(prs => prs.Name)
            .FirstOrDefaultAsync();

        return payRuleSetName != null && PayRuleSetLock.IsLockedPresetName(payRuleSetName);
    }

    public async Task<OperationDataResult<PayDayTypeRulesListModel>> Index(PayDayTypeRulesRequestModel requestModel)
    {
        try
        {
            var query = _dbContext.PayDayTypeRules
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (requestModel.PayRuleSetId.HasValue)
            {
                query = query.Where(x => x.PayRuleSetId == requestModel.PayRuleSetId.Value);
            }

            var total = await query.CountAsync();

            var rules = await query
                .Skip(requestModel.Offset)
                .Take(requestModel.PageSize)
                .Select(r => new PayDayTypeRuleSimpleModel
                {
                    Id = r.Id,
                    DayType = r.DayType.ToString()
                })
                .ToListAsync();

            return new OperationDataResult<PayDayTypeRulesListModel>(
                true,
                new PayDayTypeRulesListModel
                {
                    Total = total,
                    PayDayTypeRules = rules
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting pay day type rules");
            return new OperationDataResult<PayDayTypeRulesListModel>(
                false,
                $"Error: {ex.Message}");
        }
    }

    public async Task<OperationDataResult<PayDayTypeRuleModel>> Read(int id)
    {
        try
        {
            var rule = await _dbContext.PayDayTypeRules
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (rule == null)
            {
                return new OperationDataResult<PayDayTypeRuleModel>(
                    false,
                    "Pay day type rule not found");
            }

            var model = new PayDayTypeRuleModel
            {
                Id = rule.Id,
                PayRuleSetId = rule.PayRuleSetId,
                DayType = rule.DayType.ToString(),
                DefaultPayCode = rule.DefaultPayCode,
                Priority = rule.Priority
            };

            // Load TimeBandRules
            var timeBandRules = await _dbContext.PayTimeBandRules
                .Where(ptbr => ptbr.PayDayTypeRuleId == id && ptbr.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync();

            model.TimeBandRules = timeBandRules.Select(ptbr => new PayTimeBandRuleModel
            {
                Id = ptbr.Id,
                PayDayTypeRuleId = ptbr.PayDayTypeRuleId,
                StartSecondOfDay = ptbr.StartSecondOfDay,
                EndSecondOfDay = ptbr.EndSecondOfDay,
                PayCode = ptbr.PayCode,
                Priority = ptbr.Priority
            }).ToList();

            return new OperationDataResult<PayDayTypeRuleModel>(true, model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error reading pay day type rule {id}");
            return new OperationDataResult<PayDayTypeRuleModel>(
                false,
                $"Error: {ex.Message}");
        }
    }

    public async Task<OperationResult> Create(PayDayTypeRuleCreateModel model)
    {
        try
        {
            if (await OwningPayRuleSetIsLocked(model.PayRuleSetId))
            {
                return new OperationResult(false, _localizationService.GetString("CannotEditLockedPreset"));
            }

            // Parse DayType enum
            if (!Enum.TryParse<DayType>(model.DayType, out var dayType))
            {
                return new OperationResult(false, "Invalid day type");
            }

            var rule = new PayDayTypeRule
            {
                PayRuleSetId = model.PayRuleSetId,
                DayType = dayType,
                DefaultPayCode = model.DefaultPayCode,
                Priority = model.Priority,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                WorkflowState = Constants.WorkflowStates.Created
            };

            await rule.Create(_dbContext);

            // Create TimeBandRules
            if (model.TimeBandRules != null && model.TimeBandRules.Any())
            {
                foreach (var timeBandRuleModel in model.TimeBandRules)
                {
                    var payTimeBandRule = new PayTimeBandRule
                    {
                        PayDayTypeRuleId = rule.Id,
                        StartSecondOfDay = timeBandRuleModel.StartSecondOfDay,
                        EndSecondOfDay = timeBandRuleModel.EndSecondOfDay,
                        PayCode = timeBandRuleModel.PayCode,
                        Priority = timeBandRuleModel.Priority,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow,
                        WorkflowState = Constants.WorkflowStates.Created
                    };

                    await payTimeBandRule.Create(_dbContext);
                }
            }

            return new OperationResult(true, "Pay day type rule created successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating pay day type rule");
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }

    public async Task<OperationResult> Update(int id, PayDayTypeRuleUpdateModel model)
    {
        try
        {
            var rule = await _dbContext.PayDayTypeRules
                .FirstOrDefaultAsync(r => r.Id == id && r.WorkflowState != Constants.WorkflowStates.Removed);

            if (rule == null)
            {
                return new OperationResult(false, "Pay day type rule not found");
            }

            if (await OwningPayRuleSetIsLocked(rule.PayRuleSetId))
            {
                return new OperationResult(false, _localizationService.GetString("CannotEditLockedPreset"));
            }

            // Parse DayType enum
            if (!Enum.TryParse<DayType>(model.DayType, out var dayType))
            {
                return new OperationResult(false, "Invalid day type");
            }

            rule.DayType = dayType;
            rule.DefaultPayCode = model.DefaultPayCode;
            rule.Priority = model.Priority;
            rule.UpdatedAt = DateTime.UtcNow;

            await rule.Update(_dbContext);

            // Handle TimeBandRules
            var existingTimeBandRules = await _dbContext.PayTimeBandRules
                .Where(ptbr => ptbr.PayDayTypeRuleId == id && ptbr.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync();

            var modelBandRuleIds = model.TimeBandRules?
                .Where(ptbr => ptbr.Id.HasValue && ptbr.Id.Value > 0)
                .Select(ptbr => ptbr.Id.Value)
                .ToList() ?? new List<int>();

            // Delete TimeBandRules not in the model
            foreach (var existingBandRule in existingTimeBandRules.Where(ebr => !modelBandRuleIds.Contains(ebr.Id)))
            {
                await existingBandRule.Delete(_dbContext);
            }

            // Update or Create TimeBandRules
            if (model.TimeBandRules != null && model.TimeBandRules.Any())
            {
                foreach (var timeBandRuleModel in model.TimeBandRules)
                {
                    if (timeBandRuleModel.Id.HasValue && timeBandRuleModel.Id.Value > 0)
                    {
                        var existingBandRule = existingTimeBandRules.FirstOrDefault(ebr => ebr.Id == timeBandRuleModel.Id.Value);
                        if (existingBandRule != null)
                        {
                            existingBandRule.StartSecondOfDay = timeBandRuleModel.StartSecondOfDay;
                            existingBandRule.EndSecondOfDay = timeBandRuleModel.EndSecondOfDay;
                            existingBandRule.PayCode = timeBandRuleModel.PayCode;
                            existingBandRule.Priority = timeBandRuleModel.Priority;
                            existingBandRule.UpdatedAt = DateTime.UtcNow;
                            await existingBandRule.Update(_dbContext);
                        }
                    }
                    else
                    {
                        var payTimeBandRule = new PayTimeBandRule
                        {
                            PayDayTypeRuleId = id,
                            StartSecondOfDay = timeBandRuleModel.StartSecondOfDay,
                            EndSecondOfDay = timeBandRuleModel.EndSecondOfDay,
                            PayCode = timeBandRuleModel.PayCode,
                            Priority = timeBandRuleModel.Priority,
                            CreatedAt = DateTime.UtcNow,
                            UpdatedAt = DateTime.UtcNow,
                            WorkflowState = Constants.WorkflowStates.Created
                        };
                        await payTimeBandRule.Create(_dbContext);
                    }
                }
            }

            return new OperationResult(true, "Pay day type rule updated successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error updating pay day type rule {id}");
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }

    public async Task<OperationResult> Delete(int id)
    {
        try
        {
            var rule = await _dbContext.PayDayTypeRules
                .FirstOrDefaultAsync(r => r.Id == id && r.WorkflowState != Constants.WorkflowStates.Removed);

            if (rule == null)
            {
                return new OperationResult(false, "Pay day type rule not found");
            }

            if (await OwningPayRuleSetIsLocked(rule.PayRuleSetId))
            {
                return new OperationResult(false, _localizationService.GetString("CannotEditLockedPreset"));
            }

            await rule.Delete(_dbContext);

            return new OperationResult(true, "Pay day type rule deleted successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error deleting pay day type rule {id}");
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }
}