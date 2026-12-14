#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;
using TimePlanningBaseSettings = TimePlanning.Pn.Infrastructure.Models.Settings.TimePlanningBaseSettings;
using TimePlanning.Pn.Infrastructure.PayrollPush;
using TimePlanning.Pn.Services.TimePlanningLocalizationService;
using TimePlanning.Pn.Services.TimePlanningWorkingHoursService;
using SdkLanguage = Microting.eForm.Infrastructure.Data.Entities.Language;
using SdkSite = Microting.eForm.Infrastructure.Data.Entities.Site;

namespace TimePlanning.Pn.Test;

/// <summary>
/// R1/R2 end to end: the push computes a period's pay lines in memory exactly like the Excel
/// export (pay rule set over netto, or the netto override when active) and adds absence lines.
/// </summary>
[TestFixture]
public class PayrollPayLineSourceTests : TestBaseSetup
{
    private const int SiteUid = 301;
    private PayrollPayLineSource _source = null!;

    [SetUp]
    public async Task SetUpSource()
    {
        var userService = Substitute.For<IUserService>();
        var localization = Substitute.For<ITimePlanningLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => x[0]?.ToString());

        var core = await GetCore();
        var coreService = Substitute.For<IEFormCoreService>();
        coreService.GetCore().Returns(core);

        var sdkDb = core.DbContextHelper.GetDbContext();
        var language = await sdkDb.Languages.FirstOrDefaultAsync(l => l.LanguageCode == "da");
        if (language == null)
        {
            language = new SdkLanguage { LanguageCode = "da", Name = "Danish" };
            await language.Create(sdkDb);
        }
        userService.GetCurrentUserLanguage().Returns(language);
        await new SdkSite { Name = "Anna Example", MicrotingUid = SiteUid }.Create(sdkDb);

        var options = Substitute.For<IPluginDbOptions<TimePlanningBaseSettings>>();
        options.Value.Returns(new TimePlanningBaseSettings
        {
            AutoBreakCalculationActive = "0",
            DayOfPayment = 20,
            GpsEnabled = "0",
            SnapshotEnabled = "0"
        });

        await SeedAdminCallerAsync(userService);

        var workingHours = new TimePlanningWorkingHoursService(
            Substitute.For<ILogger<TimePlanningWorkingHoursService>>(),
            TimePlanningPnDbContext!,
            userService,
            localization,
            SeededBaseDbContext!,
            options,
            coreService);
        _source = new PayrollPayLineSource(workingHours);

        var ruleSet = new PayRuleSet { Name = "Push test", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await ruleSet.Create(TimePlanningPnDbContext!);
        var dayRule = new PayDayRule { PayRuleSetId = ruleSet.Id, DayCode = "WEEKDAY", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await dayRule.Create(TimePlanningPnDbContext!);
        await new PayTierRule
        {
            PayDayRuleId = dayRule.Id, UpToSeconds = null, PayCode = "WORK", PayrollCode = "100", Order = 1,
            CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(TimePlanningPnDbContext!);

        await new AssignedSite
        {
            SiteId = SiteUid, PayRuleSetId = ruleSet.Id, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(TimePlanningPnDbContext!);
    }

    private async Task<PlanRegistration> Registration(DateTime date, Action<PlanRegistration> arrange)
    {
        var registration = new PlanRegistration { SdkSitId = SiteUid, Date = date, CreatedByUserId = 1, UpdatedByUserId = 1 };
        arrange(registration);
        await registration.Create(TimePlanningPnDbContext!);
        return registration;
    }

    [Test]
    public async Task Period_YieldsWorkedLines_OverrideLines_AndAbsenceLines()
    {
        var worked = await Registration(new DateTime(2026, 12, 1), r =>
        {
            r.NettoHours = 7.5;
            r.NettoHoursInSeconds = 27000;
        });
        var overridden = await Registration(new DateTime(2026, 12, 2), r =>
        {
            r.NettoHours = 7.5;
            r.NettoHoursInSeconds = 27000;
            r.NettoHoursOverride = 6;
            r.NettoHoursOverrideActive = true;
        });
        var vacation = await Registration(new DateTime(2026, 12, 3), r =>
        {
            r.OnVacation = true;
            r.PlanHours = 7.4;
            r.PlanHoursInSeconds = 26640;
        });
        var removed = await Registration(new DateTime(2026, 12, 4), r =>
        {
            r.NettoHours = 8;
            r.NettoHoursInSeconds = 28800;
        });
        await removed.Delete(TimePlanningPnDbContext!);
        await Registration(new DateTime(2026, 12, 20), r =>
        {
            r.NettoHours = 8;
            r.NettoHoursInSeconds = 28800;
        });

        var result = await _source.GetLinesAsync([SiteUid], new DateTime(2026, 11, 20), new DateTime(2026, 12, 19));

        Assert.That(result.Success, Is.True, result.Message);
        var lines = result.Model.Lines.OrderBy(l => l.Date).ToList();
        Assert.That(lines.Select(l => (l.PlanRegistrationId, l.PayCode, l.PayrollCode, l.HoursInSeconds)), Is.EqualTo(new[]
        {
            (worked.Id, "WORK", (string?)"100", 27000),
            (overridden.Id, "WORK", (string?)"100", 21600),
            (vacation.Id, PayrollAbsenceLines.Vacation, (string?)PayrollAbsenceLines.VacationPayrollCode, 26640)
        }));
        Assert.That(lines.All(l => l.SdkSiteId == SiteUid), Is.True);
        Assert.That(removed.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task UnknownSite_YieldsNoLines()
    {
        var result = await _source.GetLinesAsync([999], new DateTime(2026, 11, 20), new DateTime(2026, 12, 19));
        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.Lines, Is.Empty);
    }
}
