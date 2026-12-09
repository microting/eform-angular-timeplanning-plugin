#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TimePlanning.Pn.Infrastructure.Intect;

public interface IIntectApiClient
{
    Task<IntectResult> TestConnectionAsync(CancellationToken ct = default);
    Task<IntectResult<IReadOnlyList<IntectEmployment>>> GetEmploymentsAsync(CancellationToken ct = default);
    Task<IntectResult<IReadOnlyList<IntectTimeEntryType>>> GetTimeEntryTypesAsync(CancellationToken ct = default);
    Task<IntectResult<int>> GetHoursUnitTypeIdAsync(CancellationToken ct = default);
    Task<IntectResult<IReadOnlyList<IntectTimeEntry>>> CreateTimeEntriesAsync(IReadOnlyList<IntectTimeEntry> entries, CancellationToken ct = default);
    Task<IntectResult> PatchTimeEntryAsync(int id, decimal units, int timeEntryTypeId, CancellationToken ct = default);
    Task<IntectResult> DeleteTimeEntriesAsync(IReadOnlyList<int> recordIds, CancellationToken ct = default);
}
