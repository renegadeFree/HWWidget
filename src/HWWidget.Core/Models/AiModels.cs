using System;
using System.Collections.Generic;
using System.Linq;

namespace HWWidgetNext.Models;

/// <summary>Segreti persistenti. Mai serializzati in chiaro, mai mostrati in UI o log.</summary>
public sealed class AiSecrets
{
    public string DeepSeekApiKey { get; set; } = "";
    public string DeepSeekUsageToken { get; set; } = "";
    public string OpenAiAdminKey { get; set; } = "";
    public string AnthropicAdminKey { get; set; } = "";

    public bool HasAny => DeepSeekApiKey.Length > 0 || DeepSeekUsageToken.Length > 0 ||
                          OpenAiAdminKey.Length > 0 || AnthropicAdminKey.Length > 0;

    public AiSecrets Clone() => new()
    {
        DeepSeekApiKey = DeepSeekApiKey,
        DeepSeekUsageToken = DeepSeekUsageToken,
        OpenAiAdminKey = OpenAiAdminKey,
        AnthropicAdminKey = AnthropicAdminKey,
    };

    public static string NormalizeToken(string? raw)
    {
        string t = (raw ?? "").Trim().Trim('"', '\'');
        if (t.StartsWith('{'))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(t);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("value", out var v) &&
                    v.ValueKind == System.Text.Json.JsonValueKind.String)
                    t = (v.GetString() ?? "").Trim();
            }
            catch { }
        }
        return NormalizeSecret(t);
    }

    /// <summary>Rimuove spazi/controlli e rifiuta valori che possano iniettare header o file.</summary>
    public static string NormalizeSecret(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string t = raw.Trim();
        if (t.Length > 8192) return "";
        foreach (char c in t)
            if (char.IsControl(c) || c is '\r' or '\n') return "";
        return t;
    }

    public void Normalize()
    {
        DeepSeekApiKey = NormalizeSecret(DeepSeekApiKey);
        DeepSeekUsageToken = NormalizeToken(DeepSeekUsageToken);
        OpenAiAdminKey = NormalizeSecret(OpenAiAdminKey);
        AnthropicAdminKey = NormalizeSecret(AnthropicAdminKey);
    }

    /// <summary>Non restituisce mai i valori: solo quali campi sono presenti.</summary>
    public string PresenceSummary() => string.Join(" · ", new[]
    {
        ("DeepSeek API", DeepSeekApiKey.Length > 0),
        ("DeepSeek utilizzo", DeepSeekUsageToken.Length > 0),
        ("OpenAI", OpenAiAdminKey.Length > 0),
        ("Anthropic", AnthropicAdminKey.Length > 0),
    }.Select(x => $"{x.Item1}: {(x.Item2 ? "presente" : "assente")}"));
}

public sealed class DeepSeekModel
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public double Tokens { get; set; }
    public double Requests { get; set; }
    public double Hit { get; set; }
    public double Miss { get; set; }
    public double Out { get; set; }
    public double Cost { get; set; }
    public double HitPct => Tokens > 0 ? Hit / Tokens * 100 : 0;
    public double MissPct => Tokens > 0 ? Miss / Tokens * 100 : 0;
    public double OutPct => Tokens > 0 ? Out / Tokens * 100 : 0;
}

public sealed class DeepSeekDay
{
    public DateOnly Date { get; set; }
    public double Tokens { get; set; }
    public double Cost { get; set; }
    public string Label { get; set; } = "";
}

public sealed class DeepSeekUsage
{
    public string Balance { get; set; } = "";
    public string Currency { get; set; } = "";
    public string Spent { get; set; } = "";
    public double BalanceValue { get; set; }
    public bool Available { get; set; }
    public string TodayCost { get; set; } = "";
    public string MonthCost { get; set; } = "";
    public double TodayValue { get; set; }
    public double MonthValue { get; set; }
    public List<DeepSeekModel> Models { get; set; } = new();
    public List<DeepSeekDay> Days { get; set; } = new();
    public string Status { get; set; } = "";
    public DateTime FetchedUtc { get; set; }
    public bool UsageOk { get; set; }
    public bool HasUsage => Models.Count > 0 || Days.Count > 0;
    public static DeepSeekUsage Empty => new();
}

public sealed class AiSnapshot
{
    public DateTime FetchedUtc { get; set; }
    public string Status { get; set; } = "";
    public DeepSeekUsage Deep { get; set; } = new();

    public string DeepSeekBalance { get; set; } = "";
    public double DeepSeekValue { get; set; }
    public string DeepSeekSpent { get; set; } = "";

    public string OpenAiWeek { get; set; } = "";
    public string OpenAiMonth { get; set; } = "";
    public double OpenAiWeekValue { get; set; }
    public double OpenAiMonthValue { get; set; }

    public string AnthropicWeek { get; set; } = "";
    public string AnthropicMonth { get; set; } = "";
    public double AnthropicWeekValue { get; set; }
    public double AnthropicMonthValue { get; set; }

    public string CodexTokens { get; set; } = "";
    public string ClaudeTokens { get; set; } = "";
    public double CodexTokensValue { get; set; }
    public double ClaudeTokensValue { get; set; }
    public double CodexWeekTokens { get; set; }

    public static AiSnapshot Empty => new();
}
