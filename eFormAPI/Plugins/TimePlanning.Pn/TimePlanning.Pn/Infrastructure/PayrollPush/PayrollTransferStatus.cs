#nullable enable
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using TimePlanning.Pn.Models.PayrollExport;

namespace TimePlanning.Pn.Infrastructure.PayrollPush;

/// <summary>
/// Values of <see cref="PayrollTransferLine.Status"/>. The base entity documents 0-2; 3 and 4 are
/// plugin-side states that need no schema change.
/// </summary>
public static class PayrollTransferStatus
{
    /// <summary>In the payroll system as last computed; ExternalRecordId holds its id.</summary>
    public const int Sent = 0;

    /// <summary>
    /// Last attempt failed. Without an ExternalRecordId the line is created again on the next push;
    /// with one the entry exists and is patched (or, after an employment re-match, moved), never
    /// recreated in place.
    /// </summary>
    public const int Failed = 1;

    /// <summary>Deleted from the payroll system; created again if the line comes back.</summary>
    public const int Deleted = 2;

    /// <summary>
    /// The create was accepted but its id could not be read back, so the entry probably exists
    /// without us knowing its id. Never recreated automatically (that could duplicate it): later
    /// pushes report the line Skipped until an admin checks INTECT.
    /// </summary>
    public const int Unconfirmed = 3;

    /// <summary>
    /// The worker was re-matched to another INTECT employment after the entry was sent. The next
    /// push deletes the entry and creates it again on the current employment.
    /// </summary>
    public const int PendingMove = 4;

    /// <summary>
    /// Marks the site's INTECT entries that exist there (Sent, or Failed with a record id) <see cref="PendingMove"/>; call when its INTECT
    /// employment changes. Interim: the log has no UserEmploymentId / TimeEntryTypeId column, so a
    /// move is detected only here and a pay-code type remap is not detected at all (it reaches INTECT
    /// only with the next PATCH, i.e. when the hours change) until the base adds those columns.
    /// </summary>
    public static async Task MarkPendingMoveAsync(TimePlanningPnDbContext dbContext, int sdkSiteId)
    {
        var intect = (int)PayrollSystemType.Intect;
        var registrationIds = dbContext.PlanRegistrations
            .Where(x => x.SdkSitId == sdkSiteId)
            .Select(x => x.Id);
        var sent = await dbContext.PayrollTransferLines
            .Where(x => x.PayrollSystem == intect
                        && (x.Status == Sent || x.Status == Failed)
                        && x.ExternalRecordId != null
                        && registrationIds.Contains(x.PlanRegistrationId))
            .ToListAsync();

        foreach (var line in sent)
        {
            line.Status = PendingMove;
            await line.Update(dbContext);
        }
    }
}
