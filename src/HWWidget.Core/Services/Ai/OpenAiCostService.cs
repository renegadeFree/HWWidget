using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext.Security;

namespace HWWidgetNext.Services.Ai;

/// <summary>
/// Costi OpenAI del mese di calendario UTC e degli ultimi 7 giorni.
/// GET https://api.openai.com/v1/organization/costs con Authorization: Bearer (solo su quell'host).
/// </summary>
internal sealed class OpenAiCostService
{
    public const string Host = "api.openai.com";
    public const string Endpoint = "https://api.openai.com/v1/organization/costs";
    public const string UnauthorizedMessage = "chiave OpenAI non valida o non autorizzata";

    private readonly HttpClient _http;

    public OpenAiCostService(HttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

    public Task<CostFetchOutcome> FetchAsync(string apiKey, DateTimeOffset utcNow, CancellationToken ct = default)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Authorization"] = "Bearer " + apiKey,
        };
        long from = new DateTimeOffset(utcNow.Year, utcNow.Month, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        long to = utcNow.ToUnixTimeSeconds();
        return CostReportFetcher.FetchAsync(_http, "OpenAI", Host, anthropic: false, headers, UnauthorizedMessage,
            page => BuildUri(from, to, page), utcNow, ct);
    }

    internal static Uri BuildUri(long fromUnix, long toUnix, string? page)
    {
        string url = Endpoint +
                     "?start_time=" + fromUnix.ToString(CultureInfo.InvariantCulture) +
                     "&end_time=" + toUnix.ToString(CultureInfo.InvariantCulture) +
                     "&bucket_width=1d&limit=" + CostReportFetcher.PageLimit.ToString(CultureInfo.InvariantCulture) +
                     (page == null ? "" : "&page=" + Uri.EscapeDataString(page));
        var uri = new Uri(url, UriKind.Absolute);
        NetworkPolicy.EnsureEndpoint(uri, Host);
        return uri;
    }
}
