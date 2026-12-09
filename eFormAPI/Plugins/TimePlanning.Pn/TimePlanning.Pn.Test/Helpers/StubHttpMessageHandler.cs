#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http;
using System.Text;

namespace TimePlanning.Pn.Test.Helpers;

public sealed record RecordedRequest(
    HttpMethod Method,
    string Path,
    IReadOnlyDictionary<string, string> Headers,
    string Body);

/// <summary>
/// Hand-rolled HttpMessageHandler: replies from a queue and records every request.
/// </summary>
public sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
    public List<RecordedRequest> Requests { get; } = new();

    public StubHttpMessageHandler Enqueue(Func<HttpRequestMessage, HttpResponseMessage> response)
    {
        _responses.Enqueue(response);
        return this;
    }

    public StubHttpMessageHandler Enqueue(HttpResponseMessage response) => Enqueue(_ => response);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
        var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsolutePath, headers, body));
        if (_responses.Count == 0)
        {
            throw new InvalidOperationException("StubHttpMessageHandler: no response queued for " + request.Method + " " + request.RequestUri!.AbsolutePath);
        }
        return _responses.Dequeue()(request);
    }

    /// <summary>
    /// Builds a JSON response. The second argument is either a fixture file name under
    /// Fixtures/Intect (when it ends with .json) or literal body text.
    /// </summary>
    public static HttpResponseMessage Json(int status, string fixtureFileOrJson)
    {
        var text = fixtureFileOrJson.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Intect", fixtureFileOrJson))
            : fixtureFileOrJson;
        return new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(text, Encoding.UTF8, "application/json")
        };
    }

    public static HttpResponseMessage Empty(int status) => new((HttpStatusCode)status);
}
