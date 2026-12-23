using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext.Security;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Services.Ai;

/// <summary>
/// Paginazione e aggregazione comuni dei costi OpenAI/Anthropic.
/// Mese = mese di calendario UTC (inizio mese 00:00 UTC → adesso).
/// Settimana = ultimi 7 giorni UTC (data ≥ oggi−6, oggi incluso).
/// Bucket fuori dall'intervallo richiesto vengono ignorati; eventuali pagine mancanti o
/// errori vengono segnalati in Status (con la parola "troncati" se resta has_more).
/// </summary>
internal static class CostReportFetcher
{
    public const int MaxPages = 10;
    public const int PageLimit = 31;

    public static async Task<CostFetchOutcome> FetchAsync(
        HttpClient http,
        string providerName,
        string host,
        bool anthropic,
        IReadOnlyDictionary<string, string> headers,
        string unauthorizedMessage,
        Func<string?, Uri> buildUri,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var outcome = new CostFetchOutcome();
        var today = DateOnly.FromDateTime(utcNow.UtcDateTime);
        var monthStart = new DateOnly(utcNow.Year, utcNow.Month, 1);
        var weekStart = today.AddDays(-6);
        var rangeStart = monthStart < weekStart ? monthStart : weekStart;
        var daily = new Dictionary<DateOnly, double>();
        bool anyPageOk = false;
        string? page = null;

        try
        {
            for (int pageNo = 1; pageNo <= MaxPages; pageNo++)
            {
                if (ct.IsCancellationRequested)
                {
                    outcome.AddProblem("richiesta annullata");
                    break;
                }
                Uri uri;
                try
                {
                    uri = buildUri(page);
                    NetworkPolicy.EnsureEndpoint(uri, host);
                }
                catch (Exception)
                {
                    outcome.AddProblem("endpoint non consentito");
                    break;
                }

                var result = await AiHttp.GetAsync(http, uri, host, headers, ct).ConfigureAwait(false);
                if (!result.Ok)
                {
                    outcome.AddProblem(AiHttp.Describe(result, unauthorizedMessage));
                    break;
                }
                if (!CostReportParser.TryParsePage(result.Body, anthropic, out var parsed, out string pageError))
                {
                    outcome.AddProblem(pageError);
                    break;
                }
                anyPageOk = true;
                foreach (var kv in parsed.Amounts)
                {
                    // Prudenza: niente date future o fuori dall'intervallo richiesto.
                    if (kv.Key < rangeStart || kv.Key > today) continue;
                    if (!double.IsFinite(kv.Value) || kv.Value < 0) continue;
                    double merged = daily.TryGetValue(kv.Key, out double old) ? old + kv.Value : kv.Value;
                    if (!double.IsFinite(merged)) continue;
                    daily[kv.Key] = merged;
                }

                if (!parsed.HasMore) break;
                if (parsed.NextPage == null)
                {
                    outcome.AddProblem("risultato troncato (cursore di paginazione mancante)");
                    break;
                }
                if (pageNo == MaxPages)
                {
                    outcome.AddProblem($"risultato troncato (limite di {MaxPages} pagine)");
                    break;
                }
                if (string.Equals(parsed.NextPage, page, StringComparison.Ordinal))
                {
                    outcome.AddProblem("risultato troncato (cursore di paginazione ripetuto)");
                    break;
                }
                page = parsed.NextPage;
            }
        }
        catch (OperationCanceledException)
        {
            outcome.AddProblem(ct.IsCancellationRequested ? "richiesta annullata" : "timeout della richiesta (20 s)");
        }
        catch (Exception)
        {
            outcome.AddProblem("errore imprevisto");
        }

        // Dati parziali: se almeno una pagina è stata letta e contiene importi validi nell'intervallo,
        // si mostrano i valori accumulati; lo Status segnala l'eventuale errore o troncamento.
        if (anyPageOk && daily.Count > 0)
        {
            double month = 0, week = 0;
            foreach (var kv in daily)
            {
                if (kv.Key >= monthStart && kv.Key <= today) month += kv.Value;
                if (kv.Key >= weekStart && kv.Key <= today) week += kv.Value;
            }
            if (!double.IsFinite(month)) month = 0;
            if (!double.IsFinite(week)) week = 0;
            outcome.HasData = true;
            outcome.MonthValue = month;
            outcome.WeekValue = week;
            outcome.MonthText = Formats.Money(month);
            outcome.WeekText = Formats.Money(week);
        }
        outcome.Status = outcome.Problems.Count > 0
            ? providerName + ": " + string.Join("; ", outcome.Problems)
            : "";
        return outcome;
    }
}
