using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Helpers;
using AssignedSiteEntity = Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSite;
using SdkSite = Microting.eForm.Infrastructure.Data.Entities.Site;
using SdkSiteWorker = Microting.eForm.Infrastructure.Data.Entities.SiteWorker;
using SdkWorker = Microting.eForm.Infrastructure.Data.Entities.Worker;

#nullable enable
namespace TimePlanning.Pn.Test;

/// <summary>
/// #1562 / Adhoc M6 WS-B (p0-s0-02), timeplanning side: a phone-only worker stores the synthetic
/// <c>&lt;digits&gt;@phone.invalid</c> address on <c>Worker.Email</c> and on the login user (login
/// <c>UserName</c> = E.164). The caller's own site is resolved by e-mail
/// (<see cref="SiteScopeResolver.ResolveForCurrentUserAsync"/>), so a phone-only login must reach its
/// worker's site, an ordinary e-mail login must win over a phone worker of the same person, and an
/// unknown login must resolve to no site. Each test seeds a decoy worker with a LOWER id that would
/// win under a "first worker" rule. The caller is in no group and holds no role, so the own-site
/// rule is the one that runs.
/// </summary>
[TestFixture]
public class SiteWorkerResolverPhoneCallerTests : TestBaseSetup
{
    private IUserService _userService = null!;
    private MicrotingDbContext _sdkDbContext = null!;

    [SetUp]
    public async Task SetUpTest()
    {
        _userService = Substitute.For<IUserService>();
        var core = await GetCore();
        _sdkDbContext = core.DbContextHelper.GetDbContext();
        SeededBaseDbContext = GetBaseDbContext();
    }

    [TearDown]
    public async Task TearDownTest()
    {
        await _sdkDbContext.DisposeAsync();
    }

    [Test]
    public async Task PhoneOnlyWorker_E164Username_ResolvesItsSite()
    {
        await SeedWorkerAsync(7301, "4587654321@phone.invalid", decoy: true);
        await SeedWorkerAsync(7302, "4512345678@phone.invalid");
        var user = await SeedUserAsync("+4512345678", "4512345678@phone.invalid");
        PointCallerAt(user);

        var scope = await ResolveAsync();

        AssertRestrictedTo(scope, 7302);
    }

    [Test]
    public async Task EmailWins_OverPhoneWorker()
    {
        await SeedWorkerAsync(7311, "4587654322@phone.invalid", decoy: true);
        // The phone worker of the same person is seeded before the e-mail worker: it has the lower id.
        await SeedWorkerAsync(7312, "4512345679@phone.invalid");
        await SeedWorkerAsync(7313, "jane.doe@example.org");
        var user = await SeedUserAsync("jane.doe@example.org", "jane.doe@example.org");
        PointCallerAt(user);

        var scope = await ResolveAsync();

        AssertRestrictedTo(scope, 7313);
    }

    [Test]
    public async Task UnknownUser_GivesNoSite()
    {
        await SeedWorkerAsync(7321, "4587654323@phone.invalid", decoy: true);
        await SeedWorkerAsync(7322, "4512345670@phone.invalid");
        var user = await SeedUserAsync("+4500000000", "4500000000@phone.invalid");
        PointCallerAt(user);

        var scope = await ResolveAsync();

        // The resolver's "no site" answer: a failed scope that names no site and lists none.
        Assert.That(scope.ErrorKey, Is.EqualTo("ErrorWhileObtainingPlannings"));
        Assert.That(scope.OwnSiteId, Is.Null);
        Assert.That(scope.ScopedSites, Is.Empty);
    }

    private async Task<EformUser> SeedUserAsync(string userName, string email)
    {
        var user = await IdentitySeed.SeedUserAsync(SeededBaseDbContext!, email);
        user.UserName = userName;
        await SeededBaseDbContext!.SaveChangesAsync();
        return user;
    }

    private void PointCallerAt(EformUser user)
    {
        _userService.UserId.Returns(user.Id);
        _userService.GetCurrentUserAsync().Returns(new EformUser { Id = user.Id });
    }

    private async Task<SiteScope> ResolveAsync()
    {
        var assignedSites = await TimePlanningPnDbContext!.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();

        return await SiteScopeResolver.ResolveForCurrentUserAsync(
            assignedSites, TimePlanningPnDbContext!, _sdkDbContext, SeededBaseDbContext!, _userService);
    }

    private static void AssertRestrictedTo(SiteScope scope, int siteId)
    {
        Assert.That(scope.ErrorKey, Is.Null, "The scope must resolve");
        Assert.That(scope.RestrictToOwnSite, Is.True);
        Assert.That(scope.OwnSiteId, Is.EqualTo(siteId));
        Assert.That(scope.ScopedSites.Select(x => x.SiteId), Is.EquivalentTo(new[] { siteId }));
    }

    /// <summary>Seeds the AssignedSite, SDK Site, Worker and SiteWorker of one worker. Workers are
    /// created in call order, so an earlier call has the lower worker id.</summary>
    private async Task SeedWorkerAsync(int siteUid, string email, bool decoy = false)
    {
        await new AssignedSiteEntity
        {
            SiteId = siteUid,
            UseOneMinuteIntervals = false,
            Resigned = false,
            IsManager = false,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        }.Create(TimePlanningPnDbContext!);

        await using var sdkDb = (await GetCore()).DbContextHelper.GetDbContext();
        var site = new SdkSite { Name = $"{(decoy ? "Decoy" : "Site")} {siteUid}", MicrotingUid = siteUid };
        await site.Create(sdkDb);

        var worker = new SdkWorker
        {
            FirstName = "Test",
            LastName = "Worker",
            Email = email,
            MicrotingUid = 3000 + siteUid,
            EmployeeNo = siteUid.ToString(),
        };
        await worker.Create(sdkDb);

        await new SdkSiteWorker
        {
            SiteId = site.Id,
            WorkerId = worker.Id,
            MicrotingUid = 4000 + siteUid,
        }.Create(sdkDb);
    }
}
