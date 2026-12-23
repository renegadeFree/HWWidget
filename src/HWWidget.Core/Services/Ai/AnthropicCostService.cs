using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext.Security;

namespace HWWidgetNext.Services.Ai;

/// <summary>
/// Costi Anthropic del mese di calendario UTC e degli ultimi 7 giorni.
/// GET https://api.anthropic.com/v1/organizations/cost_report con x-api-key e
/// anthropic-version: 2023-06-01 (solo su quell'host, mai Authorization).
/// </summary>
internal sealed class AnthropicCostService
{
    public const string Host = "api.anthropic.com";
    public const string Endpoint = "https://api.anthropic.com/v1/organizations/cost_report";
    public const string AnthropicVersion = "2023-06-01";
    public const string UnauthorizedMessage = "chiave Anthropic non valida o non autorizzata";

    private readonly HttpClient _http;

    public AnthropicCostService(HttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

    public Task<CostFetchOutcome> FetchAsync(string apiKey, DateTimeOffset utcNow, CancellationToken ct = default)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["x-api-key"] = apiKey,
            ["anthropic-version"] = AnthropicVersion,
        };
        string startingAt = new DateTimeOffset(utcNow.Year, utcNow.Month, 1, 0, 0, 0, TimeSpan.Zero)
            .ToString("yyyy-MM-dd'T'00:00:00'Z'", CultureInfo.InvariantCulture);
        return CostReportFetcher.FetchAsync(_http, "Anthropic", Host, anthropic: true, headers, UnauthorizedMessage,
            page => BuildUri(startingAt, page), utcNow, ct);
    }

    internal static Uri BuildUri(string startingAt, string? page)
    {
        string url = Endpoint +
                     "?starting_at=" + startingAt +
                     "&bucket_width=1d&limit=" + CostReportFetcher.PageLimit.ToString(CultureInfo.InvariantCulture) +
                     (page == null ? "" : "&page=" + Uri.EscapeDataString(page));
        var uri = new Uri(url, UriKind.Absolute);
        NetworkPolicy.EnsureEndpoint(uri, Host);
        return uri;
    }
}
