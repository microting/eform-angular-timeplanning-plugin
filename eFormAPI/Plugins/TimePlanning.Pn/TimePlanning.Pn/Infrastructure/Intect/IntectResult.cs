#nullable enable
namespace TimePlanning.Pn.Infrastructure.Intect;

public sealed record IntectResult(bool Success, string? Error = null, int? StatusCode = null);

public sealed record IntectResult<T>(bool Success, T? Value, string? Error = null, int? StatusCode = null);
