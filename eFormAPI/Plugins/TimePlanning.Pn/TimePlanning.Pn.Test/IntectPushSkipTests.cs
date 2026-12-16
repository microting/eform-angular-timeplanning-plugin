#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.PayrollPush;
using TimePlanning.Pn.Models.PayrollExport;

namespace TimePlanning.Pn.Test;

/// <summary>
/// R3: a line that cannot be sent (worker not matched, pay code not mapped) is reported as
/// Skipped with a reason — never dropped silently — and does not block the other lines.
/// </summary>
[TestFixture]
public class IntectPushSkipTests : IntectPushTestBase
{
    [Test]
    public async Task UnmatchedWorkerAndUnmappedCode_AreSkipped_OtherLinesStillSent()
    {
        await ConfigureIntect();
        await SeedWorker(101, "Anna Example", 1001);
        await SeedWorker(102, "Bo Example", null);
        var anna = await SeedRegistration(101, new DateTime(2026, 12, 1));
        var bo = await SeedRegistration(102, new DateTime(2026, 12, 1));
        Lines.Add(new PayrollPayLine(101, anna.Id, anna.Date, "NORMAL", null, 7 * 3600));
        Lines.Add(new PayrollPayLine(101, anna.Id, anna.Date, "NIGHT", "NO_SUCH_TYPE", 3600));
        Lines.Add(new PayrollPayLine(102, bo.Id, bo.Date, "NORMAL", null, 7 * 3600));

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.Sent, Is.EqualTo(1));
        Assert.That(result.Model.Skipped, Is.EqualTo(2));
        Assert.That(result.Model.Lines, Has.Count.EqualTo(3));

        Assert.That(CreatedBatches.SelectMany(b => b).Select(e => e.ExternalIdentifier),
            Is.EqualTo(new[] { $"tp-{anna.Id}-NORMAL" }));

        var unmapped = result.Model.Lines.Single(l => l.PayCode == "NIGHT");
        Assert.That(unmapped.Outcome, Is.EqualTo(IntectPushOutcome.Skipped));
        Assert.That(unmapped.Reason, Is.EqualTo("IntectPayCodeNotMapped"));

        var unmatched = result.Model.Lines.Single(l => l.SdkSiteId == 102);
        Assert.That(unmatched.Outcome, Is.EqualTo(IntectPushOutcome.Skipped));
        Assert.That(unmatched.Reason, Is.EqualTo("IntectWorkerNotMatched"));
        Assert.That(unmatched.WorkerName, Is.EqualTo("Bo Example"));
        Assert.That(unmatched.Hours, Is.EqualTo(7m));

        // Only Anna's sent line is logged; a skipped line leaves no log row.
        var logs = await Logs();
        Assert.That(logs.Select(l => l.PayCode), Is.EqualTo(new[] { "NORMAL" }));
        Assert.That(logs.Single().PlanRegistrationId, Is.EqualTo(anna.Id));

        // Anna's registration has a skipped line, so it is not fully transferred (R7).
        Assert.That((await Reload(anna.Id)).TransferredToPayroll, Is.False);
        Assert.That((await Reload(bo.Id)).TransferredToPayroll, Is.False);
    }

    [Test]
    public async Task Lines_AreOrderedByWorkerDateAndPayCode()
    {
        await ConfigureIntect();
        await SeedWorker(101, "Bo Example", 1002);
        await SeedWorker(102, "Anna Example", 1001);
        var bo = await SeedRegistration(101, new DateTime(2026, 12, 1));
        var anna2 = await SeedRegistration(102, new DateTime(2026, 12, 2));
        var anna1 = await SeedRegistration(102, new DateTime(2026, 12, 1));
        Lines.Add(new PayrollPayLine(101, bo.Id, bo.Date, "NORMAL", null, 3600));
        Lines.Add(new PayrollPayLine(102, anna2.Id, anna2.Date, "NORMAL", null, 3600));
        Lines.Add(new PayrollPayLine(102, anna1.Id, anna1.Date, "OT50", null, 3600));
        Lines.Add(new PayrollPayLine(102, anna1.Id, anna1.Date, "NORMAL", null, 3600));

        var result = await Service.Push(PeriodStart, PeriodEnd);

        Assert.That(result.Model.Lines.Select(l => $"{l.WorkerName}|{l.Date:MM-dd}|{l.PayCode}"), Is.EqualTo(new[]
        {
            "Anna Example|12-01|NORMAL",
            "Anna Example|12-01|OT50",
            "Anna Example|12-02|NORMAL",
            "Bo Example|12-01|NORMAL"
        }));
    }
}
