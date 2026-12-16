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

    // Payroll codes: the standard INTECT TimeEntryType Identifiers (recorded from INTECT), so absence
    // maps out of the box; an ExternalReference set on another type still takes precedence.
    public const string VacationPayrollCode = "VacationHours";
    public const string SickPayrollCode = "Illness";
    public const string OtherAbsencePayrollCode = "OtherAbsence";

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

        if (registration.OnVacation) return Line(registration, Vacation, VacationPayrollCode, planSeconds);
        if (registration.Sick) return Line(registration, Sick, SickPayrollCode, planSeconds);
        if (registration.OtherAllowedAbsence) return Line(registration, OtherAbsence, OtherAbsencePayrollCode, planSeconds);
        return null;
    }

    private static PayrollPayLine Line(PlanRegistration r, string payCode, string payrollCode, int seconds) =>
        new(r.SdkSitId, r.Id, r.Date, payCode, payrollCode, seconds);
}
