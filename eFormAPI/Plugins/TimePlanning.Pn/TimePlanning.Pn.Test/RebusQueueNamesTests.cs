using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.Config;
using Rebus.Transport.InMem;
using TimePlanning.Pn.Installers;

namespace TimePlanning.Pn.Test;

[TestFixture]
public class RebusQueueNamesTests
{
    [Test]
    public void ErrorQueue_IsTheTenantInputQueueWithErrorSuffix()
    {
        Assert.That(RebusQueueNames.ErrorQueue("1001"), Is.EqualTo("1001-eform-angular-time-planning-plugin-error"));
        Assert.That(RebusQueueNames.ErrorQueue("1001"), Is.Not.EqualTo(RebusQueueNames.ErrorQueue("1002")));
    }

    [Test]
    public async Task FailedMessages_LandInTheTenantsOwnErrorQueue_NotTheSharedDefault()
    {
        // Same options method the installer applies, over Rebus' in-memory transport.
        var network = new InMemNetwork();
        using var activatorA = new BuiltinHandlerActivator();
        using var activatorB = new BuiltinHandlerActivator();
        activatorA.Handle<string>(_ => throw new InvalidOperationException("tenant A fails"));
        activatorB.Handle<string>(_ => throw new InvalidOperationException("tenant B fails"));

        Configure.With(activatorA)
            .Transport(t => t.UseInMemoryTransport(network, RebusQueueNames.InputQueue("1001")))
            .Options(o => RebusInstaller.ConfigureOptions(o, "1001", 1, 1))
            .Start();
        Configure.With(activatorB)
            .Transport(t => t.UseInMemoryTransport(network, RebusQueueNames.InputQueue("1002")))
            .Options(o => RebusInstaller.ConfigureOptions(o, "1002", 1, 1))
            .Start();

        await activatorA.Bus.SendLocal("message for A");
        await activatorB.Bus.SendLocal("message for B");

        for (var i = 0; i < 60 && !(network.Count(RebusQueueNames.ErrorQueue("1001")) == 1
                                    && network.Count(RebusQueueNames.ErrorQueue("1002")) == 1); i++)
        {
            await Task.Delay(50);
        }

        Assert.That(network.Count(RebusQueueNames.ErrorQueue("1001")), Is.EqualTo(1));
        Assert.That(network.Count(RebusQueueNames.ErrorQueue("1002")), Is.EqualTo(1));
        Assert.That(network.HasQueue("error") ? network.Count("error") : 0, Is.EqualTo(0),
            "nothing may land in Rebus' shared default error queue");
    }

    // No honest seam exists for the places that read the secrets (they need live SDK settings
    // or a request), so scan the production sources for log/console lines that print a credential.
    [Test]
    public void ProductionSources_NeverPrintACredential()
    {
        var call = new Regex(@"Console\.Write(Line)?\s*\(|\b(_?logger|Log)\.(Log\w*|Information|Warning|Error|Debug|Trace|Critical)\s*\(");
        var secret = new Regex(@"assword|amqp://|onnection ?[Ss]tring[^{]{0,5}\{|\{[^}]*onnectionString[^}]*\}|Token[:]\s*\{|Headers[:]\s*\{|ApiSecret|Authorization|SignOnToken|\bToken\b\s*\+");
        var sep = Path.DirectorySeparatorChar;

        var offenders = Directory.EnumerateFiles(SourceDirectory(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, i, line)))
            .Where(x => call.IsMatch(x.line) && secret.IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.That(offenders, Is.Empty, string.Join(Environment.NewLine, offenders));
    }

    // INTECT error text can echo the response body (R8): it may reach the admin in a push result
    // but must never be logged. Every log statement in the INTECT/push sources is read up to its
    // terminating ';' and may not reference an error, reason, message or body value.
    [Test]
    public void IntectSources_NeverLogErrorOrBodyText()
    {
        var call = new Regex(@"\b(_?logger|Log)\.(Log\w*|Information|Warning|Error|Debug|Trace|Critical)\s*\(");
        var leak = new Regex(@"\.Error\b|\berror\b|\.Reason\b|\.Message\b|\bBody\b|\bbody\b|ReadAsString");
        var roots = new[]
        {
            Path.Combine(SourceDirectory(), "Infrastructure", "Intect"),
            Path.Combine(SourceDirectory(), "Infrastructure", "PayrollPush"),
            Path.Combine(SourceDirectory(), "Services", "IntectPushService")
        };

        var files = roots.SelectMany(r => Directory.EnumerateFiles(r, "*.cs", SearchOption.AllDirectories)).ToList();
        Assert.That(files.Select(Path.GetFileName), Does.Contain("IntectPushService.cs"), "the source scan found nothing");

        var offenders = files
            .SelectMany(f =>
            {
                var text = File.ReadAllText(f);
                return call.Matches(text)
                    .Select(m =>
                    {
                        var end = text.IndexOf(';', m.Index);
                        return text[m.Index..(end < 0 ? text.Length : end)];
                    })
                    .Where(statement => leak.IsMatch(statement))
                    .Select(statement => $"{Path.GetFileName(f)}: {Regex.Replace(statement, @"\s+", " ")}");
            })
            .ToList();

        Assert.That(offenders, Is.Empty, string.Join(Environment.NewLine, offenders));
    }

    private static string SourceDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TimePlanning.Pn", "Installers", "RebusInstaller.cs")))
            {
                return Path.Combine(dir.FullName, "TimePlanning.Pn");
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the TimePlanning.Pn source directory");
    }
}
