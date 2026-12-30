// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.TimePlanningLocalizationService;

using Microsoft.Extensions.Localization;
using Microting.eFormApi.BasePn.Localization.Abstractions;
using Pn;

public class TimePlanningLocalizationService(IEformLocalizerFactory factory) : ITimePlanningLocalizationService
{
    private readonly IStringLocalizer _localizer = factory.Create(typeof(EformTimePlanningPlugin));

    // ReSharper disable once SuggestBaseTypeForParameter

    public string GetString(string key)
    {
        var str = _localizer[key];
        return str.Value;
    }

    public string GetString(string format, params object[] args)
    {
        var message = _localizer[format];
        if (message?.Value == null)
        {
            return null;
        }

        return string.Format(message.Value, args);
    }
}