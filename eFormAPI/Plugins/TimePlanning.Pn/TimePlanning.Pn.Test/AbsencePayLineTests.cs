#nullable enable
using System;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.PayrollPush;

namespace TimePlanning.Pn.Test;

/// <summary>
/// R2: an absence day with no worked time is paid as one coded line holding the planned hours.
/// </summary>
[TestFixture]
public class AbsencePayLineTests
{
    private static PlanRegistration Day(bool vacation = false, bool sick = false, bool other = false,
        bool withoutPermission = false, int planSeconds = 7 * 3600 + 1800) => new()
    {
        Id = 42,
        SdkSitId = 9,
        Date = new DateTime(2026, 12, 3),
        PlanHoursInSeconds = planSeconds,
        PlanHours = planSeconds / 3600.0,
        OnVacation = vacation,
        Sick = sick,
        OtherAllowedAbsence = other,
        AbsenceWithoutPermission = withoutPermission
    };

    // PayrollCode is the standard INTECT TimeEntryType Identifier (recorded from INTECT), so absence
    // maps without the admin setting an ExternalReference.
    [TestCase(true, false, false, "VACATION", "VacationHours")]
    [TestCase(false, true, false, "SICK", "Illness")]
    [TestCase(false, false, true, "OTHER_ABSENCE", "OtherAbsence")]
    [TestCase(true, true, true, "VACATION", "VacationHours")]
    [TestCase(false, true, true, "SICK", "Illness")]
    public void AbsenceDayWithoutWork_EmitsOneCodedLine_WithPlannedHours(bool vacation, bool sick, bool other, string code, string payrollCode)
    {
        var line = PayrollAbsenceLines.ForRegistration(Day(vacation, sick, other), nettoSeconds: 0);

        Assert.That(line, Is.Not.Null);
        Assert.That(line!.PayCode, Is.EqualTo(code));
        Assert.That(line.PayrollCode, Is.EqualTo(payrollCode));
        Assert.That(line.HoursInSeconds, Is.EqualTo(7 * 3600 + 1800));
        Assert.That(line.PlanRegistrationId, Is.EqualTo(42));
        Assert.That(line.SdkSiteId, Is.EqualTo(9));
        Assert.That(line.Date, Is.EqualTo(new DateTime(2026, 12, 3)));
    }

    [Test]
    public void AbsenceDayWithWorkedTime_EmitsNoAbsenceLine()
    {
        Assert.That(PayrollAbsenceLines.ForRegistration(Day(vacation: true), nettoSeconds: 3600), Is.Null);
    }

    [Test]
    public void AbsenceDayWithoutPlannedHours_EmitsNothing()
    {
        Assert.That(PayrollAbsenceLines.ForRegistration(Day(sick: true, planSeconds: 0), nettoSeconds: 0), Is.Null);
    }

    [Test]
    public void AbsenceWithoutPermission_EmitsNothing()
    {
        Assert.That(PayrollAbsenceLines.ForRegistration(Day(withoutPermission: true), nettoSeconds: 0), Is.Null);
    }

    [Test]
    public void OrdinaryDay_EmitsNothing()
    {
        Assert.That(PayrollAbsenceLines.ForRegistration(Day(), nettoSeconds: 0), Is.Null);
    }

    [Test]
    public void LegacyRowWithOnlyPlanHours_UsesPlanHours()
    {
        var registration = Day(vacation: true, planSeconds: 0);
        registration.PlanHours = 7.4;

        var line = PayrollAbsenceLines.ForRegistration(registration, nettoSeconds: 0);

        Assert.That(line, Is.Not.Null);
        Assert.That(line!.HoursInSeconds, Is.EqualTo(26640));
    }
}
