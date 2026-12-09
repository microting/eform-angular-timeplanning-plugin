#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TimePlanning.Pn.Infrastructure.Intect;

/// <summary>
/// Returned for a disallowed base URL: every call fails and no HTTP request is ever made.
/// </summary>
internal sealed class RejectedIntectApiClient : IIntectApiClient
{
    private const string Message = "INTECT base URL is not allowed";

    public Task<IntectResult> TestConnectionAsync(CancellationToken ct = default) => Task.FromResult(Fail());

    public Task<IntectResult<IReadOnlyList<IntectEmployment>>> GetEmploymentsAsync(CancellationToken ct = default) =>
        Task.FromResult(Fail<IReadOnlyList<IntectEmployment>>());

    public Task<IntectResult<IReadOnlyList<IntectTimeEntryType>>> GetTimeEntryTypesAsync(CancellationToken ct = default) =>
        Task.FromResult(Fail<IReadOnlyList<IntectTimeEntryType>>());

    public Task<IntectResult<int>> GetHoursUnitTypeIdAsync(CancellationToken ct = default) =>
        Task.FromResult(Fail<int>());

    public Task<IntectResult<IReadOnlyList<IntectTimeEntry>>> CreateTimeEntriesAsync(
        IReadOnlyList<IntectTimeEntry> entries, CancellationToken ct = default) =>
        Task.FromResult(Fail<IReadOnlyList<IntectTimeEntry>>());

    public Task<IntectResult> PatchTimeEntryAsync(int id, decimal units, int timeEntryTypeId, CancellationToken ct = default) =>
        Task.FromResult(Fail());

    public Task<IntectResult> DeleteTimeEntriesAsync(IReadOnlyList<int> recordIds, CancellationToken ct = default) =>
        Task.FromResult(Fail());

    private static IntectResult Fail() => new(false, Message);

    private static IntectResult<T> Fail<T>() => new(false, default, Message);
}
