#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Infrastructure.PayrollPush;
using TimePlanning.Pn.Models.PayrollExport;

namespace TimePlanning.Pn.Test;

/// <summary>
/// The push never duplicates or loses an INTECT entry: one push at a time per tenant, batch
/// responses are correlated defensively, a rejected batch is retried entry by entry, a re-matched
/// worker's entries are moved, and only sites in the caller's scope are ever deleted.
/// </summary>
[TestFixture]
public class IntectPushRobustnessTests : IntectPushTestBase
{
    private int _regId;

    private async Task ArrangeLines(params string[] payCodes)
    {
        await ConfigureIntect();
        await SeedWorker(101, "Anna Example", 1001);
        var registration = await SeedRegistration(101, new DateTime(2026, 12, 1));
        _regId = registration.Id;
        foreach (var code in payCodes)
        {
            Lines.Add(new PayrollPayLine(101, _regId, registration.Date, code, code == "OT_50" ? "X-12" : null, 3600));
        }
    }

    private void CreateReturns(Func<IReadOnlyList<IntectTimeEntry>, IntectResult<IReadOnlyList<IntectTimeEntry>>> respond) =>
        Client.CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var entries = call.Arg<IReadOnlyList<IntectTimeEntry>>();
                CreatedBatches.Add(entries);
                return respond(entries);
            });

    [Test]
    public async Task ConcurrentPush_IsRefused_AndIntectCreateIsCalledOnce()
    {
        await ArrangeLines("NORMAL");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Client.GetTimeEntryTypesAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return new IntectResult<IReadOnlyList<IntectTimeEntryType>>(true, Types);
        });

        var first = Service.Push(PeriodStart, PeriodEnd);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var second = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(second.Success, Is.False);
        Assert.That(second.Message, Is.EqualTo("IntectPushAlreadyRunning"));

        release.SetResult();
        var firstResult = await first;
        Assert.That(firstResult.Success, Is.True, firstResult.Message);
        Assert.That(firstResult.Model.Sent, Is.EqualTo(1));
        await Client.Received(1).CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>());

        // The lock is released once the push ends.
        var third = await Service.Push(PeriodStart, PeriodEnd);
        Assert.That(third.Success, Is.True, third.Message);
        Assert.That(third.Model.Unchanged, Is.EqualTo(1));
    }

    [Test]
    public async Task CreateResponseWithoutIdentifiers_SameCount_IsMatchedByPosition()
    {
        await ArrangeLines("NORMAL", "OT_50");
        CreateReturns(entries => new IntectResult<IReadOnlyList<IntectTimeEntry>>(true,
            entries.Select((e, i) => e with { Id = 700 + i, ExternalIdentifier = null }).ToList()));

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Sent, Is.EqualTo(2));
        var logs = await Logs();
        var sentIds = CreatedBatches[0].Select(e => e.ExternalIdentifier).ToList();
        foreach (var log in logs)
        {
            var position = sentIds.IndexOf($"tp-{_regId}-{log.PayCode}");
            Assert.That(log.Status, Is.Zero);
            Assert.That(log.ExternalRecordId, Is.EqualTo((700 + position).ToString()));
        }
    }

    [Test]
    public async Task CreateResponseMissingAnEntry_IsUnconfirmed_AndNeverRecreated()
    {
        await ArrangeLines("NORMAL", "OT_50");
        CreateReturns(entries => new IntectResult<IReadOnlyList<IntectTimeEntry>>(true,
            entries.Where(e => e.Description == "NORMAL").Select(e => e with { Id = 800 }).ToList()));

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Sent, Is.EqualTo(1));
        var unconfirmedLine = result.Model.Lines.Single(l => l.PayCode == "OT_50");
        Assert.That(unconfirmedLine.Outcome, Is.EqualTo(IntectPushOutcome.Failed));
        Assert.That(unconfirmedLine.Reason, Is.EqualTo("IntectEntryUnconfirmed"));
        var log = (await Logs()).Single(l => l.PayCode == "OT_50");
        Assert.That(log.Status, Is.EqualTo(PayrollTransferStatus.Unconfirmed));
        Assert.That(log.ExternalRecordId, Is.Null);
        Assert.That(log.Error, Is.EqualTo("created in INTECT but id unknown — check INTECT"));
        Assert.That((await Reload(_regId)).TransferredToPayroll, Is.False);

        CreatedBatches.Clear();
        Client.ClearReceivedCalls();
        var again = await Service.Push(PeriodStart, PeriodEnd);

        await Client.DidNotReceive().CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>());
        var skipped = again.Model.Lines.Single(l => l.PayCode == "OT_50");
        Assert.That(skipped.Outcome, Is.EqualTo(IntectPushOutcome.Skipped));
        Assert.That(skipped.Reason, Is.EqualTo("IntectEntryUnconfirmed"));
        Assert.That(again.Model.Unchanged, Is.EqualTo(1));
        Assert.That((await Logs()).Single(l => l.PayCode == "OT_50").Status, Is.EqualTo(PayrollTransferStatus.Unconfirmed));
    }

    [TestCase(null, TestName = "AmbiguousBatchFailure_Timeout_IsUnconfirmed_NotRetried")]
    [TestCase(200, TestName = "AmbiguousBatchFailure_UnreadableOk_IsUnconfirmed_NotRetried")]
    [TestCase(502, TestName = "AmbiguousBatchFailure_ServerError_IsUnconfirmed_NotRetried")]
    public async Task AmbiguousBatchFailure_IsUnconfirmed_NotRetried(int? statusCode)
    {
        await ArrangeLines("NORMAL", "OT_50");
        CreateReturns(_ => new IntectResult<IReadOnlyList<IntectTimeEntry>>(false, null, "INTECT did not respond", statusCode));

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(CreatedBatches.Select(b => b.Count), Is.EqualTo(new[] { 2 }), "no per-entry retry");
        Assert.That(result.Model.Lines.All(l => l.Outcome == IntectPushOutcome.Failed && l.Reason == "IntectEntryUnconfirmed"), Is.True);
        Assert.That((await Logs()).All(l => l.Status == PayrollTransferStatus.Unconfirmed && l.ExternalRecordId == null), Is.True);

        CreatedBatches.Clear();
        Client.ClearReceivedCalls();
        await Service.Push(PeriodStart, PeriodEnd);
        await Client.DidNotReceive().CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RejectedBatch_IsRetriedPerEntry_OnlyTheRejectedLineFails()
    {
        await ArrangeLines("NORMAL", "OT_50", "VACATION");
        var nextId = 900;
        CreateReturns(entries =>
        {
            if (entries.Count > 1)
            {
                return new IntectResult<IReadOnlyList<IntectTimeEntry>>(false, null, "Bad request", 400);
            }

            return entries[0].Description == "OT_50"
                ? new IntectResult<IReadOnlyList<IntectTimeEntry>>(false, null, "Type is closed", 400)
                : new IntectResult<IReadOnlyList<IntectTimeEntry>>(true, [entries[0] with { Id = nextId++ }]);
        });

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Sent, Is.EqualTo(2));
        Assert.That(result.Model.Failed, Is.EqualTo(1));
        Assert.That(CreatedBatches.Select(b => b.Count), Is.EqualTo(new[] { 3, 1, 1, 1 }));
        var failed = result.Model.Lines.Single(l => l.Outcome == IntectPushOutcome.Failed);
        Assert.That(failed.PayCode, Is.EqualTo("OT_50"));
        Assert.That(failed.Reason, Is.EqualTo("Type is closed"));

        var logs = await Logs();
        Assert.That(logs.Where(l => l.PayCode != "OT_50").All(l => l.Status == 0 && l.ExternalRecordId != null), Is.True);
        var failedLog = logs.Single(l => l.PayCode == "OT_50");
        Assert.That(failedLog.Status, Is.EqualTo(PayrollTransferStatus.Failed));
        Assert.That(failedLog.ExternalRecordId, Is.Null, "a rejected create stays recreatable");
    }

    [Test]
    public async Task ReMatchedWorker_NextPush_DeletesTheOldEntries_AndRecreatesOnTheNewEmployment()
    {
        await ArrangeLines("NORMAL", "OT_50");
        await Service.Push(PeriodStart, PeriodEnd);
        var oldIds = (await Logs()).Select(l => int.Parse(l.ExternalRecordId!)).ToList();

        var matched = await Service.UpdateEmployeeMatches(
            [new IntectEmployeeMatchUpdateModel { SdkSiteId = 101, UserEmploymentId = 2002 }]);
        Assert.That(matched.Success, Is.True, matched.Message);
        Assert.That((await Logs()).All(l => l.Status == PayrollTransferStatus.PendingMove), Is.True);

        CreatedBatches.Clear();
        Client.ClearReceivedCalls();
        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Success, Is.True, result.Message);
        await Client.Received(1).DeleteTimeEntriesAsync(
            Arg.Is<IReadOnlyList<int>>(ids => ids.OrderBy(i => i).SequenceEqual(oldIds.OrderBy(i => i))),
            Arg.Any<CancellationToken>());
        Assert.That(CreatedBatches.SelectMany(b => b).All(e => e.UserEmploymentId == 2002), Is.True);
        Assert.That(CreatedBatches.SelectMany(b => b).Count(), Is.EqualTo(2));
        Assert.That(result.Model.Sent, Is.EqualTo(2));
        var logs = await Logs();
        Assert.That(logs.All(l => l.Status == 0 && !oldIds.Contains(int.Parse(l.ExternalRecordId!))), Is.True);
        Assert.That((await Reload(_regId)).TransferredToPayroll, Is.True);
    }

    [Test]
    public async Task ReMatchedWorker_FailedDelete_IsReportedFailed_AndNothingIsRecreated()
    {
        await ArrangeLines("NORMAL");
        await Service.Push(PeriodStart, PeriodEnd);
        await Service.UpdateEmployeeMatches([new IntectEmployeeMatchUpdateModel { SdkSiteId = 101, UserEmploymentId = 2002 }]);
        Client.DeleteTimeEntriesAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>())
            .Returns(new IntectResult(false, "Period is locked", 400));
        Client.ClearReceivedCalls();

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Failed, Is.EqualTo(1));
        Assert.That(result.Model.Lines.Single().Reason, Is.EqualTo("Period is locked"));
        await Client.DidNotReceive().CreateTimeEntriesAsync(Arg.Any<IReadOnlyList<IntectTimeEntry>>(), Arg.Any<CancellationToken>());
        Assert.That((await Logs()).Single().Status, Is.EqualTo(PayrollTransferStatus.PendingMove));
        var registration = await Reload(_regId);
        Assert.That(registration.TransferredToPayroll, Is.False);
        Assert.That(registration.TransferredToPayrollAt, Is.Null);
    }

    [Test]
    public async Task SitesOutsideTheCallersScope_AreNeverDeleted()
    {
        await ArrangeLines("NORMAL");
        await SeedWorker(102, "Bo Example", 1002);
        var bo = await SeedRegistration(102, new DateTime(2026, 12, 1));
        Lines.Add(new PayrollPayLine(102, bo.Id, bo.Date, "NORMAL", null, 3600));
        await Service.Push(PeriodStart, PeriodEnd);
        Client.ClearReceivedCalls();

        // A caller scoped to site 101 only gets 101's lines.
        ScopedSites = [101];
        Lines.RemoveAll(l => l.SdkSiteId == 102);
        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Deleted, Is.Zero);
        await Client.DidNotReceive().DeleteTimeEntriesAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>());
        Assert.That((await Logs()).Single(l => l.PlanRegistrationId == bo.Id).Status, Is.Zero);
    }

    [Test]
    public async Task MarkedRegistration_IsUnmarked_WhenALineFails()
    {
        await ArrangeLines("NORMAL");
        await Service.Push(PeriodStart, PeriodEnd);
        Assert.That((await Reload(_regId)).TransferredToPayroll, Is.True);
        Lines[0] = Lines[0] with { HoursInSeconds = 7200 };
        Client.PatchTimeEntryAsync(Arg.Any<int>(), Arg.Any<decimal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new IntectResult(false, "Period is locked", 400));

        await Service.Push(PeriodStart, PeriodEnd);

        var registration = await Reload(_regId);
        Assert.That(registration.TransferredToPayroll, Is.False);
        Assert.That(registration.TransferredToPayrollAt, Is.Null);
    }

    [Test]
    public async Task MarkedRegistration_IsUnmarked_WhenAllItsLinesAreDeleted()
    {
        await ArrangeLines("NORMAL", "OT_50");
        await Service.Push(PeriodStart, PeriodEnd);
        Lines.Clear();

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Deleted, Is.EqualTo(2));
        var registration = await Reload(_regId);
        Assert.That(registration.TransferredToPayroll, Is.False);
        Assert.That(registration.TransferredToPayrollAt, Is.Null);
    }
}
