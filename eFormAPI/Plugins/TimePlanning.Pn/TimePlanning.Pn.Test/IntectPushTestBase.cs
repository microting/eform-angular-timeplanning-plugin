#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Infrastructure.PayrollPush;
using TimePlanning.Pn.Services.IntectPushService;
using TimePlanning.Pn.Services.TimePlanningLocalizationService;
using SdkSite = Microting.eForm.Infrastructure.Data.Entities.Site;

namespace TimePlanning.Pn.Test;

/// <summary>
/// Shared arrangement for the INTECT push service tests: a configured INTECT, a substituted
/// INTECT client that assigns ids on create, and a substituted pay-line source. Not a test class.
/// </summary>
public abstract class IntectPushTestBase : TestBaseSetup
{
    protected const int HoursUnitTypeId = 7;

    protected IIntectApiClient Client = null!;
    protected IIntectApiClientFactory Factory = null!;
    protected IPayrollPayLineSource LineSource = null!;
    protected List<PayrollPayLine> Lines = new();
    /// <summary>The sites the fake source reports as the caller's scope; null = every requested site.</summary>
    protected List<int>? ScopedSites;
    protected IntectPushService Service = null!;
    protected List<IReadOnlyList<IntectTimeEntry>> CreatedBatches = new();
    private int _nextEntryId = 9000;

    protected static readonly IntectTimeEntryType[] Types =
    [
        new(11, "Normal", "NORMAL", null, true),
        new(12, "Overtime 50", "OT50", "X-12", true),
        new(13, "Vacation", "VACATION", null, true)
    ];

    [SetUp]
    public async Task SetUpPush()
    {
        Lines = new List<PayrollPayLine>();
        ScopedSites = null;
        CreatedBatches = new List<IReadOnlyList<IntectTimeEntry>>();
        _nextEntryId = 9000;

        Client = Substitute.For<IIntectApiClient>();
        Client.GetTimeEntryTypesAsync(Arg.Any<CancellationToken>())
            .Returns(new IntectResult<IReadOnlyList<IntectTimeEntryType>>(true, Types));
        Client.GetHoursUnitTypeIdAsync(Arg.Any<CancellationToken>())
            .Returns(new IntectResult<int>(true, HoursUnitTypeId));
        Client.CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var entries = call.Arg<IReadOnlyList<IntectTimeEntry>>();
                CreatedBatches.Add(entries);
                IReadOnlyList<IntectTimeEntry> created = entries.Select(e => e with { Id = _nextEntryId++ }).ToList();
                return new IntectResult<IReadOnlyList<IntectTimeEntry>>(true, created);
            });
        Client.PatchTimeEntryAsync(Arg.Any<int>(), Arg.Any<decimal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new IntectResult(true));
        Client.DeleteTimeEntriesAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>())
            .Returns(new IntectResult(true));

        Factory = Substitute.For<IIntectApiClientFactory>();
        Factory.Create(Arg.Any<IntectCredentials>()).Returns(Client);

        LineSource = Substitute.For<IPayrollPayLineSource>();
        LineSource.GetLinesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>())
            .Returns(call => new OperationDataResult<PayrollPayLineSet>(true, new PayrollPayLineSet(
                ScopedSites ?? call.Arg<IReadOnlyCollection<int>>().ToList(), Lines.ToList())));

        var localization = Substitute.For<ITimePlanningLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => x[0]?.ToString());

        var core = await GetCore();
        var coreService = Substitute.For<IEFormCoreService>();
        coreService.GetCore().Returns(core);

        Service = new IntectPushService(
            TimePlanningPnDbContext!,
            coreService,
            Factory,
            LineSource,
            localization,
            Substitute.For<ILogger<IntectPushService>>());
    }

    protected async Task ConfigureIntect(int payrollSystem = 3)
    {
        await new PayrollIntegrationSettings
        {
            PayrollSystem = payrollSystem,
            CutoffDay = 19,
            ApiBaseUrl = "https://api.testintect.app/",
            ApiKey = "user@example.com",
            ApiSecret = "fake-secret-not-real",
            ExternalCompanyId = 77
        }.Create(TimePlanningPnDbContext!);
    }

    protected async Task SeedWorker(int siteUid, string name, int? employmentId)
    {
        var sdkDb = (await GetCore()).DbContextHelper.GetDbContext();
        await new SdkSite { Name = name, MicrotingUid = siteUid }.Create(sdkDb);
        await new AssignedSite
        {
            SiteId = siteUid,
            IntectUserEmploymentId = employmentId,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        }.Create(TimePlanningPnDbContext!);
    }

    protected async Task<PlanRegistration> SeedRegistration(int siteUid, DateTime date)
    {
        var registration = new PlanRegistration
        {
            SdkSitId = siteUid,
            Date = date,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await registration.Create(TimePlanningPnDbContext!);
        return registration;
    }

    protected async Task<List<PayrollTransferLine>> Logs()
    {
        TimePlanningPnDbContext!.ChangeTracker.Clear();
        return await TimePlanningPnDbContext.PayrollTransferLines.AsNoTracking()
            .OrderBy(x => x.PlanRegistrationId).ThenBy(x => x.PayCode).ToListAsync();
    }

    protected async Task<PlanRegistration> Reload(int id)
    {
        TimePlanningPnDbContext!.ChangeTracker.Clear();
        return await TimePlanningPnDbContext.PlanRegistrations.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    protected static readonly DateTime PeriodStart = new(2026, 11, 20);
    protected static readonly DateTime PeriodEnd = new(2026, 12, 19);
}
