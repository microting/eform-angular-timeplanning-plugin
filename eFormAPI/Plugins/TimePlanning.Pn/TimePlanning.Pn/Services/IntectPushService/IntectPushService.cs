#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Infrastructure.PayrollPush;
using TimePlanning.Pn.Models.PayrollExport;
using TimePlanning.Pn.Services.TimePlanningLocalizationService;

namespace TimePlanning.Pn.Services.IntectPushService;

/// <summary>
/// Pushes a pay period to INTECT as Open time entries and keeps INTECT in step on re-push via
/// <see cref="PayrollTransferLine"/> (key: registration, pay code, payroll system):
/// unchanged lines are skipped, changed lines patched, vanished lines deleted, and the entries of a
/// re-matched worker moved to the new employment. Statuses: <see cref="PayrollTransferStatus"/>.
/// INTECT error text may reach the admin in the result but is never logged.
/// </summary>
public class IntectPushService(
    TimePlanningPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IIntectApiClientFactory clientFactory,
    IPayrollPayLineSource payLineSource,
    ITimePlanningLocalizationService localizationService,
    ILogger<IntectPushService> logger) : IIntectPushService
{
    private const int CreateBatchSize = 100;
    private const string UnconfirmedError = "created in INTECT but id unknown — check INTECT";
    private static readonly int IntectSystem = (int)PayrollSystemType.Intect;

    /// <summary>
    /// One push at a time per tenant database (server, port and database name): two overlapping
    /// pushes would both create the same new lines. Per process only; a second API replica is not covered.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PushGates = new(StringComparer.Ordinal);

    /// <param name="Unconfirmed">The line's entry may exist in INTECT with an unknown id.</param>
    private sealed record LineOutcome(int SdkSiteId, int PlanRegistrationId, DateTime Date, string PayCode,
        int Seconds, string Outcome, string? Reason, bool Unconfirmed = false);

    public async Task<OperationDataResult<IntectPushResultModel>> Push(
        DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
    {
        var gate = PushGates.GetOrAdd(TenantDatabaseKey(), _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0))
        {
            return new OperationDataResult<IntectPushResultModel>(false,
                localizationService.GetString("IntectPushAlreadyRunning"));
        }

        try
        {
            return await PushExclusiveAsync(periodStart.Date, periodEnd.Date, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private string TenantDatabaseKey()
    {
        var connection = dbContext.Database.GetDbConnection();
        var builder = new DbConnectionStringBuilder { ConnectionString = connection.ConnectionString };
        builder.TryGetValue("Port", out var port);
        return $"{connection.DataSource}:{port}/{connection.Database}";
    }

    private async Task<OperationDataResult<IntectPushResultModel>> PushExclusiveAsync(
        DateTime start, DateTime end, CancellationToken ct)
    {
        try
        {
            var client = await CreateClientAsync(ct);
            if (client == null)
            {
                return new OperationDataResult<IntectPushResultModel>(false,
                    localizationService.GetString("IntectNotConfigured"));
            }

            var employmentBySite = await EmploymentBySiteAsync(ct);
            var linesResult = await payLineSource.GetLinesAsync(employmentBySite.Keys.ToList(), start, end);
            if (!linesResult.Success)
            {
                return new OperationDataResult<IntectPushResultModel>(false, linesResult.Message);
            }

            var lines = linesResult.Model?.Lines ?? new List<PayrollPayLine>();
            // The caller's scope: only these sites' log rows are moved or deleted.
            var scopedSiteIds = (linesResult.Model?.SdkSiteIds ?? []).ToHashSet();

            var types = await client.GetTimeEntryTypesAsync(ct);
            if (!types.Success)
            {
                return IntectFailure<IntectPushResultModel>(types.Error);
            }

            var hoursUnit = await client.GetHoursUnitTypeIdAsync(ct);
            if (!hoursUnit.Success)
            {
                return IntectFailure<IntectPushResultModel>(hoursUnit.Error);
            }

            var registrationIds = lines.Select(l => l.PlanRegistrationId).Distinct().ToList();
            // Every log row of the period, whatever its state: the unique index covers them all,
            // so a returning line must reuse its row rather than insert a second one.
            var logs = await dbContext.PayrollTransferLines
                .Where(x => x.PayrollSystem == IntectSystem)
                .Where(x => (x.EntryDate >= start && x.EntryDate <= end) || registrationIds.Contains(x.PlanRegistrationId))
                .ToListAsync(ct);
            var logByKey = logs
                .GroupBy(l => (l.PlanRegistrationId, l.PayCode))
                .ToDictionary(g => g.Key, g => g.First());
            var siteByRegistration = await SiteByRegistrationAsync(logs, ct);
            var scopedLogs = logs
                .Where(l => siteByRegistration.TryGetValue(l.PlanRegistrationId, out var site) && scopedSiteIds.Contains(site))
                .ToList();
            var lineKeys = lines.Select(l => (l.PlanRegistrationId, l.PayCode)).ToHashSet();

            var outcomes = await MovePendingAsync(client, scopedLogs, siteByRegistration, employmentBySite, lineKeys, ct);
            var toCreate = new List<(PayrollPayLine Line, IntectTimeEntry Entry)>();

            foreach (var line in lines)
            {
                if (!employmentBySite.TryGetValue(line.SdkSiteId, out var employmentId) || employmentId == null)
                {
                    outcomes.Add(Outcome(line, IntectPushOutcome.Skipped, localizationService.GetString("IntectWorkerNotMatched")));
                    continue;
                }

                var type = IntectPushMapper.ResolveType(line.MappingKey, types.Value!);
                if (type == null)
                {
                    outcomes.Add(Outcome(line, IntectPushOutcome.Skipped, localizationService.GetString("IntectPayCodeNotMapped")));
                    continue;
                }

                logByKey.TryGetValue((line.PlanRegistrationId, line.PayCode), out var log);
                if (log?.Status == PayrollTransferStatus.Unconfirmed)
                {
                    // Recreating it could duplicate the entry; an admin has to check INTECT.
                    outcomes.Add(Outcome(line, IntectPushOutcome.Skipped,
                        localizationService.GetString("IntectEntryUnconfirmed")) with { Unconfirmed = true });
                    continue;
                }

                if (log?.Status == PayrollTransferStatus.PendingMove)
                {
                    // Its move failed above; the old entry still exists, so nothing is created.
                    outcomes.Add(Outcome(line, IntectPushOutcome.Failed, log.Error));
                    continue;
                }

                var recordId = ParseRecordId(log?.ExternalRecordId);
                if (log == null || recordId == null || log.Status == PayrollTransferStatus.Deleted)
                {
                    toCreate.Add((line, IntectPushMapper.ToEntry(line, employmentId.Value, type.TimeEntryTypeId, hoursUnit.Value)));
                    continue;
                }

                // A Failed row that still holds a record id exists in INTECT in an unknown state,
                // so it is always patched, never recreated.
                if (log.Status == PayrollTransferStatus.Sent && log.HoursInSecondsSent == line.HoursInSeconds)
                {
                    outcomes.Add(Outcome(line, IntectPushOutcome.Unchanged, null));
                    continue;
                }

                var patched = await client.PatchTimeEntryAsync(recordId.Value,
                    IntectPushMapper.Units(line.HoursInSeconds), type.TimeEntryTypeId, ct);
                if (patched.Success)
                {
                    await SaveLogAsync(log, line, PayrollTransferStatus.Sent, log.ExternalRecordId, null);
                    outcomes.Add(Outcome(line, IntectPushOutcome.Updated, null));
                }
                else
                {
                    // HoursInSecondsSent keeps the last value INTECT accepted.
                    await SaveLogAsync(log, line with { HoursInSeconds = log.HoursInSecondsSent }, PayrollTransferStatus.Failed,
                        log.ExternalRecordId, patched.Error);
                    outcomes.Add(Outcome(line, IntectPushOutcome.Failed, patched.Error));
                }
            }

            foreach (var chunk in toCreate.Chunk(CreateBatchSize))
            {
                outcomes.AddRange(await CreateAsync(client, chunk, logByKey, ct));
            }

            outcomes.AddRange(await DeleteVanishedAsync(client, scopedLogs, lineKeys, siteByRegistration, ct));

            await MarkTransferredAsync(outcomes, lineKeys, ct);

            var model = await BuildResultAsync(outcomes, ct);
            logger.LogInformation(
                "INTECT push: {Sent} sent, {Updated} updated, {Deleted} deleted, {Unchanged} unchanged, {Skipped} skipped, {Failed} failed",
                model.Sent, model.Updated, model.Deleted, model.Unchanged, model.Skipped, model.Failed);
            return new OperationDataResult<IntectPushResultModel>(true, model);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "IntectPushService.Push: catch");
            return new OperationDataResult<IntectPushResultModel>(false,
                localizationService.GetString("ErrorWhilePushingToIntect"));
        }
    }

    public async Task<OperationResult> TestConnection(CancellationToken ct = default)
    {
        try
        {
            var client = await CreateClientAsync(ct);
            if (client == null)
            {
                return new OperationResult(false, localizationService.GetString("IntectNotConfigured"));
            }

            var result = await client.TestConnectionAsync(ct);
            return result.Success
                ? new OperationResult(true, localizationService.GetString("IntectConnectionSucceeded"))
                : new OperationResult(false, result.Error ?? localizationService.GetString("IntectConnectionFailed"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "IntectPushService.TestConnection: catch");
            return new OperationResult(false, localizationService.GetString("IntectConnectionFailed"));
        }
    }

    public async Task<OperationDataResult<List<IntectEmployeeMatchModel>>> GetEmployeeMatches(CancellationToken ct = default)
    {
        try
        {
            var client = await CreateClientAsync(ct);
            if (client == null)
            {
                return new OperationDataResult<List<IntectEmployeeMatchModel>>(false,
                    localizationService.GetString("IntectNotConfigured"));
            }

            var employments = await client.GetEmploymentsAsync(ct);
            if (!employments.Success)
            {
                return IntectFailure<List<IntectEmployeeMatchModel>>(employments.Error);
            }

            var options = employments.Value!
                .Where(e => e.IsActive)
                .OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase)
                .Select(e => new IntectEmploymentOptionModel { UserEmploymentId = e.UserEmploymentId, FullName = e.FullName })
                .ToList();

            var employmentBySite = await EmploymentBySiteAsync(ct);
            var names = await WorkerNamesAsync(employmentBySite.Keys, ct);

            var rows = employmentBySite
                .Select(site =>
                {
                    var name = names.GetValueOrDefault(site.Key, string.Empty);
                    var match = IntectNameMatcher.Match(name, employments.Value!);
                    return new IntectEmployeeMatchModel
                    {
                        SdkSiteId = site.Key,
                        WorkerName = name,
                        CurrentUserEmploymentId = site.Value,
                        SuggestedUserEmploymentId = site.Value == null ? match.UserEmploymentId : null,
                        Ambiguous = match.Ambiguous,
                        Options = options
                    };
                })
                .OrderBy(r => r.WorkerName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            return new OperationDataResult<List<IntectEmployeeMatchModel>>(true, rows);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "IntectPushService.GetEmployeeMatches: catch");
            return new OperationDataResult<List<IntectEmployeeMatchModel>>(false,
                localizationService.GetString("ErrorWhileGettingIntectEmployeeMatches"));
        }
    }

    public async Task<OperationResult> UpdateEmployeeMatches(List<IntectEmployeeMatchUpdateModel> matches)
    {
        try
        {
            // null clears a match; an id must be a real INTECT employment id.
            if (matches != null && matches.Any(m => m.UserEmploymentId is <= 0))
            {
                return new OperationResult(false, localizationService.GetString("InvalidIntectEmploymentId"));
            }

            var wanted = (matches ?? new List<IntectEmployeeMatchUpdateModel>())
                .GroupBy(m => m.SdkSiteId)
                .ToDictionary(g => g.Key, g => g.Last().UserEmploymentId);
            var siteIds = wanted.Keys.ToList();

            var assignedSites = await dbContext.AssignedSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed && siteIds.Contains(x.SiteId))
                .ToListAsync();

            foreach (var assignedSite in assignedSites)
            {
                var employmentId = wanted[assignedSite.SiteId];
                if (assignedSite.IntectUserEmploymentId == employmentId)
                {
                    continue;
                }

                assignedSite.IntectUserEmploymentId = employmentId;
                await assignedSite.Update(dbContext);
                await PayrollTransferStatus.MarkPendingMoveAsync(dbContext, assignedSite.SiteId);
            }

            return new OperationResult(true, localizationService.GetString("IntectEmployeeMatchesUpdated"));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "IntectPushService.UpdateEmployeeMatches: catch");
            return new OperationResult(false, localizationService.GetString("ErrorWhileUpdatingIntectEmployeeMatches"));
        }
    }

    /// <summary>Null when INTECT is not the selected payroll system or its credentials are incomplete.</summary>
    private async Task<IIntectApiClient?> CreateClientAsync(CancellationToken ct)
    {
        var settings = await dbContext.PayrollIntegrationSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.WorkflowState != Constants.WorkflowStates.Removed, ct);

        if (settings == null
            || settings.PayrollSystem != IntectSystem
            || string.IsNullOrWhiteSpace(settings.ApiBaseUrl)
            || string.IsNullOrWhiteSpace(settings.ApiKey)
            || string.IsNullOrEmpty(settings.ApiSecret))
        {
            return null;
        }

        return clientFactory.Create(new IntectCredentials(
            settings.ApiBaseUrl, settings.ApiKey, settings.ApiSecret, settings.ExternalCompanyId));
    }

    /// <summary>SDK site id → stored INTECT employment, one entry per site even when it has several AssignedSite rows.</summary>
    private async Task<Dictionary<int, int?>> EmploymentBySiteAsync(CancellationToken ct)
    {
        var rows = await dbContext.AssignedSites
            .AsNoTracking()
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => new { x.SiteId, x.IntectUserEmploymentId })
            .ToListAsync(ct);

        return rows
            .GroupBy(x => x.SiteId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.IntectUserEmploymentId).FirstOrDefault(v => v.HasValue));
    }

    private async Task<Dictionary<int, string>> WorkerNamesAsync(IEnumerable<int> siteIds, CancellationToken ct)
    {
        var ids = siteIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var core = await coreHelper.GetCore();
        await using var sdkDbContext = core.DbContextHelper.GetDbContext();
        var sites = await sdkDbContext.Sites
            .AsNoTracking()
            .Where(s => s.MicrotingUid != null && ids.Contains(s.MicrotingUid.Value))
            .Select(s => new { Uid = s.MicrotingUid!.Value, s.Name })
            .ToListAsync(ct);

        return sites
            .GroupBy(s => s.Uid)
            .ToDictionary(g => g.Key, g => g.First().Name ?? string.Empty);
    }

    private async Task<Dictionary<int, int>> SiteByRegistrationAsync(List<PayrollTransferLine> logs, CancellationToken ct)
    {
        var registrationIds = logs.Select(l => l.PlanRegistrationId).Distinct().ToList();
        return await dbContext.PlanRegistrations
            .AsNoTracking()
            .Where(x => registrationIds.Contains(x.Id))
            .Select(x => new { x.Id, x.SdkSitId })
            .ToDictionaryAsync(x => x.Id, x => x.SdkSitId, ct);
    }

    /// <summary>
    /// Creates the chunk in one request. A batch rejected with a 4xx is retried one entry per
    /// request, so a single bad entry fails only its own line; any other failure leaves the whole
    /// chunk <see cref="PayrollTransferStatus.Unconfirmed"/>. An accepted entry whose id cannot be read back is
    /// <see cref="PayrollTransferStatus.Unconfirmed"/>: it probably exists, so it is never recreated.
    /// </summary>
    private async Task<List<LineOutcome>> CreateAsync(IIntectApiClient client,
        IReadOnlyList<(PayrollPayLine Line, IntectTimeEntry Entry)> chunk,
        Dictionary<(int, string), PayrollTransferLine> logByKey, CancellationToken ct)
    {
        var outcomes = new List<LineOutcome>();
        var created = await client.CreateTimeEntriesAsync(chunk.Select(c => c.Entry).ToList(), ct);

        if (!created.Success)
        {
            // Only a 4xx is a definite rejection. A timeout, a 5xx or an unreadable 2xx may mean
            // INTECT stored the entries, so retrying or recreating them could duplicate them.
            if (created.StatusCode is not (>= 400 and < 500))
            {
                foreach (var (line, _) in chunk)
                {
                    var key = (line.PlanRegistrationId, line.PayCode);
                    logByKey.TryGetValue(key, out var log);
                    logByKey[key] = await SaveLogAsync(log, line, PayrollTransferStatus.Unconfirmed, null, UnconfirmedError);
                    outcomes.Add(Outcome(line, IntectPushOutcome.Failed,
                        localizationService.GetString("IntectEntryUnconfirmed")) with { Unconfirmed = true });
                }

                return outcomes;
            }

            if (chunk.Count > 1)
            {
                foreach (var single in chunk)
                {
                    outcomes.AddRange(await CreateAsync(client, [single], logByKey, ct));
                }

                return outcomes;
            }

            var (failedLine, _) = chunk[0];
            var failedKey = (failedLine.PlanRegistrationId, failedLine.PayCode);
            logByKey.TryGetValue(failedKey, out var failedLog);
            logByKey[failedKey] = await SaveLogAsync(failedLog, failedLine, PayrollTransferStatus.Failed, null, created.Error);
            outcomes.Add(Outcome(failedLine, IntectPushOutcome.Failed, created.Error));
            return outcomes;
        }

        var ids = CorrelateIds(chunk.Select(c => c.Entry).ToList(), created.Value!);
        for (var i = 0; i < chunk.Count; i++)
        {
            var line = chunk[i].Line;
            var key = (line.PlanRegistrationId, line.PayCode);
            logByKey.TryGetValue(key, out var log);
            if (ids[i] is { } id)
            {
                logByKey[key] = await SaveLogAsync(log, line, PayrollTransferStatus.Sent,
                    id.ToString(CultureInfo.InvariantCulture), null);
                outcomes.Add(Outcome(line, IntectPushOutcome.Sent, null));
                continue;
            }

            logByKey[key] = await SaveLogAsync(log, line, PayrollTransferStatus.Unconfirmed, null, UnconfirmedError);
            outcomes.Add(Outcome(line, IntectPushOutcome.Failed,
                localizationService.GetString("IntectEntryUnconfirmed")) with { Unconfirmed = true });
        }

        return outcomes;
    }

    /// <summary>
    /// The INTECT id of each requested entry, by position: matched on ExternalIdentifier, else —
    /// when INTECT returned exactly one entry per request — the entry at the same position, if it
    /// carries no identifier of its own. Null when it cannot be told.
    /// </summary>
    private static int?[] CorrelateIds(IReadOnlyList<IntectTimeEntry> requested, IReadOnlyList<IntectTimeEntry> returned)
    {
        var idByExternal = returned
            .Where(e => e.Id > 0 && e.ExternalIdentifier != null)
            .GroupBy(e => e.ExternalIdentifier!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var positional = returned.Count == requested.Count;

        return requested
            .Select((entry, i) =>
                idByExternal.TryGetValue(entry.ExternalIdentifier!, out var id) ? id
                : positional && returned[i].Id > 0 && returned[i].ExternalIdentifier == null ? returned[i].Id
                : (int?)null)
            .ToArray();
    }

    /// <summary>
    /// Moves the entries of re-matched workers (<see cref="PayrollTransferStatus.PendingMove"/>): one
    /// bulk delete of the old entries, after which the lines are created again on the current
    /// employment by the main loop. A failed delete leaves them pending and nothing is recreated, so
    /// a move can never duplicate an entry. Workers without a current employment wait. Returns the
    /// outcomes of moved rows whose line no longer exists (Deleted, or Failed when the delete failed).
    /// </summary>
    private async Task<List<LineOutcome>> MovePendingAsync(IIntectApiClient client,
        List<PayrollTransferLine> scopedLogs, Dictionary<int, int> siteByRegistration,
        Dictionary<int, int?> employmentBySite, HashSet<(int, string)> lineKeys, CancellationToken ct)
    {
        var pending = scopedLogs
            .Where(l => l.Status == PayrollTransferStatus.PendingMove
                        && ParseRecordId(l.ExternalRecordId) != null
                        && employmentBySite.GetValueOrDefault(siteByRegistration[l.PlanRegistrationId]) != null)
            .ToList();
        if (pending.Count == 0)
        {
            return new List<LineOutcome>();
        }

        var deleted = await client.DeleteTimeEntriesAsync(
            pending.Select(l => ParseRecordId(l.ExternalRecordId)!.Value).ToList(), ct);
        var outcome = deleted.Success ? IntectPushOutcome.Deleted : IntectPushOutcome.Failed;
        var error = deleted.Success ? null : deleted.Error;

        var outcomes = new List<LineOutcome>();
        foreach (var log in pending)
        {
            log.Error = error;
            if (deleted.Success)
            {
                log.Status = PayrollTransferStatus.Deleted;
                log.ExternalRecordId = null;
                log.TransferredAt = DateTime.UtcNow;
            }

            await log.Update(dbContext);
            if (!lineKeys.Contains((log.PlanRegistrationId, log.PayCode)))
            {
                outcomes.Add(LogOutcome(log, siteByRegistration, outcome, error));
            }
        }

        return outcomes;
    }

    /// <summary>
    /// Deletes, in one bulk call, the INTECT entries whose line no longer exists in the period.
    /// <paramref name="scopedLogs"/> holds only the caller's sites, which are all still assigned, so
    /// removing a worker never wipes their INTECT entries and a manager never deletes another's.
    /// </summary>
    private async Task<List<LineOutcome>> DeleteVanishedAsync(IIntectApiClient client,
        List<PayrollTransferLine> scopedLogs, HashSet<(int, string)> lineKeys,
        Dictionary<int, int> siteByRegistration, CancellationToken ct)
    {
        // PendingMove rows are handled by MovePendingAsync; Unconfirmed rows have no record id.
        var candidates = scopedLogs
            .Where(l => l.Status is not (PayrollTransferStatus.Deleted or PayrollTransferStatus.PendingMove)
                        && !lineKeys.Contains((l.PlanRegistrationId, l.PayCode))
                        && ParseRecordId(l.ExternalRecordId) != null)
            .ToList();
        if (candidates.Count == 0)
        {
            return new List<LineOutcome>();
        }

        var deleted = await client.DeleteTimeEntriesAsync(
            candidates.Select(l => ParseRecordId(l.ExternalRecordId)!.Value).ToList(), ct);
        var status = deleted.Success ? PayrollTransferStatus.Deleted : PayrollTransferStatus.Failed;
        var outcome = deleted.Success ? IntectPushOutcome.Deleted : IntectPushOutcome.Failed;
        var error = deleted.Success ? null : deleted.Error;

        var outcomes = new List<LineOutcome>();
        foreach (var log in candidates)
        {
            log.Status = status;
            log.Error = error;
            if (deleted.Success)
            {
                log.TransferredAt = DateTime.UtcNow;
            }

            await log.Update(dbContext);
            outcomes.Add(LogOutcome(log, siteByRegistration, outcome, error));
        }

        return outcomes;
    }

    /// <summary>
    /// R7: a registration is marked transferred only when every one of its lines is in INTECT as
    /// computed. A registration with a failed or unconfirmed line, or whose lines were all deleted,
    /// is un-marked if it was marked.
    /// </summary>
    private async Task MarkTransferredAsync(List<LineOutcome> outcomes, HashSet<(int, string)> lineKeys, CancellationToken ct)
    {
        // Registration id → whether any of its current lines changed in INTECT this time.
        var toMark = new Dictionary<int, bool>();
        var toUnmark = new HashSet<int>();
        foreach (var group in outcomes.GroupBy(o => o.PlanRegistrationId))
        {
            if (group.Any(o => o.Outcome == IntectPushOutcome.Failed || o.Unconfirmed)
                || group.All(o => o.Outcome == IntectPushOutcome.Deleted))
            {
                toUnmark.Add(group.Key);
                continue;
            }

            var current = group.Where(o => lineKeys.Contains((o.PlanRegistrationId, o.PayCode))).ToList();
            if (current.Count > 0
                && current.All(o => o.Outcome is IntectPushOutcome.Sent or IntectPushOutcome.Updated or IntectPushOutcome.Unchanged))
            {
                toMark[group.Key] = current.Any(o => o.Outcome != IntectPushOutcome.Unchanged);
            }
        }

        if (toMark.Count == 0 && toUnmark.Count == 0)
        {
            return;
        }

        var ids = toMark.Keys.Concat(toUnmark).ToList();
        var registrations = await dbContext.PlanRegistrations
            .Where(x => ids.Contains(x.Id))
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        foreach (var registration in registrations)
        {
            if (toUnmark.Contains(registration.Id))
            {
                if (!registration.TransferredToPayroll)
                {
                    continue;
                }

                registration.TransferredToPayroll = false;
                registration.TransferredToPayrollAt = null;
            }
            // An all-Unchanged registration that is already marked keeps its original timestamp.
            else if (registration.TransferredToPayroll && !toMark[registration.Id])
            {
                continue;
            }
            else
            {
                registration.TransferredToPayroll = true;
                registration.TransferredToPayrollAt = now;
            }

            await registration.Update(dbContext);
        }
    }

    private async Task<PayrollTransferLine> SaveLogAsync(PayrollTransferLine? log, PayrollPayLine line, int status,
        string? externalRecordId, string? error)
    {
        var isNew = log == null;
        log ??= new PayrollTransferLine
        {
            PlanRegistrationId = line.PlanRegistrationId,
            PayCode = line.PayCode,
            PayrollSystem = IntectSystem
        };

        log.ExternalRecordId = externalRecordId;
        log.HoursInSecondsSent = line.HoursInSeconds;
        log.EntryDate = line.Date.Date;
        log.Status = status;
        log.Error = error;
        if (status == PayrollTransferStatus.Sent)
        {
            log.TransferredAt = DateTime.UtcNow;
        }

        if (isNew)
        {
            await log.Create(dbContext);
        }
        else
        {
            if (log.WorkflowState == Constants.WorkflowStates.Removed)
            {
                log.WorkflowState = Constants.WorkflowStates.Created;
            }

            await log.Update(dbContext);
        }

        return log;
    }

    private async Task<IntectPushResultModel> BuildResultAsync(List<LineOutcome> outcomes, CancellationToken ct)
    {
        var names = await WorkerNamesAsync(outcomes.Select(o => o.SdkSiteId), ct);
        return new IntectPushResultModel
        {
            Sent = outcomes.Count(o => o.Outcome == IntectPushOutcome.Sent),
            Updated = outcomes.Count(o => o.Outcome == IntectPushOutcome.Updated),
            Deleted = outcomes.Count(o => o.Outcome == IntectPushOutcome.Deleted),
            Unchanged = outcomes.Count(o => o.Outcome == IntectPushOutcome.Unchanged),
            Skipped = outcomes.Count(o => o.Outcome == IntectPushOutcome.Skipped),
            Failed = outcomes.Count(o => o.Outcome == IntectPushOutcome.Failed),
            Lines = outcomes
                .Select(o => new IntectPushLineModel
                {
                    SdkSiteId = o.SdkSiteId,
                    WorkerName = names.GetValueOrDefault(o.SdkSiteId, string.Empty),
                    Date = o.Date.Date,
                    PayCode = o.PayCode,
                    Hours = IntectPushMapper.Units(o.Seconds),
                    Outcome = o.Outcome,
                    Reason = o.Reason
                })
                .OrderBy(l => l.WorkerName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(l => l.Date)
                .ThenBy(l => l.PayCode, StringComparer.Ordinal)
                .ToList()
        };
    }

    private OperationDataResult<T> IntectFailure<T>(string? error) =>
        new(false, string.IsNullOrWhiteSpace(error)
            ? localizationService.GetString("IntectRequestFailed")
            : $"{localizationService.GetString("IntectRequestFailed")}: {error}");

    private static LineOutcome Outcome(PayrollPayLine line, string outcome, string? reason) =>
        new(line.SdkSiteId, line.PlanRegistrationId, line.Date, line.PayCode, line.HoursInSeconds, outcome, reason);

    private static LineOutcome LogOutcome(PayrollTransferLine log, Dictionary<int, int> siteByRegistration,
        string outcome, string? reason) =>
        new(siteByRegistration[log.PlanRegistrationId], log.PlanRegistrationId, log.EntryDate, log.PayCode,
            log.HoursInSecondsSent, outcome, reason);

    private static int? ParseRecordId(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
}
