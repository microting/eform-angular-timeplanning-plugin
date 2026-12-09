#nullable enable
using System;
using System.Linq;
using System.Net.Http;
using Microsoft.Extensions.Logging;

namespace TimePlanning.Pn.Infrastructure.Intect;

public sealed class IntectApiClientFactory : IIntectApiClientFactory
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;

    public IntectApiClientFactory(IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory)
    {
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
    }

    private static readonly string[] AllowedHosts = { "api.intect.app", "api.testintect.app" };

    public IIntectApiClient Create(IntectCredentials credentials)
    {
        // The base URL is an admin-entered setting and the login sends Basic user:password to it,
        // so only the known INTECT hosts over https are accepted; anything else never gets a request.
        var raw = credentials.BaseUrl ?? string.Empty;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0
            || !AllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            return new RejectedIntectApiClient();
        }

        var http = _httpClientFactory.CreateClient("intect");
        // Only scheme + host are kept: any path, query or fragment would corrupt relative request URIs.
        http.BaseAddress = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
        return new IntectApiClient(http, credentials, _loggerFactory.CreateLogger<IntectApiClient>());
    }
}
