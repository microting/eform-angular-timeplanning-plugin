#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Test.Helpers;

namespace TimePlanning.Pn.Test;

[TestFixture]
public class IntectApiClientErrorTests
{
    private sealed class CapturingLogger : ILogger<IntectApiClient>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            if (exception != null) Messages.Add(exception.ToString());
        }
    }

    private static (IntectApiClient client, StubHttpMessageHandler stub, CapturingLogger log) Build(string password = "pw")
    {
        var stub = new StubHttpMessageHandler();
        var log = new CapturingLogger();
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.testintect.app/") };
        var creds = new IntectCredentials("https://api.testintect.app/", "user@example.com", password, null);
        return (new IntectApiClient(http, creds, log), stub, log);
    }

    [Test]
    public async Task Call_400WithMessage_SurfacesMessage()
    {
        var (client, stub, _) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(400, "{\"Message\":\"Period is locked\"}"));

        var result = await client.DeleteTimeEntriesAsync(new[] { 1 });

        Assert.That(result.Success, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(400));
        Assert.That(result.Error, Is.EqualTo("Period is locked"));
    }

    [Test]
    public async Task Call_400PlainText_SurfacesText()
    {
        var (client, stub, _) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(_ => new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
            { Content = new StringContent("  Bad employment  ") });

        var result = await client.DeleteTimeEntriesAsync(new[] { 1 });

        Assert.That(result.Error, Is.EqualTo("Bad employment"));
    }

    [Test]
    public async Task Call_500_FailsWithCode()
    {
        var (client, stub, _) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Empty(500));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(500));
        Assert.That(result.Error, Is.EqualTo("INTECT returned 500"));
    }

    [Test]
    public async Task Call_Timeout_FailsWithoutThrow()
    {
        var (client, stub, _) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(_ => throw new TaskCanceledException("timeout"));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Is.EqualTo("INTECT did not respond"));
    }

    [Test]
    public async Task Login_Unreachable_FailsWithoutThrow()
    {
        var (client, stub, _) = Build();
        stub.Enqueue(_ => throw new HttpRequestException("down"));

        var result = await client.TestConnectionAsync();

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Is.EqualTo("INTECT did not respond"));
    }

    [Test]
    public async Task CallerCancellation_Propagates()
    {
        var (client, stub, _) = Build();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"));

        await Assert.CatchAsync<OperationCanceledException>(async () => await client.GetEmploymentsAsync(cts.Token));
    }

    [Test]
    public async Task Logs_NeverContainPasswordOrToken()
    {
        const string secretValue = "s3cr3t-pw-value";
        var (client, stub, log) = Build(secretValue);
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(401, "{\"Message\":\"expired\"}"))
            .Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        await client.GetEmploymentsAsync();

        Assert.That(log.Messages, Is.Not.Empty);
        foreach (var m in log.Messages)
        {
            Assert.That(m, Does.Not.Contain(secretValue));
            Assert.That(m, Does.Not.Contain("tok-8f3a1c2d-example"));
            Assert.That(m, Does.Not.Contain("Basic "));
            Assert.That(m, Does.Not.Contain("Token "));
        }
    }
}
