#nullable enable
using System;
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

    public IIntectApiClient Create(IntectCredentials credentials)
    {
        var http = _httpClientFactory.CreateClient("intect");
        var baseUrl = credentials.BaseUrl.EndsWith('/') ? credentials.BaseUrl : credentials.BaseUrl + "/";
        http.BaseAddress = new Uri(baseUrl);
        return new IntectApiClient(http, credentials, _loggerFactory.CreateLogger<IntectApiClient>());
    }
}
