using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;
using TimePlanning.Pn.Models.PayrollExport;
using TimePlanning.Pn.Services.PayrollExportService;
using TimePlanning.Pn.Services.TimePlanningLocalizationService;

namespace TimePlanning.Pn.Test;

/// <summary>
/// The payroll settings API must never return the API secret and must not
/// wipe stored credentials when fields are omitted from a PUT.
/// </summary>
[TestFixture]
public class PayrollSettingsSecretTests : TestBaseSetup
{
    private IPayrollExportService _service;

    [SetUp]
    public async Task SetUpTest()
    {
        var localizationService = Substitute.For<ITimePlanningLocalizationService>();
        localizationService.GetString(Arg.Any<string>()).Returns(x => x[0]?.ToString());

        var coreService = Substitute.For<IEFormCoreService>();
        var core = await GetCore();
        coreService.GetCore().Returns(core);

        _service = new PayrollExportService(
            TimePlanningPnDbContext,
            Substitute.For<ILogger<PayrollExportService>>(),
            localizationService,
            coreService);
    }

    private async Task SeedSettings(string secret, string baseUrl = null, string apiKey = null)
    {
        var settings = new PayrollIntegrationSettings
        {
            PayrollSystem = 1,
            CutoffDay = 19,
            ApiBaseUrl = baseUrl,
            ApiKey = apiKey,
            ApiSecret = secret
        };
        await settings.Create(TimePlanningPnDbContext);
    }

    private async Task<PayrollIntegrationSettings> LoadStored()
    {
        TimePlanningPnDbContext.ChangeTracker.Clear();
        return await TimePlanningPnDbContext.PayrollIntegrationSettings.AsNoTracking().FirstAsync();
    }

    [Test]
    public async Task GetSettings_NeverReturnsSecret()
    {
        await SeedSettings("s3cret");
        var result = await _service.GetPayrollSettings();
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.ApiSecret, Is.Null);
        Assert.That(result.Model.HasApiSecret, Is.True);
    }

    [Test]
    public async Task GetSettings_NoSecret_HasApiSecretFalse()
    {
        await SeedSettings(null);
        var result = await _service.GetPayrollSettings();
        Assert.That(result.Model.ApiSecret, Is.Null);
        Assert.That(result.Model.HasApiSecret, Is.False);
    }

    [TestCase("")]
    [TestCase(null)]
    public async Task UpdateSettings_BlankSecret_KeepsStored(string blank)
    {
        await SeedSettings("s3cret");
        var result = await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 1, CutoffDay = 19, ApiSecret = blank });
        Assert.That(result.Success, Is.True);
        Assert.That((await LoadStored()).ApiSecret, Is.EqualTo("s3cret"));
    }

    [Test]
    public async Task UpdateSettings_NewSecret_Replaces()
    {
        await SeedSettings("s3cret");
        var result = await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 1, CutoffDay = 19, ApiSecret = "n3w" });
        Assert.That(result.Success, Is.True);
        Assert.That((await LoadStored()).ApiSecret, Is.EqualTo("n3w"));
    }

    [Test]
    public async Task UpdateSettings_FieldsOmitted_KeepsStoredCredentials()
    {
        await SeedSettings("s3cret", "https://api.testintect.app", "user@example.com");
        var result = await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 1, CutoffDay = 19 });
        Assert.That(result.Success, Is.True);
        var stored = await LoadStored();
        Assert.That(stored.ApiBaseUrl, Is.EqualTo("https://api.testintect.app"));
        Assert.That(stored.ApiKey, Is.EqualTo("user@example.com"));
        Assert.That(stored.ApiSecret, Is.EqualTo("s3cret"));
    }

    [Test]
    public async Task UpdateSettings_EmptyNonNullFields_Replace()
    {
        await SeedSettings("s3cret", "https://api.testintect.app", "user@example.com");
        await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 1, CutoffDay = 19, ApiBaseUrl = "", ApiKey = "" });
        var stored = await LoadStored();
        Assert.That(stored.ApiBaseUrl, Is.EqualTo(""));
        Assert.That(stored.ApiKey, Is.EqualTo(""));
    }

    [Test]
    public async Task ExternalCompanyId_RoundTrips_AndNullClears()
    {
        await SeedSettings("s3cret");
        var update = await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 3, CutoffDay = 19, ExternalCompanyId = 4242 });
        Assert.That(update.Success, Is.True);
        Assert.That((await LoadStored()).ExternalCompanyId, Is.EqualTo(4242));
        Assert.That((await _service.GetPayrollSettings()).Model.ExternalCompanyId, Is.EqualTo(4242));

        await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 3, CutoffDay = 19, ExternalCompanyId = null });
        Assert.That((await LoadStored()).ExternalCompanyId, Is.Null);
        Assert.That((await _service.GetPayrollSettings()).Model.ExternalCompanyId, Is.Null);
    }

    [Test]
    public async Task ExternalCompanyId_StoredOnFirstCreate()
    {
        await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 3, CutoffDay = 19, ExternalCompanyId = 7 });
        Assert.That((await LoadStored()).ExternalCompanyId, Is.EqualTo(7));
    }

    [Test]
    public async Task UpdateSettings_CutoffDay29_StillRejected()
    {
        var result = await _service.UpdatePayrollSettings(
            new PayrollIntegrationSettingsModel { PayrollSystem = 1, CutoffDay = 29 });
        Assert.That(result.Success, Is.False);
    }
}
