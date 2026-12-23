using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using HWWidgetNext.Models;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Services.Ai;

/// <summary>
/// Parser fail-closed delle risposte DeepSeek.
/// amount: data.biz_data = { total: [{model, usage:[{type, amount}]}], days: [{date, data:[...]}] }
/// cost:   data.biz_data = [ { currency?, total:[...], days:[...] }, ... ] (un blocco per valuta)
/// Entrambe le risposte devono avere code numerico == 0, data.biz_data presente e dati non vuoti
/// con la struttura attesa. In caso di errore <see cref="TryParseUsage"/> restituisce false con
/// un messaggio utente senza corpi né segreti, e non popola modelli/giorni.
/// </summary>
internal static class DeepSeekParser
{
    private const string AmountLabel = "di uso";
    private const string CostLabel = "dei costi";

    public static string NormalizeCurrency(string? currency)
    {
        string c = (currency ?? "").Trim();
        if (c.Length == 3)
        {
            bool letters = true;
            foreach (char ch in c)
                if (!char.IsLetter(ch)) { letters = false; break; }
            if (letters) return c.ToUpperInvariant();
        }
        return c;
    }

    /// <summary>Valida e applica amount+cost a <paramref name="usage"/>; true solo se tutto è valido.</summary>
    public static bool TryParseUsage(string amountJson, string costJson, DeepSeekUsage usage, DateTime localNow, out string error)
    {
        error = "";
        if (usage == null) { error = "stato di utilizzo mancante"; return false; }
        usage.UsageOk = false;
        if (!TryValidateAmount(amountJson, out error)) return false;
        if (!TryValidateCost(costJson, NormalizeCurrency(usage.Currency), out _, out error)) return false;
        return TryBuild(amountJson, costJson, usage, localNow, out error);
    }

    // ------------------------------------------------------------------ validazione

    public static bool TryValidateAmount(string json, out string error)
    {
        error = "";
        if (!TryOpenEnvelope(json, AmountLabel, cost: false, out var doc, out var biz, out error))
        {
            doc?.Dispose();
            return false;
        }
        using (doc)
        {
            return TryValidateAmountBlock(biz, out error);
        }
    }

    public static bool TryValidateCost(string json, string preferredCurrency, out string chosenCurrency, out string error)
    {
        chosenCurrency = "";
        error = "";
        if (!TryOpenEnvelope(json, CostLabel, cost: true, out var doc, out var biz, out error))
        {
            doc?.Dispose();
            return false;
        }
        using (doc)
        {
            if (!PickCostBlock(biz, preferredCurrency, out var block, out _))
            {
                error = Invalid(CostLabel, "blocco valuta non valido");
                return false;
            }
            if (!TryValidateCostBlock(block, out chosenCurrency, out error)) return false;
            return true;
        }
    }

    private static bool TryOpenEnvelope(string json, string article, bool cost, out JsonDocument? doc, out JsonElement biz, out string error)
    {
        doc = null;
        biz = default;
        error = "";
        if (string.IsNullOrEmpty(json))
        {
            error = Invalid(article, "risposta vuota");
            return false;
        }
        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            error = Invalid(article, "JSON non valido");
            return false;
        }
        catch (Exception)
        {
            error = Invalid(article, "JSON non leggibile");
            return false;
        }
        doc = parsed;
        try
        {
            var root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = Invalid(article, "radice non valida");
                return false;
            }
            // code deve esistere, essere numerico e valere esattamente 0: niente fail-open.
            if (!root.TryGetProperty("code", out var codeEl))
            {
                error = Invalid(article, "codice di esito mancante");
                return false;
            }
            if (codeEl.ValueKind != JsonValueKind.Number || !codeEl.TryGetDouble(out double code) || !double.IsFinite(code))
            {
                error = Invalid(article, "codice di esito non numerico");
                return false;
            }
            if (code != 0)
            {
                string msg = JsonRead.String(root, "msg");
                if (msg.Length == 0 && root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
                    msg = JsonRead.String(errEl, "message");
                error = LooksLikeAuthFailure(msg)
                    ? DeepSeekService.InvalidUsageTokenMessage
                    : $"errore della piattaforma DeepSeek (codice {FormatCode(code)})";
                return false;
            }
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                error = Invalid(article, "dati mancanti");
                return false;
            }
            if (!data.TryGetProperty("biz_data", out var b))
            {
                error = Invalid(article, "biz_data mancante");
                return false;
            }
            if (cost)
            {
                if (b.ValueKind != JsonValueKind.Array || b.GetArrayLength() == 0)
                {
                    error = Invalid(article, "biz_data mancante o vuoto");
                    return false;
                }
            }
            else if (b.ValueKind != JsonValueKind.Object)
            {
                error = Invalid(article, "biz_data non valido");
                return false;
            }
            biz = b;
            return true;
        }
        catch (Exception)
        {
            error = Invalid(article, "struttura non riconosciuta");
            return false;
        }
    }

    private static bool TryValidateAmountBlock(JsonElement biz, out string error)
    {
        error = "";
        bool hasTotal = biz.TryGetProperty("total", out var totalEl);
        bool hasDays = biz.TryGetProperty("days", out var daysEl);
        if (!hasTotal && !hasDays)
        {
            error = Invalid(AmountLabel, "dati di utilizzo mancanti");
            return false;
        }
        if (hasTotal && totalEl.ValueKind != JsonValueKind.Array)
        {
            error = Invalid(AmountLabel, "total non valido");
            return false;
        }
        if (hasDays && daysEl.ValueKind != JsonValueKind.Array)
        {
            error = Invalid(AmountLabel, "days non valido");
            return false;
        }
        bool anyUsage = false;
        if (hasTotal)
        {
            foreach (var m in totalEl.EnumerateArray())
            {
                if (!TryReadModelEntry(m, sourceIsCost: false, out var entry))
                {
                    error = Invalid(AmountLabel, "voce di modello non valida");
                    return false;
                }
                anyUsage |= entry!.AnyUsage;
            }
        }
        if (hasDays)
        {
            foreach (var d in daysEl.EnumerateArray())
            {
                if (!TryReadDay(d, sourceIsCost: false, out var day))
                {
                    error = Invalid(AmountLabel, "giorno di utilizzo non valido");
                    return false;
                }
                anyUsage |= day!.AnyUsage;
            }
        }
        if (!anyUsage)
        {
            error = Invalid(AmountLabel, "dati di utilizzo vuoti");
            return false;
        }
        return true;
    }

    private static bool TryValidateCostBlock(JsonElement block, out string blockCurrency, out string error)
    {
        blockCurrency = "";
        error = "";
        if (block.ValueKind != JsonValueKind.Object)
        {
            error = Invalid(CostLabel, "blocco valuta non valido");
            return false;
        }
        blockCurrency = NormalizeCurrency(JsonRead.String(block, "currency"));
        bool hasTotal = block.TryGetProperty("total", out var totalEl);
        bool hasDays = block.TryGetProperty("days", out var daysEl);
        if (!hasTotal && !hasDays)
        {
            error = Invalid(CostLabel, "dati di costo mancanti");
            return false;
        }
        if (hasTotal && totalEl.ValueKind != JsonValueKind.Array)
        {
            error = Invalid(CostLabel, "total non valido");
            return false;
        }
        if (hasDays && daysEl.ValueKind != JsonValueKind.Array)
        {
            error = Invalid(CostLabel, "days non valido");
            return false;
        }
        bool anyCost = false;
        if (hasTotal)
        {
            foreach (var m in totalEl.EnumerateArray())
            {
                if (!TryReadModelEntry(m, sourceIsCost: true, out var entry))
                {
                    error = Invalid(CostLabel, "voce di modello non valida");
                    return false;
                }
                anyCost |= entry!.AnyCost;
            }
        }
        if (hasDays)
        {
            foreach (var d in daysEl.EnumerateArray())
            {
                if (!TryReadDay(d, sourceIsCost: true, out var day))
                {
                    error = Invalid(CostLabel, "giorno di costo non valido");
                    return false;
                }
                anyCost |= day!.AnyCost;
            }
        }
        if (!anyCost)
        {
            error = Invalid(CostLabel, "dati di costo vuoti");
            return false;
        }
        return true;
    }

    private static bool PickCostBlock(JsonElement bizArray, string preferredCurrency, out JsonElement block, out string blockCurrency)
    {
        block = default;
        blockCurrency = "";
        if (bizArray.ValueKind != JsonValueKind.Array || bizArray.GetArrayLength() == 0) return false;
        JsonElement pick = bizArray[0];
        string preferred = NormalizeCurrency(preferredCurrency);
        if (preferred.Length > 0)
        {
            foreach (var el in bizArray.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Object &&
                    string.Equals(NormalizeCurrency(JsonRead.String(el, "currency")), preferred, StringComparison.OrdinalIgnoreCase))
                {
                    pick = el;
                    break;
                }
            }
        }
        if (pick.ValueKind != JsonValueKind.Object) return false;
        block = pick;
        blockCurrency = NormalizeCurrency(JsonRead.String(pick, "currency"));
        return true;
    }

    private static bool TryReadModelEntry(JsonElement m, bool sourceIsCost, out DsModelEntry? entry)
    {
        entry = null;
        if (m.ValueKind != JsonValueKind.Object) return false;
        if (!m.TryGetProperty("model", out var modelEl) || modelEl.ValueKind != JsonValueKind.String) return false;
        string model = (modelEl.GetString() ?? "").Trim();
        if (model.Length == 0) return false;
        if (!m.TryGetProperty("usage", out var usageEl) || usageEl.ValueKind != JsonValueKind.Array) return false;

        var e = new DsModelEntry { Model = model };
        foreach (var u in usageEl.EnumerateArray())
        {
            if (u.ValueKind != JsonValueKind.Object) return false;
            if (!u.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return false;
            string type = typeEl.GetString() ?? "";
            if (!u.TryGetProperty("amount", out var amountEl) || !JsonRead.TryNumber(amountEl, out double amount)) return false;
            if (!double.IsFinite(amount) || amount < 0) return false;
            bool recognized = true;
            switch (type)
            {
                case "REQUEST": e.Requests += amount; break;
                case "PROMPT_CACHE_HIT_TOKEN": e.Hit += amount; break;
                case "PROMPT_CACHE_MISS_TOKEN": e.Miss += amount; break;
                case "RESPONSE_TOKEN": e.Out += amount; break;
                case "PROMPT_TOKEN": break; // tipo noto, ma Tokens = hit + miss + out (niente doppi conteggi)
                default: recognized = false; break;
            }
            if (sourceIsCost)
            {
                // Nel blocco costi i valori sono importi: REQUEST è un conteggio, non un costo.
                if (type != "REQUEST")
                {
                    e.Cost += amount;
                    e.AnyCost = true;
                }
            }
            else if (recognized)
            {
                e.AnyUsage = true;
            }
        }
        if (!double.IsFinite(e.Hit) || !double.IsFinite(e.Miss) || !double.IsFinite(e.Out) ||
            !double.IsFinite(e.Requests) || !double.IsFinite(e.Cost) || !double.IsFinite(e.Hit + e.Miss + e.Out))
            return false;
        e.Tokens = e.Hit + e.Miss + e.Out;
        entry = e;
        return true;
    }

    private static bool TryReadDay(JsonElement d, bool sourceIsCost, out DsDayEntry? day)
    {
        day = null;
        if (d.ValueKind != JsonValueKind.Object) return false;
        if (!d.TryGetProperty("date", out var dateEl) || !TryDsDate(dateEl, out DateOnly date)) return false;
        if (!d.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array) return false;
        var result = new DsDayEntry { Date = date };
        foreach (var m in dataEl.EnumerateArray())
        {
            if (!TryReadModelEntry(m, sourceIsCost, out var e) || e == null) return false;
            result.Models.Add(e);
            if (e.AnyUsage) result.AnyUsage = true;
            if (e.AnyCost) result.AnyCost = true;
        }
        day = result;
        return true;
    }

    private static bool TryDsDate(JsonElement e, out DateOnly date)
    {
        date = default;
        if (e.ValueKind != JsonValueKind.String) return false;
        string s = (e.GetString() ?? "").Trim();
        if (s.Length == 0) return false;
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        return DateOnly.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    // ------------------------------------------------------------------ costruzione

    private static bool TryBuild(string amountJson, string costJson, DeepSeekUsage usage, DateTime localNow, out string error)
    {
        error = "";
        try
        {
            using var docA = JsonDocument.Parse(amountJson);
            using var docC = JsonDocument.Parse(costJson);
            JsonElement aBiz = docA.RootElement.GetProperty("data").GetProperty("biz_data");
            JsonElement cBizRoot = docC.RootElement.GetProperty("data").GetProperty("biz_data");
            string preferred = NormalizeCurrency(usage.Currency);
            if (!PickCostBlock(cBizRoot, preferred, out var costBlock, out string costBlockCurrency))
            {
                error = Invalid(CostLabel, "blocco valuta non valido");
                return false;
            }
            string currency = preferred.Length > 0 ? preferred : costBlockCurrency;

            var modelTotals = new Dictionary<string, DsModelEntry>(StringComparer.Ordinal);
            var modelFromDays = new Dictionary<string, DsModelEntry>(StringComparer.Ordinal);
            var dayTotals = new Dictionary<DateOnly, DsDayAccum>();
            var costByModel = new Dictionary<string, double>(StringComparer.Ordinal);
            var costByModelFromDays = new Dictionary<string, double>(StringComparer.Ordinal);

            DsDayAccum EnsureDay(DateOnly date)
            {
                if (!dayTotals.TryGetValue(date, out var acc))
                {
                    acc = new DsDayAccum();
                    dayTotals[date] = acc;
                }
                return acc;
            }

            static void AddModel(Dictionary<string, DsModelEntry> dest, DsModelEntry e)
            {
                if (!dest.TryGetValue(e.Model, out var cur))
                {
                    cur = new DsModelEntry { Model = e.Model };
                    dest[e.Model] = cur;
                }
                cur.Tokens += e.Tokens;
                cur.Requests += e.Requests;
                cur.Hit += e.Hit;
                cur.Miss += e.Miss;
                cur.Out += e.Out;
                cur.Cost += e.Cost;
                cur.AnyUsage |= e.AnyUsage;
                cur.AnyCost |= e.AnyCost;
            }

            // --- amount: total
            if (aBiz.TryGetProperty("total", out var aTotal) && aTotal.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in aTotal.EnumerateArray())
                {
                    if (TryReadModelEntry(m, sourceIsCost: false, out var e) && e != null)
                        AddModel(modelTotals, e);
                }
            }

            // --- amount: giorni (token per giorno + fallback modelli se total è vuoto)
            if (aBiz.TryGetProperty("days", out var aDays) && aDays.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in aDays.EnumerateArray())
                {
                    if (!TryReadDay(d, sourceIsCost: false, out var day) || day == null)
                    {
                        error = Invalid(AmountLabel, "giorno di utilizzo non valido");
                        return false;
                    }
                    var acc = EnsureDay(day.Date);
                    foreach (var e in day.Models)
                    {
                        acc.Tokens += e.Tokens;
                        AddModel(modelFromDays, e);
                    }
                }
            }
            if (!modelTotals.Values.Any(e => e.AnyUsage) && modelFromDays.Count > 0)
                modelTotals = modelFromDays;

            // --- cost: total per modello (autorevole per MonthValue)
            if (costBlock.TryGetProperty("total", out var cTotal) && cTotal.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in cTotal.EnumerateArray())
                {
                    if (!TryReadModelEntry(m, sourceIsCost: true, out var e) || e == null)
                    {
                        error = Invalid(CostLabel, "voce di modello non valida");
                        return false;
                    }
                    costByModel.TryGetValue(e.Model, out double cur);
                    costByModel[e.Model] = cur + e.Cost;
                }
            }

            // --- cost: giorni (costo per giorno; fallback modelli costo se total è vuoto)
            if (costBlock.TryGetProperty("days", out var cDays) && cDays.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in cDays.EnumerateArray())
                {
                    if (!TryReadDay(d, sourceIsCost: true, out var day) || day == null)
                    {
                        error = Invalid(CostLabel, "giorno di costo non valido");
                        return false;
                    }
                    var acc = EnsureDay(day.Date);
                    foreach (var e in day.Models)
                    {
                        acc.Cost += e.Cost;
                        costByModelFromDays.TryGetValue(e.Model, out double cur);
                        costByModelFromDays[e.Model] = cur + e.Cost;
                    }
                }
            }
            if (costByModel.Count == 0 && costByModelFromDays.Count > 0)
                costByModel = costByModelFromDays;

            var models = new List<DeepSeekModel>(modelTotals.Count);
            foreach (var kv in modelTotals)
            {
                var e = kv.Value;
                models.Add(new DeepSeekModel
                {
                    Key = kv.Key,
                    Name = DeepSeekService.ShortName(kv.Key),
                    Tokens = e.Hit + e.Miss + e.Out,
                    Requests = e.Requests,
                    Hit = e.Hit,
                    Miss = e.Miss,
                    Out = e.Out,
                    Cost = costByModel.TryGetValue(kv.Key, out double c) ? c : 0,
                });
            }
            models = models
                .OrderByDescending(m => m.Tokens)
                .ThenBy(m => m.Key, StringComparer.Ordinal)
                .ToList();

            // Tutti i giorni restituiti (anche con valori 0), deduplicati per data, in ordine crescente.
            var days = dayTotals
                .Select(kv => new DeepSeekDay
                {
                    Date = kv.Key,
                    Tokens = kv.Value.Tokens,
                    Cost = kv.Value.Cost,
                    Label = kv.Key.Day.ToString(CultureInfo.InvariantCulture) + "/" + kv.Key.Month.ToString(CultureInfo.InvariantCulture),
                })
                .OrderBy(d => d.Date)
                .ToList();

            double monthValue = models.Sum(m => m.Cost);
            if (!double.IsFinite(monthValue)) monthValue = 0;
            var today = DateOnly.FromDateTime(localNow);
            DeepSeekDay? todayDay = days.FirstOrDefault(d => d.Date == today);

            usage.Models = models;
            usage.Days = days;
            usage.Currency = currency;
            usage.MonthValue = monthValue;
            usage.MonthCost = Formats.CurrencyMoney(monthValue, currency);
            if (todayDay != null)
            {
                usage.TodayValue = todayDay.Cost;
                usage.TodayCost = Formats.CurrencyMoney(todayDay.Cost, currency);
            }
            else
            {
                usage.TodayValue = 0;
                usage.TodayCost = "";
            }
            usage.UsageOk = true;
            return true;
        }
        catch (Exception)
        {
            usage.UsageOk = false;
            error = "risposta DeepSeek non valida (struttura non riconosciuta)";
            return false;
        }
    }

    // ------------------------------------------------------------------ utilità

    private static string Invalid(string article, string detail) => $"risposta {article} non valida ({detail})";

    private static string FormatCode(double code)
    {
        if (code >= long.MinValue && code <= long.MaxValue && code == Math.Truncate(code))
            return ((long)code).ToString(CultureInfo.InvariantCulture);
        return code.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static bool LooksLikeAuthFailure(string msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return false;
        string m = msg.ToLowerInvariant();
        return m.Contains("invalid token", StringComparison.Ordinal) ||
               m.Contains("authorization failed", StringComparison.Ordinal) ||
               m.Contains("token expired", StringComparison.Ordinal) ||
               m.Contains("token invalid", StringComparison.Ordinal) ||
               m.Contains("invalid_token", StringComparison.Ordinal) ||
               m.Contains("unauthorized", StringComparison.Ordinal) ||
               m.Contains("not login", StringComparison.Ordinal) ||
               m.Contains("login required", StringComparison.Ordinal) ||
               m.Contains("未登录", StringComparison.Ordinal) ||
               m.Contains("无效", StringComparison.Ordinal);
    }

    private sealed class DsModelEntry
    {
        public string Model = "";
        public double Tokens, Requests, Hit, Miss, Out, Cost;
        public bool AnyUsage;
        public bool AnyCost;
    }

    private sealed class DsDayEntry
    {
        public DateOnly Date;
        public List<DsModelEntry> Models = new();
        public bool AnyUsage;
        public bool AnyCost;
    }

    private sealed class DsDayAccum
    {
        public double Tokens;
        public double Cost;
    }
}
