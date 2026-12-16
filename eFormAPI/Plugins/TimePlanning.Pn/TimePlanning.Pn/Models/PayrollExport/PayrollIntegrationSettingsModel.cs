namespace TimePlanning.Pn.Models.PayrollExport;

public class PayrollIntegrationSettingsModel
{
    public int PayrollSystem { get; set; }
    public int CutoffDay { get; set; } = 19;
    public string ApiBaseUrl { get; set; }
    public string ApiKey { get; set; }
    /// <summary>Input only: null or empty keeps the stored secret. Never returned by GET.</summary>
    public string ApiSecret { get; set; }
    /// <summary>Output only: true when a secret is stored.</summary>
    public bool HasApiSecret { get; set; }
    /// <summary>INTECT company to switch to after login; null clears it.</summary>
    public int? ExternalCompanyId { get; set; }
}
