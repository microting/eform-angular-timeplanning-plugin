#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Test.Helpers;

namespace TimePlanning.Pn.Test;

/// <summary>
/// README: the fixtures under Fixtures/Intect are hand-written from the INTECT Swagger spec;
/// replace with recorded sandbox responses in slice 2.
/// </summary>
[TestFixture]
public class IntectApiClientTests
{
    private const string Token = "tok-8f3a1c2d-example";

    private static (IntectApiClient client, StubHttpMessageHandler stub) Build(
        int? companyId = null, string password = "pw")
    {
        var stub = new StubHttpMessageHandler();
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.testintect.app/") };
        var creds = new IntectCredentials("https://api.testintect.app/", "user@example.com", password, companyId);
        return (new IntectApiClient(http, creds, NullLogger<IntectApiClient>.Instance), stub);
    }

    [Test]
    public async Task Login_SendsBasicAuthWithBase64UserColonPassword()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        await client.GetEmploymentsAsync();

        Assert.That(stub.Requests[0].Method, Is.EqualTo(HttpMethod.Post));
        Assert.That(stub.Requests[0].Path, Is.EqualTo("/api/auth/login"));
        Assert.That(stub.Requests[0].Headers["Authorization"], Is.EqualTo("Basic dXNlckBleGFtcGxlLmNvbTpwdw=="));
    }

    [Test]
    public async Task Login_ReadsTopLevelToken_AsRecordedFromIntect()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(stub.Requests[1].Headers["Authorization"], Is.EqualTo("Token " + Token));
    }

    [Test]
    public async Task Login_LegacySignOnTokenShape_StillAccepted()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "{\"SignOnToken\":{\"Token\":\"" + Token + "\"}}"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(stub.Requests[1].Headers["Authorization"], Is.EqualTo("Token " + Token));
    }

    [Test]
    public async Task Login_RequiresTwoFactor_FailsWithoutFurtherRequests()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200,
            "{\"Token\":\"" + Token + "\",\"RequiresTwoFactorAuthentication\":true}"));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Is.EqualTo("The INTECT user requires two-factor login; use a user without it"));
        Assert.That(stub.Requests.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task EveryRequest_SendsAUserAgent()
    {
        // Cloudflare in front of INTECT answers 403 (error 1010) to requests without a User-Agent.
        var (client, stub) = Build(companyId: 1234);
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "{}"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        await client.GetEmploymentsAsync();

        Assert.That(stub.Requests.Count, Is.EqualTo(3));
        Assert.That(stub.Requests.Select(r => r.Headers.GetValueOrDefault("User-Agent")),
            Is.All.EqualTo("Microting-TimePlanning-Intect/1.0"));
    }

    [Test]
    public async Task Login_PasswordWithColonAndDanishLetters_EncodesUtf8()
    {
        var (client, stub) = Build(password: "a:æø");
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        await client.GetEmploymentsAsync();

        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user@example.com:a:æø"));
        Assert.That(stub.Requests[0].Headers["Authorization"], Is.EqualTo(expected));
    }

    [Test]
    public async Task GetEmployments_SendsTokenHeaderAndParses()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        var result = await client.GetEmploymentsAsync();

        Assert.That(stub.Requests[1].Method, Is.EqualTo(HttpMethod.Get));
        Assert.That(stub.Requests[1].Path, Is.EqualTo("/api/employments/simple"));
        Assert.That(stub.Requests[1].Headers["Authorization"], Is.EqualTo("Token " + Token));
        Assert.That(result.Success, Is.True);
        Assert.That(result.Value!.Count, Is.EqualTo(2));
        Assert.That(result.Value[0].UserEmploymentId, Is.EqualTo(1001));
        Assert.That(result.Value[0].FullName, Is.EqualTo("Anna Example"));
        Assert.That(result.Value[1].IsActive, Is.False);
    }

    [Test]
    public async Task GetTimeEntryTypes_Parses()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "timeentrytypes.json"));

        var result = await client.GetTimeEntryTypesAsync();

        Assert.That(stub.Requests[1].Path, Is.EqualTo("/api/timeentrytypes"));
        // Recorded INTECT shape: standard types carry an Identifier and no ExternalReference.
        Assert.That(result.Value!.Count, Is.EqualTo(6));
        Assert.That(result.Value[2].Identifier, Is.EqualTo("Illness"));
        Assert.That(result.Value[2].ExternalReference, Is.Null);
        Assert.That(result.Value[5].ExternalReference, Is.EqualTo("100"));
    }

    [Test]
    public async Task CompanyId_Set_SwitchesCompanyOnceAfterLogin()
    {
        var (client, stub) = Build(companyId: 1234);
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Empty(200))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "timeentrytypes.json"));

        await client.GetEmploymentsAsync();
        await client.GetTimeEntryTypesAsync();

        Assert.That(stub.Requests.Count(r => r.Method == HttpMethod.Post && r.Path == "/api/auth/company/1234"), Is.EqualTo(1));
        Assert.That(stub.Requests[1].Path, Is.EqualTo("/api/auth/company/1234"));
        Assert.That(stub.Requests.Count, Is.EqualTo(4));
    }

    [Test]
    public async Task CompanyId_Null_NoSwitch()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        await client.GetEmploymentsAsync();

        Assert.That(stub.Requests.Any(r => r.Path.StartsWith("/api/auth/company")), Is.False);
    }

    [Test]
    public async Task Call_401_ReloginsOnceAndRetries()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Empty(401))
            .Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "employments.json"));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(stub.Requests.Count, Is.EqualTo(4));
        Assert.That(stub.Requests[2].Path, Is.EqualTo("/api/auth/login"));
    }

    [Test]
    public async Task Call_Two401s_FailsWithoutThirdRequest()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Empty(401))
            .Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Empty(401));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(401));
        Assert.That(stub.Requests.Count, Is.EqualTo(4));
    }

    [Test]
    public async Task GetHoursUnitTypeId_FindsHoursByKey()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "unittypes.json"));

        var result = await client.GetHoursUnitTypeIdAsync();

        Assert.That(stub.Requests[1].Path, Is.EqualTo("/api/staticdata/UnitType"));
        Assert.That(result.Success, Is.True);
        Assert.That(result.Value, Is.EqualTo(2), "recorded INTECT: Hours is Id 2");
    }

    [Test]
    public async Task GetHoursUnitTypeId_Missing_Fails()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "[{\"Id\":5,\"Key\":\"Days\"}]"));

        var result = await client.GetHoursUnitTypeIdAsync();

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Is.EqualTo("INTECT has no Hours unit type"));
    }

    [Test]
    public async Task GetHoursUnitTypeId_NullElementsInArray_SkippedWithoutThrow()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "[null,{\"Id\":7,\"Key\":\"Hours\"},null]"));

        var result = await client.GetHoursUnitTypeIdAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(result.Value, Is.EqualTo(7));
    }

    [Test]
    public async Task GetEmployments_NullElementsInArray_Dropped()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "[null]"));

        var result = await client.GetEmploymentsAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(result.Value, Is.Empty);
    }

    [Test]
    public async Task CreateTimeEntries_PostsPascalCaseArray()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Json(200, "timeentry-batch-response.json"));
        var entry = new IntectTimeEntry(0, 1001, new DateTime(2026, 12, 1), 11, 7.5m, 7, "tp-17-NORMAL", null);

        var result = await client.CreateTimeEntriesAsync(new[] { entry });

        Assert.That(stub.Requests[1].Method, Is.EqualTo(HttpMethod.Post));
        Assert.That(stub.Requests[1].Path, Is.EqualTo("/api/timeentry/batch"));
        using var doc = JsonDocument.Parse(stub.Requests[1].Body);
        var first = doc.RootElement[0];
        Assert.That(first.GetProperty("UserEmploymentId").GetInt32(), Is.EqualTo(1001));
        Assert.That(first.GetProperty("EntryDate").GetString(), Is.EqualTo("2026-12-01"));
        Assert.That(first.GetProperty("Units").GetDecimal(), Is.EqualTo(7.5m));
        Assert.That(first.GetProperty("ExternalIdentifier").GetString(), Is.EqualTo("tp-17-NORMAL"));
        Assert.That(result.Success, Is.True);
        Assert.That(result.Value!.Select(e => e.Id), Is.EqualTo(new[] { 9001 }));
    }

    [Test]
    public async Task PatchTimeEntry_SendsIdUnitsAndType()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Empty(200));

        var result = await client.PatchTimeEntryAsync(9001, 6.25m, 12);

        Assert.That(stub.Requests[1].Method, Is.EqualTo(HttpMethod.Patch));
        Assert.That(stub.Requests[1].Path, Is.EqualTo("/api/timeentry"));
        using var doc = JsonDocument.Parse(stub.Requests[1].Body);
        Assert.That(doc.RootElement.GetProperty("Id").GetInt32(), Is.EqualTo(9001));
        Assert.That(doc.RootElement.GetProperty("Units").GetDecimal(), Is.EqualTo(6.25m));
        Assert.That(doc.RootElement.GetProperty("TimeEntryTypeId").GetInt32(), Is.EqualTo(12));
        Assert.That(result.Success, Is.True);
    }

    [Test]
    public async Task DeleteTimeEntries_SendsRecordIdsInBody()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"))
            .Enqueue(StubHttpMessageHandler.Empty(200));

        var result = await client.DeleteTimeEntriesAsync(new[] { 9001, 9002 });

        Assert.That(stub.Requests[1].Method, Is.EqualTo(HttpMethod.Delete));
        Assert.That(stub.Requests[1].Path, Is.EqualTo("/api/timeentry/delete"));
        using var doc = JsonDocument.Parse(stub.Requests[1].Body);
        Assert.That(doc.RootElement.GetProperty("RecordIds").EnumerateArray().Select(e => e.GetInt32()),
            Is.EqualTo(new[] { 9001, 9002 }));
        Assert.That(result.Success, Is.True);
    }

    [Test]
    public async Task TestConnection_LoginOnly_Succeeds()
    {
        var (client, stub) = Build();
        stub.Enqueue(StubHttpMessageHandler.Json(200, "login.json"));

        var result = await client.TestConnectionAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(stub.Requests.Count, Is.EqualTo(1));
    }
}
