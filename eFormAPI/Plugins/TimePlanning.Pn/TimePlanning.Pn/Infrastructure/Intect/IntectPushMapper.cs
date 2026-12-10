#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TimePlanning.Pn.Infrastructure.PayrollPush;

namespace TimePlanning.Pn.Infrastructure.Intect;

/// <summary>Pure mapping from a pay line to an INTECT time entry.</summary>
public static class IntectPushMapper
{
    public static string ExternalIdentifier(int planRegistrationId, string payCode) =>
        $"tp-{planRegistrationId}-{payCode}";

    public static decimal Units(int seconds) => Math.Round(seconds / 3600m, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The active type whose ExternalReference equals the key, else whose Identifier equals it;
    /// trimmed and case-insensitive. Null when none matches.
    /// </summary>
    public static IntectTimeEntryType? ResolveType(string? key, IEnumerable<IntectTimeEntryType> types)
    {
        var wanted = key?.Trim();
        if (string.IsNullOrEmpty(wanted))
        {
            return null;
        }

        var active = types.Where(t => t.IsActive).ToList();
        return active.FirstOrDefault(t => Same(t.ExternalReference, wanted))
               ?? active.FirstOrDefault(t => Same(t.Identifier, wanted));
    }

    public static IntectTimeEntry ToEntry(PayrollPayLine line, int userEmploymentId, int timeEntryTypeId, int hoursUnitTypeId) =>
        new(0, userEmploymentId, line.Date.Date, timeEntryTypeId, Units(line.HoursInSeconds), hoursUnitTypeId,
            ExternalIdentifier(line.PlanRegistrationId, line.PayCode), line.PayCode);

    private static bool Same(string? candidate, string wanted) =>
        candidate != null && string.Equals(candidate.Trim(), wanted, StringComparison.OrdinalIgnoreCase);
}
