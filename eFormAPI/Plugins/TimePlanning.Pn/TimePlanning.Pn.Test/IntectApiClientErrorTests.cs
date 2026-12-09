#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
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
        // Cancel mid-flight, then fail like HttpClient does, so the "not from the caller's ct" filter is exercised.
        stub.Enqueue(_ =>
        {
            cts.Cancel();
            throw new TaskCanceledException("cancelled");
        });

        await Assert.CatchAsync<OperationCanceledException>(async () => await client.GetEmploymentsAsync(cts.Token));
    }

    [TestCase("{\"SignOnToken\":null}")]
    [TestCase("{\"SignOnToken\":{\"Token\":42}}")]
    [TestCase("{\"SignOnToken\":\"abc\"}")]
    [TestCase("[1,2]")]
    public async Task Login_MalformedTokenShape_FailsWithoutThrow(string body)
    {
        var (client, stub, _) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, body));

        var result = await client.TestConnectionAsync();

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Is.EqualTo("INTECT login returned no token"));
    }

    [TestCase("https://evil.example.com/")]
    [TestCase("http://api.intect.app/")]
    [TestCase("https://api.intect.app.evil.example.com/")]
    [TestCase("not a url")]
    [TestCase("")]
    public async Task Factory_DisallowedBaseUrl_FailsWithoutAnyRequest(string baseUrl)
    {
        var (factory, stub) = BuildFactory();

        var client = factory.Create(new IntectCredentials(baseUrl, "user@example.com", "pw", null));

        Assert.That((await client.TestConnectionAsync()).Success, Is.False);
        var employments = await client.GetEmploymentsAsync();
        Assert.That(employments.Success, Is.False);
        Assert.That(employments.Error, Is.EqualTo("INTECT base URL is not allowed"));
        Assert.That((await client.DeleteTimeEntriesAsync(new[] { 1 })).Success, Is.False);
        Assert.That(stub.Requests, Is.Empty);
    }

    [TestCase("https://api.intect.app")]
    [TestCase("https://api.intect.app/")]
    [TestCase("https://API.TestIntect.app/")]
    public async Task Factory_AllowedBaseUrl_Works(string baseUrl)
    {
        var (factory, stub) = BuildFactory();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"));

        var client = factory.Create(new IntectCredentials(baseUrl, "user@example.com", "pw", null));
        var result = await client.TestConnectionAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(stub.Requests.Count, Is.EqualTo(1));
        Assert.That(stub.Requests[0].Path, Is.EqualTo("/api/auth/login"));
    }

    private static (IntectApiClientFactory factory, StubHttpMessageHandler stub) BuildFactory()
    {
        var stub = new StubHttpMessageHandler();
        var httpFactory = Substitute.For<IHttpClientFactory>();
        httpFactory.CreateClient("intect").Returns(_ => new HttpClient(stub));
        return (new IntectApiClientFactory(httpFactory, NullLoggerFactory.Instance), stub);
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
