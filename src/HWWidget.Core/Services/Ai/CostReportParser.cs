using System;
using System.Collections.Generic;
using System.Text.Json;

namespace HWWidgetNext.Services.Ai;

/// <summary>Una pagina di costi già letta: importi validi per giorno (UTC), flag di paginazione.</summary>
internal sealed class CostPage
{
    public bool HasMore { get; init; }
    public string? NextPage { get; init; }
    public Dictionary<DateOnly, double> Amounts { get; } = new();
}

/// <summary>Risultato aggregato di un provider di costi (OpenAI o Anthropic).</summary>
internal sealed class CostFetchOutcome
{
    public double MonthValue { get; set; }
    public double WeekValue { get; set; }
    public bool HasData { get; set; }
    public string MonthText { get; set; } = "";
    public string WeekText { get; set; } = "";
    public string Status { get; set; } = "";
    public List<string> Problems { get; } = new();

    public void AddProblem(string problem)
    {
        if (problem.Length == 0 || Problems.Contains(problem)) return;
        Problems.Add(problem);
    }
}

/// <summary>
/// Parser tollerante ma prudente delle pagine di costo OpenAI/Anthropic:
/// - data/ora del bucket: OpenAI start_time Unix, Anthropic starting_at RFC3339 (accetta anche l'altro);
/// - amount: numero, stringa decimale oppure oggetto { value }, in risultati annidati;
/// - scarta importi non finiti, negativi o non parsabili; salta bucket senza data o senza risultati validi;
/// - has_more/next_page per la paginazione.
/// Nessun corpo viene restituito nei messaggi di errore.
/// </summary>
internal static class CostReportParser
{
    public static bool TryParsePage(string json, bool anthropic, out CostPage page, out string error)
    {
        page = new CostPage();
        error = "";
        if (string.IsNullOrEmpty(json))
        {
            error = "risposta non valida (vuota)";
            return false;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            error = "risposta non valida (JSON non valido)";
            return false;
        }
        catch (Exception)
        {
            error = "risposta non valida (JSON non leggibile)";
            return false;
        }
        using (doc)
        {
            try
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    error = "risposta non valida (radice non valida)";
                    return false;
                }
                if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                {
                    error = "risposta non valida (data mancante)";
                    return false;
                }
                bool hasMore = root.TryGetProperty("has_more", out var hasMoreEl) && hasMoreEl.ValueKind == JsonValueKind.True;
                string? nextPage = null;
                if (root.TryGetProperty("next_page", out var nextEl) && nextEl.ValueKind == JsonValueKind.String)
                {
                    string s = (nextEl.GetString() ?? "").Trim();
                    if (s.Length > 0) nextPage = s;
                }

                var amounts = new Dictionary<DateOnly, double>();
                foreach (var bucket in data.EnumerateArray())
                {
                    if (bucket.ValueKind != JsonValueKind.Object) continue;
                    if (!TryBucketDate(bucket, anthropic, out DateOnly date)) continue;
                    if (!bucket.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) continue;
                    double daySum = 0;
                    int valid = 0;
                    foreach (var result in results.EnumerateArray())
                    {
                        if (result.ValueKind != JsonValueKind.Object) continue;
                        if (!TryResultAmount(result, out double amount)) continue;
                        if (!double.IsFinite(amount) || amount < 0 || amount > 1e15) continue;
                        if (!double.IsFinite(daySum + amount)) continue;
                        daySum += amount;
                        valid++;
                    }
                    if (valid == 0) continue;
                    amounts[date] = amounts.TryGetValue(date, out double old) ? old + daySum : daySum;
                }
                page = new CostPage { HasMore = hasMore, NextPage = nextPage };
                foreach (var kv in amounts) page.Amounts[kv.Key] = kv.Value;
                return true;
            }
            catch (Exception)
            {
                error = "risposta non valida (struttura non riconosciuta)";
                return false;
            }
        }
    }

    private static bool TryBucketDate(JsonElement bucket, bool anthropic, out DateOnly date)
    {
        date = default;
        if (anthropic)
        {
            if (bucket.TryGetProperty("starting_at", out var startingAt) && JsonRead.TryDateText(startingAt, out date)) return true;
            if (bucket.TryGetProperty("start_time", out var startTime))
            {
                if (JsonRead.TryUnixSecondsDate(startTime, out date)) return true;
                if (JsonRead.TryDateText(startTime, out date)) return true;
            }
            return false;
        }
        if (bucket.TryGetProperty("start_time", out var st))
        {
            if (JsonRead.TryUnixSecondsDate(st, out date)) return true;
            if (JsonRead.TryDateText(st, out date)) return true;
        }
        if (bucket.TryGetProperty("starting_at", out var sa) && JsonRead.TryDateText(sa, out date)) return true;
        return false;
    }

    private static bool TryResultAmount(JsonElement result, out double amount)
    {
        amount = 0;
        if (!result.TryGetProperty("amount", out var a)) return false;
        if (a.ValueKind == JsonValueKind.Object)
            return a.TryGetProperty("value", out var v) && JsonRead.TryNumber(v, out amount);
        return JsonRead.TryNumber(a, out amount);
    }
}
