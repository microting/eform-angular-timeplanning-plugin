using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using NSubstitute;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Models.Settings;
using TimePlanning.Pn.Services.TimePlanningLocalizationService;
using TimePlanning.Pn.Services.TimePlanningSettingService;
using AssignedSiteEntity = Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSite;
using SdkSiteWorker = Microting.eForm.Infrastructure.Data.Entities.SiteWorker;
using SdkWorker = Microting.eForm.Infrastructure.Data.Entities.Worker;
using SdkSite = Microting.eForm.Infrastructure.Data.Entities.Site;

#nullable enable
namespace TimePlanning.Pn.Test;

/// <summary>
/// GetAvailableSitesByCurrentUser for a delegated advisor (issue #1810): with a
/// manager in the tenant the non-admin branch looks the caller up as an SDK
/// Worker by e-mail, which a synthetic delegated e-mail can never match, so the
/// advisor got an empty list. A delegate now gets every site, like an admin.
/// </summary>
[TestFixture]
public class SettingsServiceDelegatedSitesTests : TestBaseSetup
{
    private IUserService _userService = null!;
    private ISettingService _settingsService = null!;

    [SetUp]
    public async Task SetUpTest()
    {
        _userService = Substitute.For<IUserService>();

        var localization = Substitute.For<ITimePlanningLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => x[0]?.ToString());

        var coreService = Substitute.For<IEFormCoreService>();
        var core = await GetCore();
        coreService.GetCore().Returns(core);

        var options = Substitute.For<IPluginDbOptions<TimePlanningBaseSettings>>();
        options.Value.Returns(new TimePlanningBaseSettings
        {
            AutoBreakCalculationActive = "0",
            DayOfPayment = 20,
            GpsEnabled = "0",
            SnapshotEnabled = "0"
        });

        SeededBaseDbContext = GetBaseDbContext();

        _settingsService = new TimeSettingService(
            options,
            TimePlanningPnDbContext!,
            Substitute.For<ILogger<TimeSettingService>>(),
            _userService,
            localization,
            SeededBaseDbContext,
            coreService,
            Substitute.For<TimePlanning.Pn.Services.PushNotificationService.IPushNotificationService>());

        // A manager exists, so the manager/worker-by-email branch is the one in play.
        await SeedSiteAsync(8101, isManager: true);
        await SeedSiteAsync(8102);
        await SeedSiteAsync(8103);
    }

    [Test]
    public async Task DelegatedPrincipal_GetsEveryNonRemovedSite()
    {
        var advisor = await IdentitySeed.SeedUserAsync(SeededBaseDbContext!, "delegated-a1b2c3@delegated.invalid");
        await IdentitySeed.SeedDelegatedLoginAsync(SeededBaseDbContext!, advisor);
        PointCallerAt(advisor);

        var result = await _settingsService.GetAvailableSitesByCurrentUser();

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Select(x => x.SiteId), Is.EquivalentTo(new[] { 8101, 8102, 8103 }));
    }

    [Test]
    public async Task OrdinaryNonAdminWithNoWorker_GetsAnEmptyList()
    {
        var user = await IdentitySeed.SeedUserAsync(SeededBaseDbContext!, "jane.doe@example.org");
        await AssertEmptyListForAsync(user);
    }

    [Test]
    public async Task DelegatedLookingEmailWithoutLoginRow_GetsAnEmptyList()
    {
        var impostor = await IdentitySeed.SeedUserAsync(SeededBaseDbContext!, "delegated-not-really@delegated.invalid");
        await AssertEmptyListForAsync(impostor);
    }

    [Test]
    public async Task UserLinkedUnderThePlainProvider_GetsAnEmptyList()
    {
        var user = await IdentitySeed.SeedUserAsync(SeededBaseDbContext!, "jane.doe@example.org");
        await IdentitySeed.SeedLoginAsync(SeededBaseDbContext!, user, "my.microting.com", $"key-{user.Id}");
        await AssertEmptyListForAsync(user);
    }

    [Test]
    public async Task InactiveDelegatedPrincipal_GetsAnEmptyList()
    {
        var advisor = await IdentitySeed.SeedUserAsync(SeededBaseDbContext!,
            "delegated-inactive@delegated.invalid", isActive: false);
        await IdentitySeed.SeedDelegatedLoginAsync(SeededBaseDbContext!, advisor);
        await AssertEmptyListForAsync(advisor);
    }

    private async Task AssertEmptyListForAsync(EformUser caller)
    {
        PointCallerAt(caller);

        var result = await _settingsService.GetAvailableSitesByCurrentUser();

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Empty);
    }

    private async Task SeedSiteAsync(int siteUid, bool isManager = false)
    {
        var core = await GetCore();
        await using var sdkDb = core.DbContextHelper.GetDbContext();
        var site = new SdkSite { Name = $"Site {siteUid}", MicrotingUid = siteUid };
        await site.Create(sdkDb);

        // The site list drops a site with no Worker/SiteWorker pair behind it.
        var worker = new SdkWorker
        {
            FirstName = "Jane",
            LastName = "Doe",
            Email = $"worker-{siteUid}@example.org",
            MicrotingUid = 3000 + siteUid,
            EmployeeNo = siteUid.ToString()
        };
        await worker.Create(sdkDb);
        await new SdkSiteWorker { SiteId = site.Id, WorkerId = worker.Id, MicrotingUid = 4000 + siteUid }
            .Create(sdkDb);

        await new AssignedSiteEntity
        {
            SiteId = siteUid,
            Resigned = false,
            IsManager = isManager,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        }.Create(TimePlanningPnDbContext!);
    }

    private void PointCallerAt(EformUser user)
    {
        _userService.UserId.Returns(user.Id);
        _userService.GetCurrentUserAsync().Returns(new EformUser { Id = user.Id });
    }
}
