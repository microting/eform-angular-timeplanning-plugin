#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace TimePlanning.Pn.Infrastructure.Intect;

/// <summary>
/// Thin client for the INTECT REST API. Never throws except for caller cancellation and
/// never logs credentials, tokens, headers or bodies (only method, relative path, status code).
/// </summary>
public sealed class IntectApiClient : IIntectApiClient
{
    internal const string UserAgent = "Microting-TimePlanning-Intect/1.0";

    // INTECT's wire format is PascalCase, so serialization must not apply any naming policy.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = null
    };

    private readonly HttpClient _http;
    private readonly IntectCredentials _creds;
    private readonly ILogger<IntectApiClient> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;

    public IntectApiClient(HttpClient http, IntectCredentials creds, ILogger<IntectApiClient> logger)
    {
        _http = http;
        _creds = creds;
        _logger = logger;
    }

    private sealed record Raw(bool Success, int? StatusCode, string Body, string? Error);

    private sealed record UnitTypeDto(int Id, string? Key);

    public async Task<IntectResult> TestConnectionAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _token = null;
            var login = await LoginAsync(ct);
            return login.Success ? new IntectResult(true) : new IntectResult(false, login.Error, login.StatusCode);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntectResult<IReadOnlyList<IntectEmployment>>> GetEmploymentsAsync(CancellationToken ct = default) =>
        await GetListAsync<IntectEmployment>("api/employments/simple", ct);

    public async Task<IntectResult<IReadOnlyList<IntectTimeEntryType>>> GetTimeEntryTypesAsync(CancellationToken ct = default) =>
        await GetListAsync<IntectTimeEntryType>("api/timeentrytypes", ct);

    public async Task<IntectResult<int>> GetHoursUnitTypeIdAsync(CancellationToken ct = default)
    {
        var list = await GetListAsync<UnitTypeDto>("api/staticdata/UnitType", ct);
        if (!list.Success)
        {
            return new IntectResult<int>(false, 0, list.Error, list.StatusCode);
        }

        var hours = list.Value!.FirstOrDefault(u => string.Equals(u.Key, "Hours", StringComparison.OrdinalIgnoreCase));
        return hours == null
            ? new IntectResult<int>(false, 0, "INTECT has no Hours unit type", list.StatusCode)
            : new IntectResult<int>(true, hours.Id, null, list.StatusCode);
    }

    public async Task<IntectResult<IReadOnlyList<IntectTimeEntry>>> CreateTimeEntriesAsync(
        IReadOnlyList<IntectTimeEntry> entries, CancellationToken ct = default)
    {
        var payload = entries.Select(e => new
        {
            e.UserEmploymentId,
            EntryDate = e.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            e.TimeEntryTypeId,
            e.Units,
            e.UnitTypeId,
            e.ExternalIdentifier,
            e.Description
        }).ToList();

        var raw = await SendAsync(() => Json(HttpMethod.Post, "api/timeentry/batch", payload), ct);
        return ParseList<IntectTimeEntry>(raw);
    }

    public async Task<IntectResult> PatchTimeEntryAsync(int id, decimal units, int timeEntryTypeId, CancellationToken ct = default)
    {
        var raw = await SendAsync(
            () => Json(new HttpMethod("PATCH"), "api/timeentry", new { Id = id, Units = units, TimeEntryTypeId = timeEntryTypeId }), ct);
        return new IntectResult(raw.Success, raw.Error, raw.StatusCode);
    }

    public async Task<IntectResult> DeleteTimeEntriesAsync(IReadOnlyList<int> recordIds, CancellationToken ct = default)
    {
        var raw = await SendAsync(() => Json(HttpMethod.Delete, "api/timeentry/delete", new { RecordIds = recordIds }), ct);
        return new IntectResult(raw.Success, raw.Error, raw.StatusCode);
    }

    private async Task<IntectResult<IReadOnlyList<T>>> GetListAsync<T>(string path, CancellationToken ct)
    {
        var raw = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), ct);
        return ParseList<T>(raw);
    }

    private static IntectResult<IReadOnlyList<T>> ParseList<T>(Raw raw)
    {
        if (!raw.Success)
        {
            return new IntectResult<IReadOnlyList<T>>(false, null, raw.Error, raw.StatusCode);
        }

        try
        {
            // Null array elements are dropped so callers can dereference every item.
            var items = (JsonSerializer.Deserialize<List<T?>>(raw.Body, JsonOptions) ?? new List<T?>())
                .Where(item => item != null)
                .Select(item => item!)
                .ToList();
            return new IntectResult<IReadOnlyList<T>>(true, items, null, raw.StatusCode);
        }
        catch (JsonException)
        {
            return new IntectResult<IReadOnlyList<T>>(false, null, "INTECT returned an unreadable response", raw.StatusCode);
        }
    }

    private static HttpRequestMessage Json(HttpMethod method, string path, object payload) =>
        new(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };

    /// <summary>
    /// Sends a request with the session token. Logs in lazily; on a 401 logs in again once and
    /// retries once. A second 401 is returned as a failure.
    /// </summary>
    private async Task<Raw> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var relogged = false;
            while (true)
            {
                if (_token == null)
                {
                    var login = await LoginAsync(ct);
                    if (!login.Success)
                    {
                        return new Raw(false, login.StatusCode, string.Empty, login.Error);
                    }
                }

                using var request = build();
                request.Headers.Authorization = new AuthenticationHeaderValue("Token", _token);
                var raw = await ExecuteAsync(request, ct);
                if (raw.StatusCode == (int)HttpStatusCode.Unauthorized && !relogged)
                {
                    relogged = true;
                    _token = null;
                    continue;
                }

                return raw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A non-empty string "Token" property of <paramref name="parent"/>.</summary>
    private static bool TryGetToken(JsonElement parent, out string? token)
    {
        token = parent.ValueKind == JsonValueKind.Object
                && parent.TryGetProperty("Token", out var t)
                && t.ValueKind == JsonValueKind.String
            ? t.GetString()
            : null;
        return !string.IsNullOrEmpty(token);
    }

    private async Task<Raw> LoginAsync(CancellationToken ct)
    {
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(_creds.Username + ":" + _creds.Password));
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/login");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        var raw = await ExecuteAsync(request, ct);
        if (!raw.Success)
        {
            return raw;
        }

        string? token = null;
        var requiresTwoFactor = false;
        try
        {
            using var doc = JsonDocument.Parse(raw.Body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                // Recorded from INTECT: top-level "Token"; the Swagger-suggested SignOnToken.Token is still accepted.
                if (!TryGetToken(root, out token) && root.TryGetProperty("SignOnToken", out var sot))
                {
                    TryGetToken(sot, out token);
                }

                requiresTwoFactor = root.TryGetProperty("RequiresTwoFactorAuthentication", out var tfa)
                                    && tfa.ValueKind == JsonValueKind.True;
            }
        }
        catch (JsonException)
        {
            // handled below as a missing token
        }

        // An integration cannot answer an SMS code, and the session is unusable until it is validated.
        if (requiresTwoFactor)
        {
            return new Raw(false, raw.StatusCode, string.Empty,
                "The INTECT user requires two-factor login; use a user without it");
        }

        if (string.IsNullOrEmpty(token))
        {
            return new Raw(false, raw.StatusCode, string.Empty, "INTECT login returned no token");
        }

        _token = token;

        if (_creds.CompanyId.HasValue)
        {
            using var switchRequest = new HttpRequestMessage(HttpMethod.Post, $"api/auth/company/{_creds.CompanyId.Value}");
            switchRequest.Headers.Authorization = new AuthenticationHeaderValue("Token", _token);
            var switched = await ExecuteAsync(switchRequest, ct);
            if (!switched.Success)
            {
                _token = null;
                return switched;
            }
        }

        return raw;
    }

    private async Task<Raw> ExecuteAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri?.ToString() ?? string.Empty;
        // Cloudflare in front of INTECT rejects requests without a User-Agent (403, error 1010).
        request.Headers.UserAgent.ParseAdd(UserAgent);
        try
        {
            using var response = await _http.SendAsync(request, ct);
            var code = (int)response.StatusCode;
            var body = response.Content == null ? string.Empty : await response.Content.ReadAsStringAsync(ct);
            _logger.LogInformation("INTECT {Method} {Path} -> {StatusCode}", request.Method.Method, path, code);
            return response.IsSuccessStatusCode
                ? new Raw(true, code, body, null)
                : new Raw(false, code, body, ErrorFrom(code, body));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning("INTECT {Method} {Path} did not respond ({ExceptionType})",
                request.Method.Method, path, ex.GetType().Name);
            return new Raw(false, null, string.Empty, "INTECT did not respond");
        }
    }

    private static string ErrorFrom(int code, string body)
    {
        var trimmed = body.Trim();
        if (trimmed.Length == 0)
        {
            return $"INTECT returned {code}";
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("Message", out var msg)
                && msg.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(msg.GetString()))
            {
                return msg.GetString()!;
            }
        }
        catch (JsonException)
        {
            // plain text body
        }

        return trimmed.Length > 500 ? trimmed[..500] : trimmed;
    }
}
