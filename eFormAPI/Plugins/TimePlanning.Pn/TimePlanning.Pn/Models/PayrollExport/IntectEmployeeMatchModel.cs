using System.Collections.Generic;

namespace TimePlanning.Pn.Models.PayrollExport;

public class IntectEmployeeMatchModel
{
    public int SdkSiteId { get; set; }
    public string WorkerName { get; set; }
    public int? CurrentUserEmploymentId { get; set; }
    /// <summary>Set only on a unique name match and only when no employment is stored yet.</summary>
    public int? SuggestedUserEmploymentId { get; set; }
    public bool Ambiguous { get; set; }
    public List<IntectEmploymentOptionModel> Options { get; set; } = new();
}

public class IntectEmploymentOptionModel
{
    public int UserEmploymentId { get; set; }
    public string FullName { get; set; }
}

public class IntectEmployeeMatchUpdateModel
{
    public int SdkSiteId { get; set; }
    /// <summary>Null clears the match.</summary>
    public int? UserEmploymentId { get; set; }
}
