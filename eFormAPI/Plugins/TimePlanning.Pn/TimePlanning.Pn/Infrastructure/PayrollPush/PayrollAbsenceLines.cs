#nullable enable
using System;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;

namespace TimePlanning.Pn.Infrastructure.PayrollPush;

/// <summary>
/// Absence pay lines. Pay lines are not persisted, so absence is derived from the registration's
/// flags: a day with no worked time that is vacation, sick or other allowed absence (first wins,
/// in that order) is paid as one line holding the planned hours (PlanHoursInSeconds, else PlanHours).
/// Absence without permission is unpaid.
/// </summary>
public static class PayrollAbsenceLines
{
    public const string Vacation = "VACATION";
    public const string Sick = "SICK";
    public const string OtherAbsence = "OTHER_ABSENCE";

    public static PayrollPayLine? ForRegistration(PlanRegistration registration, int nettoSeconds)
    {
        // Legacy rows carry only PlanHours; PlanHoursInSeconds is 0 there.
        var planSeconds = registration.PlanHoursInSeconds != 0
            ? registration.PlanHoursInSeconds
            : (int)Math.Round(registration.PlanHours * 3600);
        if (nettoSeconds > 0 || planSeconds <= 0)
        {
            return null;
        }

        var code = registration.OnVacation ? Vacation
            : registration.Sick ? Sick
            : registration.OtherAllowedAbsence ? OtherAbsence
            : null;

        return code == null
            ? null
            : new PayrollPayLine(registration.SdkSitId, registration.Id, registration.Date, code, code,
                planSeconds);
    }
}
