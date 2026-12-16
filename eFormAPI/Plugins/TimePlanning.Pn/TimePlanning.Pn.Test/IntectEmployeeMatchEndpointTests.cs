#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using NUnit.Framework;
using TimePlanning.Pn.Controllers;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Models.PayrollExport;
using TimePlanning.Pn.Services.PayrollExportService;

namespace TimePlanning.Pn.Test;

/// <summary>
/// The match dialog's endpoints: GET suggests unique name matches without overwriting a stored
/// employment, PUT stores and clears <c>AssignedSite.IntectUserEmploymentId</c> for listed sites only.
/// </summary>
[TestFixture]
public class IntectEmployeeMatchEndpointTests : IntectPushTestBase
{
    private PayrollExportController _controller = null!;

    [SetUp]
    public void SetUpController()
    {
        _controller = new PayrollExportController(Substitute.For<IPayrollExportService>(), Service);
        IReadOnlyList<IntectEmployment> employments =
        [
            new(1001, "Anna Example", null, true),
            new(1002, "Bo Eksempel", null, true),
            new(1003, "Carl Twin", null, true),
            new(1004, "Carl Twin", null, true),
            new(1005, "Søren Ågård", null, true),
            new(1006, "Dora Former", null, false)
        ];
        Client.GetEmploymentsAsync(Arg.Any<CancellationToken>())
            .Returns(new IntectResult<IReadOnlyList<IntectEmployment>>(true, employments));
    }

    [TearDown]
    public void DisposeController() => _controller.Dispose();

    private async Task<int?> StoredEmployment(int siteUid)
    {
        TimePlanningPnDbContext!.ChangeTracker.Clear();
        return (await TimePlanningPnDbContext.AssignedSites.AsNoTracking().SingleAsync(x => x.SiteId == siteUid))
            .IntectUserEmploymentId;
    }

    [Test]
    public async Task Get_SuggestsUniqueMatches_AndKeepsExistingIds()
    {
        await ConfigureIntect();
        await SeedWorker(101, "anna  example", null);
        await SeedWorker(102, "Bo Eksempel", 555);
        await SeedWorker(103, "Carl Twin", null);
        await SeedWorker(104, "Soeren Aagaard", null);
        await SeedWorker(105, "Dora Former", null);

        var result = await _controller.GetIntectEmployeeMatches(CancellationToken.None);

        Assert.That(result.Success, Is.True, result.Message);
        var rows = result.Model.ToDictionary(r => r.SdkSiteId);
        Assert.That(rows.Keys, Is.EquivalentTo(new[] { 101, 102, 103, 104, 105 }));

        Assert.That(rows[101].SuggestedUserEmploymentId, Is.EqualTo(1001));
        Assert.That(rows[101].WorkerName, Is.EqualTo("anna  example"));
        Assert.That(rows[101].CurrentUserEmploymentId, Is.Null);

        Assert.That(rows[102].CurrentUserEmploymentId, Is.EqualTo(555));
        Assert.That(rows[102].SuggestedUserEmploymentId, Is.Null, "a stored id is never overwritten by a suggestion");

        Assert.That(rows[103].Ambiguous, Is.True);
        Assert.That(rows[103].SuggestedUserEmploymentId, Is.Null);

        Assert.That(rows[104].SuggestedUserEmploymentId, Is.EqualTo(1005));
        Assert.That(rows[105].SuggestedUserEmploymentId, Is.Null, "inactive employments are not offered");

        Assert.That(rows[101].Options.Select(o => o.UserEmploymentId),
            Is.EquivalentTo(new[] { 1001, 1002, 1003, 1004, 1005 }));

        Assert.That(await StoredEmployment(101), Is.Null, "GET never writes");
    }

    [Test]
    public async Task Get_IntectRefusal_IsReportedAsFailure()
    {
        await ConfigureIntect();
        Client.GetEmploymentsAsync(Arg.Any<CancellationToken>())
            .Returns(new IntectResult<IReadOnlyList<IntectEmployment>>(false, null, "INTECT returned 401", 401));

        var result = await _controller.GetIntectEmployeeMatches(CancellationToken.None);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("INTECT returned 401"));
    }

    [Test]
    public async Task Put_SavesAndClears_OnlyListedSites()
    {
        await ConfigureIntect();
        await SeedWorker(101, "Anna Example", null);
        await SeedWorker(102, "Bo Eksempel", 555);
        await SeedWorker(103, "Carl Twin", 777);

        var result = await _controller.UpdateIntectEmployeeMatches(new List<IntectEmployeeMatchUpdateModel>
        {
            new() { SdkSiteId = 101, UserEmploymentId = 1001 },
            new() { SdkSiteId = 102, UserEmploymentId = null }
        });

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await StoredEmployment(101), Is.EqualTo(1001));
        Assert.That(await StoredEmployment(102), Is.Null);
        Assert.That(await StoredEmployment(103), Is.EqualTo(777));
    }

    [Test]
    public async Task TestConnection_ReportsOk_OrTheIntectError()
    {
        await ConfigureIntect();
        Client.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new IntectResult(true));
        var ok = await _controller.TestIntectConnection(CancellationToken.None);
        Assert.That(ok.Success, Is.True);
        Assert.That(ok.Message, Is.EqualTo("IntectConnectionSucceeded"));

        Client.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new IntectResult(false, "Wrong password", 401));
        var failed = await _controller.TestIntectConnection(CancellationToken.None);
        Assert.That(failed.Success, Is.False);
        Assert.That(failed.Message, Is.EqualTo("Wrong password"));
    }

    [TestCase(0)]
    [TestCase(-5)]
    public async Task Put_NonPositiveEmploymentId_IsRejected_AndNothingIsSaved(int employmentId)
    {
        await ConfigureIntect();
        await SeedWorker(101, "Anna Example", 1001);
        await SeedWorker(102, "Bo Eksempel", null);

        var result = await _controller.UpdateIntectEmployeeMatches(new List<IntectEmployeeMatchUpdateModel>
        {
            new() { SdkSiteId = 102, UserEmploymentId = 1002 },
            new() { SdkSiteId = 101, UserEmploymentId = employmentId }
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo("InvalidIntectEmploymentId"));
        Assert.That(await StoredEmployment(101), Is.EqualTo(1001));
        Assert.That(await StoredEmployment(102), Is.Null);
    }
}
