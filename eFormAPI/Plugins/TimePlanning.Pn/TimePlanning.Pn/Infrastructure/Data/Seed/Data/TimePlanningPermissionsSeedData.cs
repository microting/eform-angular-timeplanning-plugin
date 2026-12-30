// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Infrastructure.Data.Seed.Data;

using System.Collections.Generic;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.TimePlanningBase.Infrastructure.Const;
using TimePlanning.Pn.Infrastructure.Const;

public static class TimePlanningPermissionsSeedData
{
    public static IEnumerable<PluginPermission> Data => new[]
    {
        new PluginPermission
        {
            PermissionName = "Access Time Plannings Plugin",
            ClaimName = TimePlanningClaims.AccessTimePlanningPlugin
        },
        new PluginPermission
        {
            PermissionName = "Obtain flex",
            ClaimName = TimePlanningClaims.GetFlex
        },
        new PluginPermission
        {
            PermissionName = "Obtain working hours",
            ClaimName = TimePlanningClaims.GetWorkingHours
        },
        new PluginPermission
        {
            PermissionName = "Obtain plannings",
            ClaimName = TimePlanningClaims.GetPlanning
        },
        new PluginPermission
        {
            PermissionName = "Create plannings",
            ClaimName = TimePlanningClaims.CreatePlanning
        },
        new PluginPermission
        {
            PermissionName = "Edit plannings",
            ClaimName = TimePlanningClaims.EditPlanning
        },
        new PluginPermission
        {
            PermissionName = "Is a manager",
            ClaimName = TimePlanningClaims.IsManager
        },
        new PluginPermission
        {
            PermissionName = "Is a payroll manager",
            ClaimName = TimePlanningClaims.IsPayRollManager
        },
        new PluginPermission
        {
            PermissionName = "Use the planner (beta)",
            ClaimName = TimePlanningPlannerClaims.Planner
        }
    };
}