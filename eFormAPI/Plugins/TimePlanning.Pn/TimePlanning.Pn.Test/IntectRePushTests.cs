#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;
using TimePlanning.Pn.Controllers;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Infrastructure.PayrollPush;
using TimePlanning.Pn.Models.PayrollExport;
using TimePlanning.Pn.Services.IntectPushService;
using TimePlanning.Pn.Services.PayrollExportService;

namespace TimePlanning.Pn.Test;

/// <summary>
/// R4/R5/R7: the transfer log makes a re-push idempotent — unchanged lines are not resent,
/// changed lines are patched, vanished lines are deleted, and failures are recorded.
/// </summary>
[TestFixture]
public class IntectRePushTests : IntectPushTestBase
{
    private int _regId;

    private async Task ArrangeTwoLines()
    {
        await ConfigureIntect();
        await SeedWorker(101, "Anna Example", 1001);
        var registration = await SeedRegistration(101, new DateTime(2026, 12, 1));
        _regId = registration.Id;
        Lines.Add(new PayrollPayLine(101, _regId, registration.Date, "NORMAL", null, 7 * 3600 + 1800));
        Lines.Add(new PayrollPayLine(101, _regId, registration.Date, "OT_50", "X-12", 3600));
    }

    [Test]
    public async Task FirstPush_CreatesEveryLine_LogsThem_AndMarksTheRegistration()
    {
        await ArrangeTwoLines();

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.Sent, Is.EqualTo(2));
        Assert.That(CreatedBatches, Has.Count.EqualTo(1));
        var entries = CreatedBatches[0];
        Assert.That(entries.Select(e => e.ExternalIdentifier),
            Is.EquivalentTo(new[] { $"tp-{_regId}-NORMAL", $"tp-{_regId}-OT_50" }));
        Assert.That(entries.Single(e => e.ExternalIdentifier == $"tp-{_regId}-OT_50").TimeEntryTypeId, Is.EqualTo(12));
        Assert.That(entries.All(e => e.UserEmploymentId == 1001 && e.UnitTypeId == HoursUnitTypeId), Is.True);

        var logs = await Logs();
        Assert.That(logs, Has.Count.EqualTo(2));
        Assert.That(logs.All(l => l.Status == 0 && l.PayrollSystem == 3 && l.ExternalRecordId != null), Is.True);
        Assert.That(logs.Single(l => l.PayCode == "NORMAL").HoursInSecondsSent, Is.EqualTo(7 * 3600 + 1800));

        var registration = await Reload(_regId);
        Assert.That(registration.TransferredToPayroll, Is.True);
        Assert.That(registration.TransferredToPayrollAt, Is.Not.Null);

        Factory.Received().Create(Arg.Is<IntectCredentials>(c =>
            c.BaseUrl == "https://api.testintect.app/" && c.Username == "user@example.com"
            && c.Password == "fake-secret-not-real" && c.CompanyId == 77));
    }

    [Test]
    public async Task SecondIdenticalPush_CreatesNothing_AllUnchanged()
    {
        await ArrangeTwoLines();
        await Service.Push(PeriodStart, PeriodEnd);
        Client.ClearReceivedCalls();

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.Unchanged, Is.EqualTo(2));
        Assert.That(result.Model.Sent + result.Model.Updated + result.Model.Deleted + result.Model.Failed, Is.Zero);
        await Client.DidNotReceive().CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>());
        await Client.DidNotReceive().PatchTimeEntryAsync(Arg.Any<int>(), Arg.Any<decimal>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        await Client.DidNotReceive().DeleteTimeEntriesAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ChangedHours_ArePatched_AndLogged()
    {
        await ArrangeTwoLines();
        await Service.Push(PeriodStart, PeriodEnd);
        var normalId = int.Parse((await Logs()).Single(l => l.PayCode == "NORMAL").ExternalRecordId!);
        Client.ClearReceivedCalls();
        Lines[0] = Lines[0] with { HoursInSeconds = 8 * 3600 };

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Updated, Is.EqualTo(1));
        Assert.That(result.Model.Unchanged, Is.EqualTo(1));
        await Client.Received(1).PatchTimeEntryAsync(normalId, 8m, 11, Arg.Any<CancellationToken>());
        await Client.DidNotReceive().CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>());
        Assert.That(result.Model.Lines.Single(l => l.PayCode == "NORMAL").Outcome, Is.EqualTo(IntectPushOutcome.Updated));
        Assert.That((await Logs()).Single(l => l.PayCode == "NORMAL").HoursInSecondsSent, Is.EqualTo(8 * 3600));
    }

    [Test]
    public async Task RemovedLine_IsBulkDeleted_AndLoggedAsDeleted()
    {
        await ArrangeTwoLines();
        await Service.Push(PeriodStart, PeriodEnd);
        var overtimeId = int.Parse((await Logs()).Single(l => l.PayCode == "OT_50").ExternalRecordId!);
        Client.ClearReceivedCalls();
        Lines.RemoveAt(1);

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Deleted, Is.EqualTo(1));
        Assert.That(result.Model.Unchanged, Is.EqualTo(1));
        await Client.Received(1).DeleteTimeEntriesAsync(
            Arg.Is<IReadOnlyList<int>>(ids => ids.SequenceEqual(new[] { overtimeId })), Arg.Any<CancellationToken>());
        var deletedLine = result.Model.Lines.Single(l => l.Outcome == IntectPushOutcome.Deleted);
        Assert.That(deletedLine.PayCode, Is.EqualTo("OT_50"));
        Assert.That(deletedLine.WorkerName, Is.EqualTo("Anna Example"));
        Assert.That((await Logs()).Single(l => l.PayCode == "OT_50").Status, Is.EqualTo(2));

        // A deleted line that comes back is created again, reusing its log row.
        Client.ClearReceivedCalls();
        Lines.Add(new PayrollPayLine(101, _regId, new DateTime(2026, 12, 1), "OT_50", "X-12", 3600));
        var again = await Service.Push(PeriodStart, PeriodEnd);
        Assert.That(again.Model.Sent, Is.EqualTo(1));
        var logs = await Logs();
        Assert.That(logs, Has.Count.EqualTo(2));
        Assert.That(logs.Single(l => l.PayCode == "OT_50").Status, Is.Zero);
    }

    [Test]
    public async Task RejectedCreate_IsFailed_Logged_AndTheRegistrationIsNotMarked()
    {
        await ArrangeTwoLines();
        Client.CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>())
            .Returns(new IntectResult<IReadOnlyList<IntectTimeEntry>>(false, null, "Employment is closed", 400));

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Success, Is.True, "a rejected line is reported per line, not as a failed push");
        Assert.That(result.Model.Failed, Is.EqualTo(2));
        Assert.That(result.Model.Lines.All(l => l.Outcome == IntectPushOutcome.Failed && l.Reason == "Employment is closed"), Is.True);
        var logs = await Logs();
        Assert.That(logs.All(l => l.Status == 1 && l.Error == "Employment is closed" && l.ExternalRecordId == null), Is.True);
        Assert.That((await Reload(_regId)).TransferredToPayroll, Is.False);

        // The next push retries the create.
        Client.CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>())
            .Returns(call => new IntectResult<IReadOnlyList<IntectTimeEntry>>(true,
                call.Arg<IReadOnlyList<IntectTimeEntry>>().Select((e, i) => e with { Id = 500 + i }).ToList()));
        var retry = await Service.Push(PeriodStart, PeriodEnd);
        Assert.That(retry.Model.Sent, Is.EqualTo(2));
        Assert.That((await Logs()).All(l => l.Status == 0 && l.Error == null), Is.True);
        Assert.That((await Reload(_regId)).TransferredToPayroll, Is.True);
    }

    [Test]
    public async Task FailedPatch_IsPatchedAgain_NeverRecreated()
    {
        await ArrangeTwoLines();
        await Service.Push(PeriodStart, PeriodEnd);
        Lines[0] = Lines[0] with { HoursInSeconds = 8 * 3600 };
        Client.PatchTimeEntryAsync(Arg.Any<int>(), Arg.Any<decimal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new IntectResult(false, "Period is locked", 400));

        var failed = await Service.Push(PeriodStart, PeriodEnd);
        Assert.That(failed.Model.Failed, Is.EqualTo(1));
        Assert.That((await Logs()).Single(l => l.PayCode == "NORMAL").Status, Is.EqualTo(1));

        Client.ClearReceivedCalls();
        Client.PatchTimeEntryAsync(Arg.Any<int>(), Arg.Any<decimal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new IntectResult(true));
        var retry = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(retry.Model.Updated, Is.EqualTo(1));
        await Client.DidNotReceive().CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>());
        Assert.That((await Logs()).Single(l => l.PayCode == "NORMAL").Status, Is.Zero);
    }

    [TestCase(0)]
    [TestCase(1)]
    public async Task NotIntect_IsRefused_WithoutCallingIntect(int payrollSystem)
    {
        await ConfigureIntect(payrollSystem);

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo("IntectNotConfigured"));
        Factory.DidNotReceive().Create(Arg.Any<IntectCredentials>());
    }

    [Test]
    public async Task NoSettingsAtAll_IsRefused()
    {
        var result = await Service.Push(PeriodStart, PeriodEnd);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo("IntectNotConfigured"));
    }

    [Test]
    public async Task Controller_InvalidRange_Returns400_LikeExport()
    {
        using var controller = new PayrollExportController(Substitute.For<IPayrollExportService>(), Service);

        var response = await controller.Push(new PayrollExportRequestModel
        {
            PeriodStart = new DateTime(2026, 12, 19),
            PeriodEnd = new DateTime(2026, 11, 20)
        });

        Assert.That(response, Is.InstanceOf<BadRequestObjectResult>());
    }
}
