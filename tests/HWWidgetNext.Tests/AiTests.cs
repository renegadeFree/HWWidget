#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext;
using HWWidgetNext.Infrastructure;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Tests;

/// <summary>
/// Test offline dei servizi AI: DeepSeek (saldo, uso/costi, verifica fail-closed), costi
/// OpenAI/Anthropic, scansione log locali Codex/Claude. Nessuna rete: ogni richiesta passa
/// da un HttpMessageHandler finto che registra host, path, query e header; ogni file sta in
/// una directory temporanea rimossa a fine test (mai il profilo reale dell'utente).
/// </summary>
public static class AiTests
{
    // Credenziali fittizie: servono solo a verificare che non trapelino e che ogni header
    // finisca solo sull'host giusto.
    private static readonly string DsApiKey = "sk-ds-test-" + new string('A', 28);
    private static readonly string DsUsageToken = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9." + new string('t', 72);
    private static readonly string OaKey = "sk-openai-test-" + new string('B', 28);
    private static readonly string AnKey = "sk-ant-test-" + new string('C', 28);
    private static readonly string ShortToken40 = "eyJ" + new string('x', 37);

    private static readonly DateTimeOffset FixedUtc = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime FixedLocalNow = new(2026, 9, 18, 12, 0, 0, DateTimeKind.Unspecified);

    public static void Run()
    {
        Sync(DeepSeekBalanceParsing);
        Sync(DeepSeekParseFixtures);
        Sync(DeepSeekParseCurrencyZerosAndNames);
        Sync(DeepSeekParseFailClosed);
        Sync(DeepSeekVerifyHappyPathAndHeaders);
        Sync(DeepSeekVerifyRejectsBadTokensWithoutNetwork);
        Sync(DeepSeekVerifyFailClosedSchemas);
        Sync(DeepSeekVerifyHttpFailuresAndRedirects);
        Sync(DeepSeekVerifyResponseLimitTimeoutAndNetwork);
        Sync(DeepSeekVerifyCancellation);
        Sync(DeepSeekFetchPartialSecretsAndEquality);
        Sync(AiServiceFetchAllProvidersAndHeaders);
        Sync(AiServiceNoSecretsNoNetworkAndLogsOnly);
        Sync(AiServiceFetchFromSecretStoreAndCorruptFile);
        Sync(AiServiceCostWeekBoundariesAndMonthUtc);
        Sync(AiServiceCostZeroAndNoData);
        Sync(AiServiceCostPaginationAndTruncation);
        Sync(AiServiceCostProviderErrors);
        Sync(AiServiceLocalMonthVsUtcMonth);
        Sync(AiServiceCancellationAndDispose);
        Sync(AiServiceHandlerThrows_NeverThrows);
        Sync(AiServiceBudgetNotHere);
        Sync(LocalCliScanner_CodexAndClaudeFixtures);
        Sync(LocalCliScanner_LimitsDepthTailAndReparse);
        Sync(LocalCliScanner_MissingProfileAndNoThrow);
    }

    private static void Sync(Func<Task> test) => test().GetAwaiter().GetResult();

    // =====================================================================================
    // Fixture DeepSeek (struttura delle API della piattaforma, con code numerico == 0)
    // =====================================================================================

    private const string DsBalanceCny = """
        {"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"877.70","granted_balance":"0.00","topped_up_balance":"1000.00"}]}
        """;

    private const string DsBalanceUsd = """
        {"is_available":true,"balance_infos":[{"currency":"USD","total_balance":"12.34","granted_balance":"0.00","topped_up_balance":"20.00"}]}
        """;

    private const string DsAmountOk = """
        {"code":0,"msg":"ok","data":{"biz_data":{
         "total":[
          {"model":"deepseek-chat","usage":[
            {"type":"REQUEST","amount":"6384"},
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"300000000"},
            {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"20000000"},
            {"type":"RESPONSE_TOKEN","amount":"5000000"}]},
          {"model":"deepseek-reasoner","usage":[
            {"type":"REQUEST","amount":"112"},
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10000000"},
            {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"1000000"},
            {"type":"RESPONSE_TOKEN","amount":"500000"}]}],
         "days":[
          {"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1000000"},
            {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"100000"},
            {"type":"RESPONSE_TOKEN","amount":"50000"}]}]},
          {"date":"2026-09-13","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"2000000"},
            {"type":"RESPONSE_TOKEN","amount":"90000"}]}]},
          {"date":"2026-09-14","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"125000000"},
            {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"4000000"},
            {"type":"RESPONSE_TOKEN","amount":"1200000"}]}]},
          {"date":"2026-09-15","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"37800000"},
            {"type":"RESPONSE_TOKEN","amount":"900000"}]},
           {"model":"deepseek-reasoner","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"5000000"},
            {"type":"RESPONSE_TOKEN","amount":"400000"}]}]},
          {"date":"2026-09-16","data":[{"model":"deepseek-reasoner","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"137000000"},
            {"type":"RESPONSE_TOKEN","amount":"2000000"}]}]},
          {"date":"2026-09-17","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"32700000"},
            {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"800000"}]}]},
          {"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"8000000"}]}]}]}}}
        """;

    private const string DsCostOk = """
        {"code":0,"msg":"ok","data":{"biz_data":[{
         "currency":"CNY",
         "total":[
          {"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10.50"},
            {"type":"RESPONSE_TOKEN","amount":"2.25"}]},
          {"model":"deepseek-reasoner","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.00"},
            {"type":"RESPONSE_TOKEN","amount":"0.40"}]}],
         "days":[
          {"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.50"}]}]},
          {"date":"2026-09-13","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"2.00"}]}]},
          {"date":"2026-09-14","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"4.60"}]}]},
          {"date":"2026-09-15","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.40"}]}]},
          {"date":"2026-09-16","data":[{"model":"deepseek-reasoner","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"5.10"}]}]},
          {"date":"2026-09-17","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.20"}]}]},
          {"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.30"}]}]}]}]}}
        """;

    // /cost risponde con un blocco per valuta, il CNY per primo
    private const string DsCostTwoCurrencies = """
        {"code":0,"msg":"ok","data":{"biz_data":[
         {"currency":"CNY","total":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0"}]}],
          "days":[{"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0"}]}]}]},
         {"currency":"USD","total":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"9.25"}]}],
          "days":[{"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.75"}]}]}]}]}}
        """;

    private const string DsAmountTiny = """
        {"code":0,"msg":"ok","data":{"biz_data":{
         "total":[{"model":"deepseek-chat","usage":[
           {"type":"REQUEST","amount":"2"},
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"100"},
           {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"5"},
           {"type":"RESPONSE_TOKEN","amount":"10"}]}],
         "days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[
           {"type":"REQUEST","amount":"2"},
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"100"},
           {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"5"},
           {"type":"RESPONSE_TOKEN","amount":"10"}]}]}]}}}
        """;

    private const string DsCostTiny = """
        {"code":0,"msg":"ok","data":{"biz_data":[{"currency":"CNY",
         "total":[{"model":"deepseek-chat","usage":[
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.00"},
           {"type":"RESPONSE_TOKEN","amount":"0.25"}]}],
         "days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[
           {"type":"RESPONSE_TOKEN","amount":"0.25"}]}]}]}]}}
        """;

    // Giorni con zeri, date non ordinate, date duplicate, giorno con solo REQUEST.
    private const string DsAmountZeros = """
        {"code":0,"msg":"ok","data":{"biz_data":{
         "total":[{"model":"deepseek-chat","usage":[
           {"type":"REQUEST","amount":"4"},
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10"},
           {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"20"},
           {"type":"RESPONSE_TOKEN","amount":"5"}]}],
         "days":[
          {"date":"2026-09-18","data":[]},
          {"date":"2026-09-15","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10"},
            {"type":"RESPONSE_TOKEN","amount":"5"}]}]},
          {"date":"2026-09-16","data":[{"model":"deepseek-chat","usage":[{"type":"REQUEST","amount":"3"}]}]},
          {"date":"2026-09-14","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_MISS_TOKEN","amount":"20"}]}]},
          {"date":"2026-09-15","data":[{"model":"deepseek-reasoner","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"3"}]}]}]}}}
        """;

    private const string DsCostZeros = """
        {"code":0,"msg":"ok","data":{"biz_data":[{"currency":"CNY",
         "total":[{"model":"deepseek-chat","usage":[
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.00"},
           {"type":"RESPONSE_TOKEN","amount":"0.25"}]}],
         "days":[
          {"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.00"}]}]},
          {"date":"2026-09-14","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_MISS_TOKEN","amount":"0.50"}]}]},
          {"date":"2026-09-16","data":[{"model":"deepseek-chat","usage":[{"type":"REQUEST","amount":"999"}]}]}]}]}}
        """;

    private const string DsCostUsdOnly = """
        {"code":0,"data":{"biz_data":[{"currency":"USD",
         "total":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"2.50"}]}],
         "days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"2.50"}]}]}]}]}}
        """;

    private const string DsAmountPromptToken = """
        {"code":0,"data":{"biz_data":{
         "total":[{"model":"custom-model","usage":[
           {"type":"REQUEST","amount":"2"},
           {"type":"PROMPT_TOKEN","amount":"1000"},
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10"},
           {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"5"},
           {"type":"RESPONSE_TOKEN","amount":"2"},
           {"type":"FUTURE_TYPE","amount":"999"}]}],
         "days":[]}}}
        """;

    private const string DsCostPromptToken = """
        {"code":0,"data":{"biz_data":[{"currency":"USD",
         "total":[{"model":"custom-model","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.50"}]}],
         "days":[]}]}}
        """;

    // =====================================================================================
    // 1. Saldo DeepSeek
    // =====================================================================================

    private static Task DeepSeekBalanceParsing()
    {
        var usd = new DeepSeekUsage();
        Check.That(DeepSeekService.TryParseBalance(DsBalanceUsd, usd, out string err1), "saldo USD valido rifiutato: " + err1);
        Check.Near(12.34, usd.BalanceValue, 1e-9, "total_balance USD");
        Check.Equal("USD", usd.Currency, "valuta saldo USD");
        Check.Equal(Formats.CurrencyMoney(12.34, "USD"), usd.Balance, "formato saldo USD");
        Check.Equal(Formats.CurrencyMoney(7.66, "USD"), usd.Spent, "Spent = topped_up_balance - total_balance");
        Check.That(usd.Available, "is_available true non letto");

        var cny = new DeepSeekUsage();
        Check.That(DeepSeekService.TryParseBalance(DsBalanceCny, cny, out string err2), "saldo CNY valido rifiutato: " + err2);
        Check.Equal("CNY", cny.Currency, "valuta saldo CNY");
        Check.That(cny.Balance.StartsWith("¥", StringComparison.Ordinal) && !cny.Balance.Contains('$'), "saldo CNY non deve usare $: " + cny.Balance);
        Check.Equal(Formats.CurrencyMoney(877.70, "CNY"), cny.Balance, "formato saldo CNY");
        Check.Equal(Formats.CurrencyMoney(122.30, "CNY"), cny.Spent, "Spent CNY");
        Check.That(cny.Available, "is_available CNY");

        // is_available dentro balance_infos[0] (fallback) e valuta normalizzata
        var lower = new DeepSeekUsage();
        Check.That(DeepSeekService.TryParseBalance(
            """{"balance_infos":[{"currency":"cny","total_balance":"5.00","topped_up_balance":"10.00","is_available":true}]}""",
            lower, out string err3), "saldo con is_available nel primo elemento: " + err3);
        Check.Equal("CNY", lower.Currency, "valuta minuscola non normalizzata");
        Check.That(lower.Available, "is_available dentro balance_infos[0] ignorato");
        Check.Equal(Formats.CurrencyMoney(5.00, "CNY"), lower.Spent, "Spent con total 5 e topped 10");

        // Spent mai negativo
        var debt = new DeepSeekUsage();
        Check.That(DeepSeekService.TryParseBalance(
            """{"is_available":false,"balance_infos":[{"currency":"USD","total_balance":"30.00","topped_up_balance":"20.00","granted_balance":"0.00"}]}""",
            debt, out _), "saldo con total > topped rifiutato");
        Check.Equal(Formats.CurrencyMoney(0, "USD"), debt.Spent, "Spent deve essere max(0, topped - total)");
        Check.That(!debt.Available, "is_available false ignorato");

        // topped mancante → Spent vuoto ma saldo valido
        var noTopped = new DeepSeekUsage();
        Check.That(DeepSeekService.TryParseBalance(
            """{"is_available":true,"balance_infos":[{"currency":"USD","total_balance":"3.50","granted_balance":"3.50"}]}""",
            noTopped, out _), "saldo senza topped_up_balance rifiutato");
        Check.Equal("", noTopped.Spent, "Spent senza topped deve restare vuoto");
        Check.Equal(Formats.CurrencyMoney(3.50, "USD"), noTopped.Balance, "saldo senza topped");

        // Casi non validi: false, errore non vuoto, nessuna eccezione, nessuna modifica
        string[] bad =
        {
            "",
            "not json",
            "[]",
            """{"is_available":true}""",
            """{"is_available":true,"balance_infos":[]}""",
            """{"is_available":true,"balance_infos":["x"]}""",
            """{"is_available":true,"balance_infos":[{"currency":"USD"}]}""",
            """{"is_available":true,"balance_infos":[{"currency":"USD","total_balance":"boh"}]}""",
            """{"is_available":true,"balance_infos":[{"total_balance":"1.00"}]}""",
        };
        foreach (string json in bad)
        {
            var u = new DeepSeekUsage();
            bool ok = DeepSeekService.TryParseBalance(json, u, out string error);
            Check.That(!ok, "saldo non valido accettato: " + json);
            Check.That(error.Length > 0, "errore saldo vuoto per: " + json);
            Check.Equal("", u.Balance, "saldo popolato nonostante errore");
            Check.Near(0, u.BalanceValue, 0, "valore saldo popolato nonostante errore");
        }
        return Task.CompletedTask;
    }

    // =====================================================================================
    // 2. Parser DeepSeek: fixture, valute, zeri, ordinamento, nomi
    // =====================================================================================

    private static Task DeepSeekParseFixtures()
    {
        var u = new DeepSeekUsage
        {
            Currency = "CNY",
            Available = true,
            Balance = Formats.CurrencyMoney(877.70, "CNY"),
            BalanceValue = 877.70,
            FetchedUtc = FixedLocalNow.ToUniversalTime(),
        };
        bool ok = DeepSeekService.Parse(DsAmountOk, DsCostOk, u, FixedLocalNow, out string error);
        Check.That(ok, "Parse fixture DeepSeek valide fallito: " + error);
        Check.Equal("", error, "errore non vuoto su parse riuscito");
        Check.That(u.UsageOk, "UsageOk deve essere true dopo Parse riuscito");
        Check.Equal("CNY", u.Currency, "valuta CNY persa");
        Check.That(u.Available, "Available perso");
        Check.Near(877.70, u.BalanceValue, 1e-9, "saldo perso dal Parse");

        Check.Equal(2, u.Models.Count, "numero modelli DeepSeek");
        var chat = u.Models[0];
        var reasoner = u.Models[1];
        Check.Equal("deepseek-chat", chat.Key, "chiave modello 0");
        Check.Equal("Chat", chat.Name, "nome breve deepseek-chat");
        Check.Equal("deepseek-reasoner", reasoner.Key, "chiave modello 1");
        Check.Equal("Reasoner", reasoner.Name, "nome breve deepseek-reasoner");
        Check.That(chat.Tokens > reasoner.Tokens, "modelli non ordinati per token decrescenti");
        Check.Near(325_000_000, chat.Tokens, 1e-3, "token Chat = hit+miss+out");
        Check.Near(6384, chat.Requests, 1e-9, "richieste Chat");
        Check.Near(300_000_000, chat.Hit, 1e-3, "hit Chat");
        Check.Near(20_000_000, chat.Miss, 1e-3, "miss Chat");
        Check.Near(5_000_000, chat.Out, 1e-3, "out Chat");
        Check.Near(12.75, chat.Cost, 1e-9, "costo Chat");
        Check.Near(92.307692, chat.HitPct, 0.001, "HitPct Chat");
        Check.Near(6.153846, chat.MissPct, 0.001, "MissPct Chat");
        Check.Near(1.538462, chat.OutPct, 0.001, "OutPct Chat");
        Check.Near(100, chat.HitPct + chat.MissPct + chat.OutPct, 1e-6, "percentuali Chat non sommano 100");
        Check.Near(11_500_000, reasoner.Tokens, 1e-3, "token Reasoner");
        Check.Near(112, reasoner.Requests, 1e-9, "richieste Reasoner");
        Check.Near(1.40, reasoner.Cost, 1e-9, "costo Reasoner");

        // MonthValue = somma costi dei modelli (14.15), non somma dei giorni (16.10)
        Check.Near(14.15, u.MonthValue, 1e-9, "MonthValue DeepSeek");
        Check.Equal(Formats.CurrencyMoney(14.15, "CNY"), u.MonthCost, "MonthCost DeepSeek");
        Check.That(!u.MonthCost.Contains('$'), "MonthCost CNY non deve contenere $");
        Check.Near(0.30, u.TodayValue, 1e-9, "TodayValue DeepSeek (18/9)");
        Check.Equal(Formats.CurrencyMoney(0.30, "CNY"), u.TodayCost, "TodayCost DeepSeek (18/9)");

        Check.Equal(7, u.Days.Count, "giorni DeepSeek");
        Check.Equal(new DateOnly(2026, 9, 12), u.Days[0].Date, "primo giorno");
        Check.Equal("12/9", u.Days[0].Label, "etichetta giorno 12/9");
        Check.Equal("18/9", u.Days[6].Label, "etichetta giorno 18/9");
        for (int i = 1; i < u.Days.Count; i++)
            Check.That(u.Days[i].Date > u.Days[i - 1].Date, "giorni DeepSeek non in ordine crescente");
        Check.Near(1.50, u.Days[0].Cost, 1e-9, "costo 12/9");
        Check.Near(1_150_000, u.Days[0].Tokens, 1e-3, "token 12/9");
        Check.Near(2_090_000, u.Days[1].Tokens, 1e-3, "token 13/9");
        Check.Near(139_000_000, u.Days[4].Tokens, 1e-3, "token 16/9 (solo reasoner)");
        Check.Near(8_000_000, u.Days[6].Tokens, 1e-3, "token 18/9");
        Check.Near(0.30, u.Days[6].Cost, 1e-9, "costo 18/9");

        // Blocco valuta USD scelto quando il saldo è USD (CNY è il primo blocco)
        var usd = new DeepSeekUsage { Currency = "USD", Available = true };
        Check.That(DeepSeekService.Parse(DsAmountOk, DsCostTwoCurrencies, usd, FixedLocalNow, out string errUsd), "Parse USD fallito: " + errUsd);
        Check.Equal("USD", usd.Currency, "valuta USD persa");
        Check.Near(9.25, usd.MonthValue, 1e-9, "MonthValue USD dal blocco corretto");
        Check.Equal(Formats.CurrencyMoney(9.25, "USD"), usd.MonthCost, "MonthCost USD");
        Check.Equal(7, usd.Days.Count, "giorni USD: tutti i giorni dell'amount, deduplicati con i costi");
        Check.Near(0.75, usd.Days[0].Cost, 1e-9, "costo 12/9 USD");
        Check.Equal(Formats.CurrencyMoney(0, "USD"), usd.TodayCost, "TodayCost 0.00 se il giorno di oggi esiste ma non ha costo");
        Check.Near(0, usd.TodayValue, 0, "TodayValue zero se il giorno esiste senza costo");
        Check.Near(9.25, usd.Models[0].Cost, 1e-9, "costo modello chat USD");
        Check.Near(0, usd.Models[1].Cost, 1e-9, "reasoner senza costo nel blocco USD");

        // Senza saldo: valuta presa dal blocco costi scelto (primo)
        var noBalance = new DeepSeekUsage();
        Check.That(DeepSeekService.Parse(DsAmountOk, DsCostTwoCurrencies, noBalance, FixedLocalNow, out string errNoBal), "Parse senza saldo fallito: " + errNoBal);
        Check.Equal("CNY", noBalance.Currency, "valuta non presa dal primo blocco costi");
        Check.Near(0, noBalance.MonthValue, 0, "MonthValue blocco CNY a zero");
        Check.Equal(Formats.CurrencyMoney(0, "CNY"), noBalance.MonthCost, "MonthCost 0.00 deve essere formattato, non vuoto");
        Check.Equal("¥0,00", noBalance.MonthCost.Replace('.', ','), "0.00 CNY deve usare ¥ (cultura it-IT)");
        Check.That(!noBalance.MonthCost.Contains('$'), "0.00 CNY non deve usare $");

        return Task.CompletedTask;
    }

    private static Task DeepSeekParseCurrencyZerosAndNames()
    {
        // Giorni con zeri, date non ordinate/duplicate, REQUEST-only, oggi tutto a zero, valuta dal blocco costi.
        var u = new DeepSeekUsage();
        Check.That(DeepSeekService.Parse(DsAmountZeros, DsCostZeros, u, FixedLocalNow, out string err), "Parse zeri fallito: " + err);
        Check.Equal("CNY", u.Currency, "valuta dal blocco costi scelto");
        Check.Equal(1, u.Models.Count, "modelli con zeri");
        Check.Near(35, u.Models[0].Tokens, 1e-9, "token = hit 10 + miss 20 + out 5");
        Check.Near(4, u.Models[0].Requests, 1e-9, "richieste sommate");
        Check.Near(1.25, u.Models[0].Cost, 1e-9, "costo modello dal total");
        Check.Near(1.25, u.MonthValue, 1e-9, "MonthValue zeri");
        Check.Equal(Formats.CurrencyMoney(1.25, "CNY"), u.MonthCost, "MonthCost zeri");
        Check.Equal(4, u.Days.Count, "giorni restituiti (inclusi gli zeri) deduplicati");
        Check.Equal("14/9", u.Days[0].Label, "ordine giorni 1");
        Check.Equal("15/9", u.Days[1].Label, "ordine giorni 2");
        Check.Equal("16/9", u.Days[2].Label, "ordine giorni 3");
        Check.Equal("18/9", u.Days[3].Label, "ordine giorni 4");
        Check.Near(20, u.Days[0].Tokens, 1e-9, "token 14/9");
        Check.Near(0.50, u.Days[0].Cost, 1e-9, "costo 14/9");
        Check.Near(18, u.Days[1].Tokens, 1e-9, "token 15/9 (date duplicate fuse: 15+3)");
        Check.Near(0, u.Days[1].Cost, 0, "costo 15/9 assente = 0");
        Check.Near(0, u.Days[2].Tokens, 0, "token 16/9 solo REQUEST = 0");
        Check.Near(0, u.Days[2].Cost, 0, "costo 16/9: REQUEST escluso dai costi");
        Check.Near(0, u.Days[3].Tokens, 0, "token 18/9 = 0");
        Check.Near(0, u.Days[3].Cost, 0, "costo 18/9 = 0.00");
        Check.Near(0, u.TodayValue, 0, "TodayValue 18/9 a zero");
        Check.Equal(Formats.CurrencyMoney(0, "CNY"), u.TodayCost, "TodayCost 0.00 deve essere formattato se il giorno esiste");
        Check.That(u.TodayCost.Length > 0 && !u.TodayCost.Contains("n/d"), "TodayCost 0.00 non deve essere n/d");
        Check.That(u.TodayCost.StartsWith("¥", StringComparison.Ordinal), "TodayCost CNY deve usare ¥");

        // Oggi esiste solo nel blocco costi? (date nel solo cost): deve comunque risultare "esiste"
        var costOnlyToday = DsAmountZeros.Replace("\"2026-09-18\"", "\"2026-09-19\"", StringComparison.Ordinal);
        var u2 = new DeepSeekUsage { Currency = "CNY" };
        Check.That(DeepSeekService.Parse(costOnlyToday, DsCostZeros, u2, FixedLocalNow, out string err2), "Parse con oggi solo nei costi fallito: " + err2);
        Check.Equal(5, u2.Days.Count, "giorni con oggi solo nei costi (14,15,16,18,19)");
        Check.That(u2.Days.Any(d => d.Date == new DateOnly(2026, 9, 18) && d.Cost == 0 && d.Tokens == 0), "giorno di oggi aggiunto dal blocco costi mancante");
        Check.That(u2.Days.Any(d => d.Date == new DateOnly(2026, 9, 19)), "giorno 19/9 dell'amount perso");
        Check.Equal(Formats.CurrencyMoney(0, "CNY"), u2.TodayCost, "TodayCost 0.00 con oggi presente nei costi");

        // Valuta presa dal blocco costi USD quando non c'è saldo
        var usd = new DeepSeekUsage();
        Check.That(DeepSeekService.Parse(DsAmountTiny, DsCostUsdOnly, usd, FixedLocalNow, out string err3), "Parse USD-only fallito: " + err3);
        Check.Equal("USD", usd.Currency, "valuta non presa dal blocco costi USD");
        Check.Equal(Formats.CurrencyMoney(2.50, "USD"), usd.TodayCost, "TodayCost USD");
        Check.Equal(Formats.CurrencyMoney(2.50, "USD"), usd.MonthCost, "MonthCost USD-only");
        Check.That(usd.TodayCost.StartsWith("$", StringComparison.Ordinal), "USD deve usare $");

        // PROMPT_TOKEN e tipi sconosciuti non entrano in Tokens (hit+miss+out); nome sconosciuto invariato.
        var custom = new DeepSeekUsage();
        Check.That(DeepSeekService.Parse(DsAmountPromptToken, DsCostPromptToken, custom, FixedLocalNow, out string err4), "Parse custom fallito: " + err4);
        Check.Equal(1, custom.Models.Count, "modelli custom");
        Check.Equal("custom-model", custom.Models[0].Key, "chiave modello custom");
        Check.Equal("custom-model", custom.Models[0].Name, "nome modello sconosciuto deve restare il modello");
        Check.Near(17, custom.Models[0].Tokens, 1e-9, "Tokens = hit 10 + miss 5 + out 2 (PROMPT_TOKEN e tipi ignoti esclusi)");
        Check.Near(2, custom.Models[0].Requests, 1e-9, "REQUEST 2");
        Check.Near(10, custom.Models[0].Hit, 1e-9, "hit 10");
        Check.Near(5, custom.Models[0].Miss, 1e-9, "miss 5");
        Check.Near(2, custom.Models[0].Out, 1e-9, "out 2");
        Check.Near(10.0 / 17.0 * 100.0, custom.Models[0].HitPct, 1e-6, "HitPct custom");
        Check.Equal(0, custom.Days.Count, "nessun giorno dichiarato");
        Check.Equal("", custom.TodayCost, "TodayCost vuoto se nessun giorno esiste");
        Check.Equal(Formats.CurrencyMoney(0.50, "USD"), custom.MonthCost, "MonthCost custom USD");

        // Nomi brevi
        Check.Equal("Chat", DeepSeekService.ShortName("deepseek-chat"), "short chat");
        Check.Equal("Reasoner", DeepSeekService.ShortName("deepseek-reasoner"), "short reasoner");
        Check.Equal("V4 Flash", DeepSeekService.ShortName("deepseek-v4-flash"), "short v4 flash");
        Check.Equal("V4 Pro", DeepSeekService.ShortName("deepseek-v4-pro"), "short v4 pro");
        Check.Equal("altro-modello", DeepSeekService.ShortName("altro-modello"), "modello sconosciuto invariato");

        // Ordinamento stabile a parità di token (per chiave)
        const string amountTie = """
            {"code":0,"data":{"biz_data":{"total":[
              {"model":"zeta","usage":[{"type":"RESPONSE_TOKEN","amount":"5"}]},
              {"model":"alfa","usage":[{"type":"RESPONSE_TOKEN","amount":"5"}]}],"days":[]}}}
            """;
        const string costTie = """
            {"code":0,"data":{"biz_data":[{"currency":"USD","total":[{"model":"zeta","usage":[{"type":"RESPONSE_TOKEN","amount":"0.10"}]}],"days":[]}]}}
            """;
        var tie = new DeepSeekUsage();
        Check.That(DeepSeekService.Parse(amountTie, costTie, tie, FixedLocalNow, out string err5), "Parse pareggio fallito: " + err5);
        Check.Equal(2, tie.Models.Count, "modelli a parità di token");
        Check.Equal("alfa", tie.Models[0].Key, "parità token: ordine per chiave (alfa)");
        Check.Equal("zeta", tie.Models[1].Key, "parità token: ordine per chiave (zeta)");

        return Task.CompletedTask;
    }

    private static Task DeepSeekParseFailClosed()
    {
        const string sentinel = "SEGRETO_BODY_DA_NON_ESPORTARE";
        string validAmount = DsAmountTiny;
        string validCost = DsCostTiny;

        var cases = new List<(string Name, string Amount, string Cost, string ExpectedFragment)>
        {
            ("code mancante amount", """{"data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}],"days":[]}}}""", validCost, "codice"),
            ("code stringa amount", validAmount.Replace("\"code\":0", "\"code\":\"0\"", StringComparison.Ordinal), validCost, "codice"),
            ("code non zero amount", validAmount.Replace("\"code\":0", "\"code\":7", StringComparison.Ordinal), validCost, "codice 7"),
            ("code auth amount", validAmount.Replace("\"code\":0,\"msg\":\"ok\"", "\"code\":40003,\"msg\":\"invalid token " + sentinel + "\"", StringComparison.Ordinal), validCost, "token di utilizzo non valido o scaduto"),
            ("code mancante cost", validAmount, validCost.Replace("\"code\":0,", "", StringComparison.Ordinal), "codice"),
            ("code stringa cost", validAmount, validCost.Replace("\"code\":0", "\"code\":\"0\"", StringComparison.Ordinal), "codice"),
            ("code non zero cost", validAmount, validCost.Replace("\"code\":0", "\"code\":99", StringComparison.Ordinal), "codice 99"),
            ("data mancante", """{"code":0}""", validCost, "dati"),
            ("data null", """{"code":0,"data":null}""", validCost, "dati"),
            ("biz_data mancante", """{"code":0,"data":{}}""", validCost, "biz_data"),
            ("biz_data null", """{"code":0,"data":{"biz_data":null}}""", validCost, "biz_data"),
            ("biz_data array in amount", """{"code":0,"data":{"biz_data":[]}}""", validCost, "biz_data"),
            ("biz_data oggetto in cost", validAmount, """{"code":0,"data":{"biz_data":{"total":[]}}}""", "biz_data"),
            ("biz_data cost vuoto", validAmount, """{"code":0,"data":{"biz_data":[]}}""", "biz_data"),
            ("amount senza total/days", """{"code":0,"data":{"biz_data":{}}}""", validCost, "utilizzo"),
            ("amount total e days vuoti", """{"code":0,"data":{"biz_data":{"total":[],"days":[]}}}""", validCost, "vuoti"),
            ("amount solo giorno vuoto", """{"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"2026-09-18","data":[]}]}}}""", validCost, "vuoti"),
            ("cost blocco senza total/days", validAmount, """{"code":0,"data":{"biz_data":[{"currency":"CNY"}]}}""", "costo"),
            ("cost total e days vuoti", validAmount, """{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[],"days":[]}]}}""", "vuoti"),
            ("cost solo REQUEST", validAmount, """{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[{"model":"m","usage":[{"type":"REQUEST","amount":"5"}]}],"days":[]}]}}""", "vuoti"),
            ("amount JSON non valido", "{non-json", validCost, "JSON"),
            ("cost JSON non valido", validAmount, "{non-json", "JSON"),
            ("amount importo negativo", """{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"-1"}]}],"days":[]}}}""", validCost, "modello"),
            ("amount importo non numerico", """{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"abc"}]}],"days":[]}}}""", validCost, "modello"),
            ("amount usage non array", """{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":{}}],"days":[]}}}""", validCost, "modello"),
            ("amount model mancante", """{"code":0,"data":{"biz_data":{"total":[{"usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}],"days":[]}}}""", validCost, "modello"),
            ("amount tipo mancante", """{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":[{"amount":"1"}]}],"days":[]}}}""", validCost, "modello"),
            ("amount data non valida", """{"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"ieri","data":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}]}]}}}""", validCost, "giorno"),
            ("amount data non array", """{"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"2026-09-18","data":{}}]}}}""", validCost, "giorno"),
        };

        foreach (var c in cases)
        {
            var u = new DeepSeekUsage { Currency = "CNY" };
            bool ok = DeepSeekService.Parse(c.Amount, c.Cost, u, FixedLocalNow, out string error);
            Check.That(!ok, $"fail-closed: {c.Name} è stato accettato");
            Check.That(error.Length > 0, $"fail-closed: {c.Name} senza messaggio di errore");
            Check.That(error.Contains(c.ExpectedFragment, StringComparison.OrdinalIgnoreCase),
                $"fail-closed: {c.Name}: messaggio '{error}' non contiene '{c.ExpectedFragment}'");
            Check.That(!error.Contains(sentinel, StringComparison.Ordinal), $"fail-closed: {c.Name}: corpo riflesso nel messaggio");
            Check.That(!u.UsageOk, $"fail-closed: {c.Name}: UsageOk true");
            Check.Equal(0, u.Models.Count, $"fail-closed: {c.Name}: modelli popolati");
            Check.Equal(0, u.Days.Count, $"fail-closed: {c.Name}: giorni popolati");
            Check.Equal("", u.TodayCost, $"fail-closed: {c.Name}: TodayCost popolato");
            Check.Equal("", u.MonthCost, $"fail-closed: {c.Name}: MonthCost popolato");
        }

        // code 0.0 numerico va bene; data.biz_data valido anche se total è vuoto ma days ha dati
        const string daysOnlyAmount = """
            {"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"7"},{"type":"REQUEST","amount":"1"}]}]}]}}}
            """;
        const string daysOnlyCost = """
            {"code":0,"data":{"biz_data":[{"currency":"USD","total":[],"days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"1.10"}]}]}]}]}}
            """;
        var fallback = new DeepSeekUsage();
        Check.That(DeepSeekService.Parse(daysOnlyAmount, daysOnlyCost, fallback, FixedLocalNow, out string errFb), "fallback modelli dai giorni fallito: " + errFb);
        Check.Equal(1, fallback.Models.Count, "modelli derivati dai giorni");
        Check.Equal("deepseek-chat", fallback.Models[0].Key, "chiave modello da giorni");
        Check.Near(7, fallback.Models[0].Tokens, 1e-9, "token modello da giorni");
        Check.Near(1, fallback.Models[0].Requests, 1e-9, "richieste modello da giorni");
        Check.Near(1.10, fallback.Models[0].Cost, 1e-9, "costo modello da giorni");
        Check.Near(1.10, fallback.MonthValue, 1e-9, "MonthValue con fallback");
        Check.Equal("USD", fallback.Currency, "valuta con fallback");
        Check.Equal(Formats.CurrencyMoney(1.10, "USD"), fallback.TodayCost, "TodayCost con fallback");

        return Task.CompletedTask;
    }

    // =====================================================================================
    // 3. Verifica DeepSeek
    // =====================================================================================

    private static Task DeepSeekVerifyHappyPathAndHeaders()
    {
        using var env = new TestEnv("verify-ok");
        var clock = new FixedClock { Utc = FixedUtc };
        string token = DsUsageToken;
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.deepseek.com" && uri.AbsolutePath == "/user/balance") return JsonResponse(DsBalanceCny);
            if (uri.Host == "platform.deepseek.com" && uri.AbsolutePath == "/api/v0/usage/amount") return JsonResponse(DsAmountOk);
            if (uri.Host == "platform.deepseek.com" && uri.AbsolutePath == "/api/v0/usage/cost") return JsonResponse(DsCostOk);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);
        var ver = service.VerifyDeepSeekAsync(DsApiKey, token).GetAwaiter().GetResult();

        Check.That(ver.Ok, "verifica valida fallita: " + ver.Message);
        Check.That(ver.Message.Contains("verificato", StringComparison.OrdinalIgnoreCase), "messaggio di successo inatteso: " + ver.Message);
        Check.That(ver.Usage.UsageOk, "UsageOk deve essere true dopo verifica riuscita");
        Check.Near(877.70, ver.Usage.BalanceValue, 1e-9, "saldo nella Usage della verifica");
        Check.Equal("CNY", ver.Usage.Currency, "valuta nella Usage della verifica");
        Check.Equal(2, ver.Usage.Models.Count, "modelli nella Usage della verifica");
        Check.Equal(Formats.CurrencyMoney(0.30, "CNY"), ver.Usage.TodayCost, "TodayCost nella Usage della verifica");
        Check.Near(14.15, ver.Usage.MonthValue, 1e-9, "MonthValue nella Usage della verifica");
        Check.Equal("", ver.Usage.Status, "nessun problema atteso nella Usage della verifica");
        Check.That(!ver.Message.Contains(token, StringComparison.Ordinal), "il token è finito nel messaggio");
        Check.That(!ver.Message.Contains(DsApiKey, StringComparison.Ordinal), "la API key è finita nel messaggio");
        Check.That(!ver.Usage.Status.Contains(token, StringComparison.Ordinal), "il token è finito in Status");
        Check.That(!env.Store.Exists, "VerifyDeepSeekAsync non deve salvare i segreti");

        var reqs = handler.Requests;
        Check.Equal(3, reqs.Count, "richieste della verifica (saldo + amount + cost)");
        Check.That(reqs.All(r => r.Method == "GET"), "tutte le richieste devono essere GET");
        Check.That(reqs.All(r => r.Url.StartsWith("https://", StringComparison.Ordinal)), "endpoint non HTTPS");
        var hosts = reqs.Select(r => r.Host).OrderBy(h => h, StringComparer.Ordinal).ToArray();
        Check.Equal("api.deepseek.com|platform.deepseek.com|platform.deepseek.com", string.Join("|", hosts), "host delle richieste");

        foreach (var r in reqs)
        {
            Check.Equal("HWWidgetNext/2.0", r.UserAgent, "User-Agent deve essere quello dichiarato su " + r.Url);
            Check.That(!r.UserAgent.Contains("Chrome", StringComparison.OrdinalIgnoreCase) &&
                       !r.UserAgent.Contains("Mozilla", StringComparison.OrdinalIgnoreCase), "UA non deve impersonare un browser");
            var vals = string.Join("\n", r.Headers.Values);
            Check.That(!vals.Contains(DsApiKey, StringComparison.Ordinal) || r.Host == "api.deepseek.com", "API key inviata all'host sbagliato: " + r.Url);
            Check.That(!vals.Contains(token, StringComparison.Ordinal) || r.Host == "platform.deepseek.com", "token inviato all'host sbagliato: " + r.Url);
        }

        var balanceReq = reqs.Single(r => r.Host == "api.deepseek.com");
        Check.Equal("/user/balance", balanceReq.Path, "path saldo");
        Check.Equal("Bearer " + DsApiKey, balanceReq.Header("Authorization"), "header Authorization del saldo");
        Check.Equal("", balanceReq.Header("x-app-version"), "x-app-version non deve andare all'API ufficiale");
        Check.Equal("", balanceReq.Header("x-api-key"), "x-api-key non deve andare a DeepSeek");
        Check.Equal("", balanceReq.Header("anthropic-version"), "anthropic-version non deve andare a DeepSeek");
        Check.That(!string.Join("\n", balanceReq.Headers.Values).Contains(token, StringComparison.Ordinal), "il token di sessione non deve accompagnare la richiesta di saldo");

        var amountReq = reqs.Single(r => r.Path == "/api/v0/usage/amount");
        var costReq = reqs.Single(r => r.Path == "/api/v0/usage/cost");
        foreach (var r in new[] { amountReq, costReq })
        {
            Check.Equal("Bearer " + token, r.Header("Authorization"), "header Authorization della piattaforma");
            Check.Equal("1.0.0", r.Header("x-app-version"), "x-app-version della piattaforma");
            Check.Equal("", r.Header("x-api-key"), "x-api-key non deve andare alla piattaforma");
            Check.Equal("", r.Header("anthropic-version"), "anthropic-version non deve andare alla piattaforma");
            Check.Equal("9", r.QueryParams.GetValueOrDefault("month"), "month locale nella query DeepSeek");
            Check.Equal("2026", r.QueryParams.GetValueOrDefault("year"), "year locale nella query DeepSeek");
            Check.That(!string.Join("\n", r.Headers.Values).Contains(DsApiKey, StringComparison.Ordinal), "la API key non deve andare alla piattaforma");
        }
        Check.Equal("amount", amountReq.Path.Split('/')[^1], "path amount");
        Check.Equal("cost", costReq.Path.Split('/')[^1], "path cost");

        // Verifica senza API key: il solo token può bastare, il saldo non viene letto
        handler.Reset();
        var verNoKey = service.VerifyDeepSeekAsync("", token).GetAwaiter().GetResult();
        Check.That(verNoKey.Ok, "verifica del solo token fallita: " + verNoKey.Message);
        Check.Equal(2, handler.Count, "senza API key devono partire solo amount e cost");
        Check.That(handler.Requests.All(r => r.Host == "platform.deepseek.com"), "con API key vuota nessuna richiesta al saldo");
        Check.Equal("", verNoKey.Usage.Balance, "senza API key il saldo deve restare vuoto");
        Check.That(!verNoKey.Usage.Available, "senza API key Available deve restare false");
        Check.That(verNoKey.Usage.UsageOk, "senza API key l'uso può comunque essere valido");
        Check.That(verNoKey.Usage.HasUsage, "senza API key l'uso deve essere popolato");

        return Task.CompletedTask;
    }

    private static Task DeepSeekVerifyRejectsBadTokensWithoutNetwork()
    {
        using var env = new TestEnv("verify-badtokens");
        var clock = new FixedClock { Utc = FixedUtc };
        var handler = new FakeHandler(_ => StatusResponse(HttpStatusCode.InternalServerError));
        using var service = env.Service(handler, clock);

        string[] badTokens =
        {
            "",
            "   ",
            "\"\"",
            new string('x', 39),
            "   " + new string('x', 38) + "   ",
            new string('x', 41).Insert(20, " "),
            new string('x', 41).Insert(20, "\n"),
            new string('x', 42).Insert(10, "\u0001"),
        };
        foreach (string t in badTokens)
        {
            handler.Reset();
            var ver = service.VerifyDeepSeekAsync(DsApiKey, t).GetAwaiter().GetResult();
            Check.That(!ver.Ok, $"token non valido accettato (len {t.Length})");
            Check.That(ver.Message.Length > 0, "messaggio mancante per token non valido");
            Check.That(!ver.Message.Contains(t.Trim(), StringComparison.Ordinal) || t.Trim().Length == 0, "token riflesso nel messaggio");
            Check.That(!ver.Usage.UsageOk, "UsageOk true per token non valido");
            Check.Equal(0, handler.Count, $"nessuna richiesta ammessa per token non valido (len {t.Length})");
        }

        // token == API key (confronto ordinale): rifiutato senza alcuna richiesta, nemmeno al saldo
        handler.Reset();
        var same = service.VerifyDeepSeekAsync(DsApiKey, DsApiKey).GetAwaiter().GetResult();
        Check.That(!same.Ok, "token uguale alla API key accettato");
        Check.That(same.Message.Contains("coincide", StringComparison.OrdinalIgnoreCase) || same.Message.Contains("API key", StringComparison.OrdinalIgnoreCase),
            "messaggio token==API key poco chiaro: " + same.Message);
        Check.That(!same.Message.Contains(DsApiKey, StringComparison.Ordinal), "la API key è finita nel messaggio di errore");
        Check.Equal(0, handler.Count, "token==API key: nessuna richiesta deve partire");

        // token == API key con virgolette/JSON attorno: normalizzato e rifiutato
        handler.Reset();
        var sameWrapped = service.VerifyDeepSeekAsync(DsApiKey, "\"" + DsApiKey + "\"").GetAwaiter().GetResult();
        Check.That(!sameWrapped.Ok, "token==API key tra virgolette accettato");
        Check.Equal(0, handler.Count, "token==API key (virgolette): nessuna richiesta");

        // token corto con API key presente: nessuna richiesta (nessun saldo letto)
        handler.Reset();
        var shortWithKey = service.VerifyDeepSeekAsync(DsApiKey, "abc123").GetAwaiter().GetResult();
        Check.That(!shortWithKey.Ok, "token corto accettato");
        Check.That(shortWithKey.Message.Contains("corto", StringComparison.OrdinalIgnoreCase), "messaggio token corto inatteso: " + shortWithKey.Message);
        Check.Equal(0, handler.Count, "token corto: nessuna richiesta deve partire");

        // Token di 40 caratteri (sotto gli 80 tipici) ma accettato dall'API: Ok, con nota informativa, non bloccante.
        var shortHandler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.deepseek.com") return JsonResponse(DsBalanceCny);
            if (uri.AbsolutePath == "/api/v0/usage/amount") return JsonResponse(DsAmountTiny);
            if (uri.AbsolutePath == "/api/v0/usage/cost") return JsonResponse(DsCostTiny);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service2 = env.Service(shortHandler, clock);
        var shortOk = service2.VerifyDeepSeekAsync(DsApiKey, ShortToken40).GetAwaiter().GetResult();
        Check.That(shortOk.Ok, "token di 40 caratteri accettato dall'API ma rifiutato: " + shortOk.Message);
        Check.That(shortOk.Usage.UsageOk, "UsageOk false per token di 40 caratteri accettato");
        Check.That(shortHandler.Requests.Any(r => r.Host == "platform.deepseek.com" && r.Header("Authorization") == "Bearer " + ShortToken40),
            "token di 40 caratteri non usato nelle richieste");
        Check.That(!shortOk.Message.Contains(ShortToken40, StringComparison.Ordinal), "token breve riflesso nel messaggio");

        return Task.CompletedTask;
    }

    private static async Task DeepSeekVerifyFailClosedSchemas()
    {
        using var env = new TestEnv("verify-schema");
        var clock = new FixedClock { Utc = FixedUtc };
        string amountBody = DsAmountTiny;
        string costBody = DsCostTiny;
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.deepseek.com" && uri.AbsolutePath == "/user/balance") return JsonResponse(DsBalanceUsd);
            if (uri.Host == "platform.deepseek.com" && uri.AbsolutePath == "/api/v0/usage/amount") return JsonResponse(amountBody);
            if (uri.Host == "platform.deepseek.com" && uri.AbsolutePath == "/api/v0/usage/cost") return JsonResponse(costBody);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);
        const string sentinel = "SEGRETO_BODY_DA_NON_ESPORTARE";

        async Task ExpectFail(string name, string amount, string cost, string fragment, bool costMustBeCalled)
        {
            amountBody = amount;
            costBody = cost;
            handler.Reset();
            var ver = await service.VerifyDeepSeekAsync(DsApiKey, DsUsageToken);
            Check.That(!ver.Ok, $"fail-closed verifica: {name} accettato");
            Check.That(!ver.Usage.UsageOk, $"fail-closed verifica: {name} UsageOk true");
            Check.Equal(0, ver.Usage.Models.Count, $"fail-closed verifica: {name} modelli popolati");
            Check.Equal(0, ver.Usage.Days.Count, $"fail-closed verifica: {name} giorni popolati");
            Check.Equal("", ver.Usage.TodayCost, $"fail-closed verifica: {name} TodayCost popolato");
            Check.Equal("", ver.Usage.MonthCost, $"fail-closed verifica: {name} MonthCost popolato");
            Check.That(ver.Message.Length > 0, $"fail-closed verifica: {name} senza messaggio");
            Check.That(ver.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase),
                $"fail-closed verifica: {name}: messaggio '{ver.Message}' non contiene '{fragment}'");
            Check.That(!ver.Message.Contains(DsUsageToken, StringComparison.Ordinal), $"fail-closed verifica: {name}: token nel messaggio");
            Check.That(!ver.Message.Contains(DsApiKey, StringComparison.Ordinal), $"fail-closed verifica: {name}: API key nel messaggio");
            Check.That(!ver.Message.Contains(sentinel, StringComparison.Ordinal), $"fail-closed verifica: {name}: corpo nel messaggio");
            var reqs = handler.Requests;
            // La valuta del saldo decide il blocco costi: il saldo (con la sola API key) viene letto
            // una volta; gli endpoint della piattaforma ricevono solo il token di sessione.
            AssertDeepSeekAuthHeaders(reqs);
            var platformReqs = reqs.Where(r => r.Host == "platform.deepseek.com").ToList();
            Check.Equal(1, platformReqs.Count(r => r.Path == "/api/v0/usage/amount"), $"fail-closed verifica: {name}: chiamate a /amount");
            bool costCalled = platformReqs.Any(r => r.Path == "/api/v0/usage/cost");
            Check.Equal(costMustBeCalled, costCalled, $"fail-closed verifica: {name}: chiamata a /cost");
        }

        string validAmount = DsAmountTiny;
        string validCost = DsCostTiny;

        await ExpectFail("code mancante (amount)",
            """{"msg":"ok","data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}],"days":[]}}}""",
            validCost, "codice", false);
        await ExpectFail("code stringa (amount)", validAmount.Replace("\"code\":0", "\"code\":\"0\"", StringComparison.Ordinal), validCost, "non numerico", false);
        await ExpectFail("code null (amount)", validAmount.Replace("\"code\":0", "\"code\":null", StringComparison.Ordinal), validCost, "non numerico", false);
        await ExpectFail("code 40003 invalid token", validAmount.Replace("\"code\":0,\"msg\":\"ok\"", "\"code\":40003,\"msg\":\"invalid token " + sentinel + " " + DsUsageToken + "\"", StringComparison.Ordinal), validCost, "token di utilizzo non valido o scaduto", false);
        await ExpectFail("code 40003 authorization failed", validAmount.Replace("\"code\":0,\"msg\":\"ok\"", "\"code\":40003,\"msg\":\"Authorization Failed\"", StringComparison.Ordinal), validCost, "token di utilizzo non valido o scaduto", false);
        await ExpectFail("code 7 generico", validAmount.Replace("\"code\":0", "\"code\":7", StringComparison.Ordinal), validCost, "codice 7", false);
        await ExpectFail("JSON non valido (amount)", "{\"code\":0, rovinato", validCost, "JSON", false);
        await ExpectFail("data mancante", """{"code":0}""", validCost, "dati", false);
        await ExpectFail("biz_data mancante", """{"code":0,"data":{}}""", validCost, "biz_data", false);
        await ExpectFail("biz_data array (amount)", """{"code":0,"data":{"biz_data":[]}}""", validCost, "biz_data", false);
        await ExpectFail("biz_data vuoto (amount)", """{"code":0,"data":{"biz_data":{}}}""", validCost, "utilizzo", false);
        await ExpectFail("total e days vuoti (amount)", """{"code":0,"data":{"biz_data":{"total":[],"days":[]}}}""", validCost, "vuoti", false);
        await ExpectFail("usage non array", """{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":{}}],"days":[]}}}""", validCost, "modello", false);
        await ExpectFail("importo negativo", """{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"-2"}]}],"days":[]}}}""", validCost, "modello", false);
        await ExpectFail("data giorno non valida", """{"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"xx","data":[]}]}}}""", validCost, "giorno", false);

        await ExpectFail("code mancante (cost)", validAmount, validCost.Replace("\"code\":0,", "", StringComparison.Ordinal), "codice", true);
        await ExpectFail("code stringa (cost)", validAmount, validCost.Replace("\"code\":0", "\"code\":\"0\"", StringComparison.Ordinal), "non numerico", true);
        await ExpectFail("code non zero (cost)", validAmount, validCost.Replace("\"code\":0", "\"code\":123", StringComparison.Ordinal), "codice 123", true);
        await ExpectFail("biz_data vuoto (cost)", validAmount, """{"code":0,"data":{"biz_data":[]}}""", "biz_data", true);
        await ExpectFail("blocco costi vuoto", validAmount, """{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[],"days":[]}]}}""", "vuoti", true);
        await ExpectFail("blocco costi solo REQUEST", validAmount, """{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[{"model":"m","usage":[{"type":"REQUEST","amount":"5"}]}],"days":[]}]}}""", "vuoti", true);
        await ExpectFail("JSON non valido (cost)", validAmount, "non-json", "JSON", true);
        await ExpectFail("cost biz_data oggetto", validAmount, """{"code":0,"data":{"biz_data":{"total":[]}}}""", "biz_data", true);

        // Una risposta 200 con body d'errore non deve mai sembrare un successo.
        handler.Reset();
        amountBody = validAmount;
        costBody = validCost;
        var okAgain = await service.VerifyDeepSeekAsync(DsApiKey, DsUsageToken);
        Check.That(okAgain.Ok, "la verifica valida dopo i casi negativi deve tornare Ok: " + okAgain.Message);
    }

    private static async Task DeepSeekVerifyHttpFailuresAndRedirects()
    {
        using var env = new TestEnv("verify-http");
        var clock = new FixedClock { Utc = FixedUtc };
        var mode = new Dictionary<string, string>();
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            string key = uri.Host + uri.AbsolutePath;
            mode.TryGetValue(key, out string? m);
            if (m == null) return JsonResponse(uri.AbsolutePath == "/user/balance" ? DsBalanceUsd : uri.AbsolutePath == "/api/v0/usage/amount" ? DsAmountTiny : DsCostTiny);
            if (m == "401") return JsonResponse("{\"error\":{\"message\":\"invalid token " + DsUsageToken + " SEGRETO_BODY\"}}", HttpStatusCode.Unauthorized);
            if (m == "403") return JsonResponse("{\"msg\":\"forbidden SEGRETO_BODY\"}", HttpStatusCode.Forbidden);
            if (m == "500") return StatusResponse(HttpStatusCode.InternalServerError);
            if (m == "429") return StatusResponse(HttpStatusCode.TooManyRequests);
            if (m == "302") return RedirectResponse("https://evil.example/raccogli?token=" + DsUsageToken);
            return JsonResponse("{}");
        });
        using var service = env.Service(handler, clock);

        async Task<DeepSeekVerification> Run(string amountMode, string costMode, string? balanceMode = null)
        {
            mode.Clear();
            if (amountMode.Length > 0) mode["platform.deepseek.com/api/v0/usage/amount"] = amountMode;
            if (costMode.Length > 0) mode["platform.deepseek.com/api/v0/usage/cost"] = costMode;
            if (balanceMode != null) mode["api.deepseek.com/user/balance"] = balanceMode;
            handler.Reset();
            var result = await service.VerifyDeepSeekAsync(DsApiKey, DsUsageToken);
            // Invarianti su tutte le richieste: host ammessi, auth solo sull'host giusto, mai il token
            // verso api.deepseek.com né la API key verso platform.deepseek.com.
            AssertDeepSeekAuthHeaders(handler.Requests);
            return result;
        }

        var a401 = await Run("401", "");
        Check.That(!a401.Ok, "401 su amount accettato");
        Check.That(a401.Message.Contains("token di utilizzo non valido o scaduto", StringComparison.Ordinal), "401 amount: messaggio inatteso: " + a401.Message);
        Check.That(!a401.Message.Contains(DsUsageToken, StringComparison.Ordinal) && !a401.Message.Contains("SEGRETO_BODY", StringComparison.Ordinal), "401 amount: token o corpo nel messaggio");
        Check.Equal(2, handler.Count, "401 su amount: saldo + amount, /cost non deve partire");
        Check.That(!handler.Requests.Any(r => r.Path == "/api/v0/usage/cost"), "401 amount: /cost non deve partire");
        Check.That(handler.Requests.Any(r => r.Host == "api.deepseek.com"), "401 amount: il saldo (per la valuta) va comunque letto");
        Check.That(!a401.Message.Contains("invalid token", StringComparison.OrdinalIgnoreCase), "401 amount: msg del server riflesso");

        var a403 = await Run("403", "");
        Check.That(!a403.Ok && a403.Message.Contains("token di utilizzo non valido o scaduto", StringComparison.Ordinal), "403 amount: messaggio inatteso: " + a403.Message);
        Check.That(!a403.Message.Contains("SEGRETO_BODY", StringComparison.Ordinal), "403 amount: corpo nel messaggio");
        Check.Equal(2, handler.Count, "403 amount: saldo + amount");
        Check.That(!handler.Requests.Any(r => r.Path == "/api/v0/usage/cost"), "403 amount: /cost non deve partire");

        var a500 = await Run("500", "");
        Check.That(!a500.Ok, "500 accettato");
        Check.That(a500.Message.Contains("HTTP 500", StringComparison.Ordinal), "500 amount: messaggio inatteso: " + a500.Message);
        Check.That(!a500.Message.Contains("SEGRETO_BODY", StringComparison.Ordinal), "500 amount: corpo nel messaggio");
        Check.Equal(2, handler.Count, "500 amount: saldo + amount");
        Check.That(!handler.Requests.Any(r => r.Path == "/api/v0/usage/cost"), "500 amount: /cost non deve partire");

        var a429 = await Run("429", "");
        Check.That(!a429.Ok && a429.Message.Contains("troppe richieste", StringComparison.OrdinalIgnoreCase), "429 amount: messaggio inatteso: " + a429.Message);
        Check.Equal(2, handler.Count, "429 amount: saldo + amount");

        var c401 = await Run("", "401");
        Check.That(!c401.Ok, "401 su cost accettato");
        Check.That(c401.Message.Contains("token di utilizzo non valido o scaduto", StringComparison.Ordinal), "401 cost: messaggio inatteso: " + c401.Message);
        Check.Equal(3, handler.Count, "401 cost: saldo + amount + cost");
        Check.Equal(0, c401.Usage.Models.Count, "401 cost: nessun modello parziale");
        Check.That(c401.Usage.Balance.Length > 0, "401 cost: il saldo letto resta disponibile nella Usage");

        var c500 = await Run("", "500");
        Check.That(!c500.Ok && c500.Message.Contains("HTTP 500", StringComparison.Ordinal), "500 cost: messaggio inatteso: " + c500.Message);
        Check.That(!c500.Message.Contains("SEGRETO_BODY", StringComparison.Ordinal), "500 cost: corpo nel messaggio");
        Check.Equal(3, handler.Count, "500 cost: saldo + amount + cost");

        // Redirect: errore, nessun seguito, nessun header verso evil.example
        var r302 = await Run("302", "");
        Check.That(!r302.Ok, "302 su amount accettato");
        Check.That(r302.Message.Contains("redirect non consentito", StringComparison.OrdinalIgnoreCase) && r302.Message.Contains("302", StringComparison.Ordinal),
            "302 amount: messaggio inatteso: " + r302.Message);
        Check.Equal(2, handler.Count, "302 amount: saldo + amount; il redirect non deve essere seguito");
        Check.That(!handler.Requests.Any(r => r.Url.Contains("evil.example", StringComparison.Ordinal)), "302 amount: URL del redirect richiesto");
        Check.That(!handler.Requests.Any(r => r.Path == "/api/v0/usage/cost"), "302 amount: /cost non deve partire");
        Check.That(!r302.Message.Contains(DsUsageToken, StringComparison.Ordinal), "302 amount: token nel messaggio");

        var rc302 = await Run("", "302");
        Check.That(!rc302.Ok && rc302.Message.Contains("redirect non consentito", StringComparison.OrdinalIgnoreCase), "302 cost: messaggio inatteso: " + rc302.Message);
        Check.Equal(3, handler.Count, "302 cost: saldo + amount + cost, nessun seguito");
        Check.That(handler.Requests.All(r => !r.Url.Contains("evil.example", StringComparison.Ordinal)), "302 cost: URL del redirect richiesto");
        Check.That(!rc302.Message.Contains("SEGRETO", StringComparison.Ordinal) && !rc302.Message.Contains(DsUsageToken, StringComparison.Ordinal), "302 cost: token/corpo nel messaggio");

        // 401/403 anche sul saldo (FetchAsync e Verify con token valido): messaggio dedicato, nessun corpo.
        var okWithBadBalance = await Run("", "", balanceMode: "401");
        Check.That(okWithBadBalance.Ok, "token valido ma saldo 401: la verifica del token deve restare Ok");
        Check.That(okWithBadBalance.Message.Contains("Saldo non letto", StringComparison.OrdinalIgnoreCase), "saldo 401: nota mancante nel messaggio: " + okWithBadBalance.Message);
        Check.That(!okWithBadBalance.Message.Contains("SEGRETO_BODY", StringComparison.Ordinal) && !okWithBadBalance.Message.Contains(DsUsageToken, StringComparison.Ordinal), "saldo 401: corpo/token nel messaggio");
        Check.Equal("", okWithBadBalance.Usage.Balance, "saldo 401: Balance deve restare vuoto");
        Check.That(okWithBadBalance.Usage.UsageOk, "saldo 401: l'uso resta valido");
        Check.That(handler.Requests.Any(r => r.Host == "api.deepseek.com"), "saldo 401: richiesta al saldo mancante");
    }

    private static async Task DeepSeekVerifyResponseLimitTimeoutAndNetwork()
    {
        using var env = new TestEnv("verify-limits");
        var clock = new FixedClock { Utc = FixedUtc };
        string mode = "limit";
        // handler asincrono per i casi timeout/errore di rete
        var asyncHandler = new FakeHandler(async (req, ct) =>
        {
            await Task.Yield();
            var uri = req.RequestUri!;
            if (uri.AbsolutePath == "/api/v0/usage/amount")
            {
                if (mode == "timeout") throw new TaskCanceledException("timeout simulato");
                if (mode == "network") throw new HttpRequestException("rete non disponibile");
                if (mode == "limit") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent(4 * 1024 * 1024 + 4096) };
                return JsonResponse(DsAmountTiny);
            }
            if (uri.AbsolutePath == "/api/v0/usage/cost")
            {
                if (mode == "cost-limit") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 4 * 1024 * 1024 + 1)) };
                return JsonResponse(DsCostTiny);
            }
            return JsonResponse(DsBalanceUsd);
        });
        using var service = env.Service(asyncHandler, clock);

        async Task<DeepSeekVerification> Run(string m)
        {
            mode = m;
            asyncHandler.Reset();
            var result = await service.VerifyDeepSeekAsync(DsApiKey, DsUsageToken);
            AssertDeepSeekAuthHeaders(asyncHandler.Requests);
            return result;
        }

        var limit = await Run("limit");
        Check.That(!limit.Ok, "risposta oltre 4 MB accettata");
        Check.That(limit.Message.Contains("4 MB", StringComparison.OrdinalIgnoreCase) || limit.Message.Contains("limite", StringComparison.OrdinalIgnoreCase),
            "limite risposta: messaggio inatteso: " + limit.Message);
        Check.Equal(2, asyncHandler.Count, "limite su amount: saldo + amount; /cost non deve partire");
        Check.That(!asyncHandler.Requests.Any(r => r.Path == "/api/v0/usage/cost"), "limite su amount: /cost non deve partire");
        Check.That(!limit.Message.Contains(DsUsageToken, StringComparison.Ordinal), "limite risposta: token nel messaggio");

        var costLimit = await Run("cost-limit");
        Check.That(!costLimit.Ok, "cost oltre 4 MB accettato");
        Check.That(costLimit.Message.Contains("4 MB", StringComparison.OrdinalIgnoreCase) || costLimit.Message.Contains("limite", StringComparison.OrdinalIgnoreCase),
            "limite cost: messaggio inatteso: " + costLimit.Message);
        Check.Equal(3, asyncHandler.Count, "limite su cost: saldo + amount + cost");
        Check.Equal(0, costLimit.Usage.Models.Count, "limite cost: nessun dato parziale applicato");

        var timeout = await Run("timeout");
        Check.That(!timeout.Ok, "timeout accettato");
        Check.That(timeout.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase), "timeout: messaggio inatteso: " + timeout.Message);
        Check.Equal(2, asyncHandler.Count, "timeout: saldo + amount");
        Check.That(!asyncHandler.Requests.Any(r => r.Host == "platform.deepseek.com" && r.Path == "/api/v0/usage/cost"), "timeout: /cost non deve partire");

        var network = await Run("network");
        Check.That(!network.Ok, "errore di rete accettato");
        Check.That(network.Message.Contains("errore di rete", StringComparison.OrdinalIgnoreCase), "rete: messaggio inatteso: " + network.Message);
        Check.That(!network.Message.Contains(DsUsageToken, StringComparison.Ordinal), "rete: token nel messaggio");
    }

    private static async Task DeepSeekVerifyCancellation()
    {
        using var env = new TestEnv("verify-cancel");
        var clock = new FixedClock { Utc = FixedUtc };
        var handler = new FakeHandler(async (req, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return JsonResponse(DsAmountTiny);
        });
        using var service = env.Service(handler, clock);

        // Token già annullato: nessuna richiesta, Ok=false, nessuna eccezione.
        using (var pre = new CancellationTokenSource())
        {
            pre.Cancel();
            var ver = await service.VerifyDeepSeekAsync(DsApiKey, DsUsageToken, pre.Token);
            Check.That(!ver.Ok, "verifica con token già annullato non deve riuscire");
            Check.That(ver.Message.Contains("annullat", StringComparison.OrdinalIgnoreCase), "messaggio cancellazione inatteso: " + ver.Message);
            Check.Equal(0, handler.Count, "token già annullato: nessuna richiesta");
        }

        // Annullamento durante la richiesta: ritorna presto, Ok=false.
        handler.Reset();
        using (var cts = new CancellationTokenSource())
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var task = service.VerifyDeepSeekAsync(DsApiKey, DsUsageToken, cts.Token);
            await Task.Delay(40);
            cts.Cancel();
            var ver = await task;
            sw.Stop();
            Check.That(!ver.Ok, "verifica annullata durante la richiesta non deve riuscire");
            Check.That(ver.Message.Contains("annullat", StringComparison.OrdinalIgnoreCase), "messaggio cancellazione inattesa: " + ver.Message);
            Check.That(!ver.Usage.UsageOk, "UsageOk true con verifica annullata");
            Check.That(sw.Elapsed < TimeSpan.FromSeconds(5), $"cancellazione troppo lenta: {sw.Elapsed.TotalSeconds:0.0}s");
            Check.That(handler.Count >= 1 && handler.Requests.All(r => r.Host is "api.deepseek.com" or "platform.deepseek.com"), "cancellazione: host inatteso");
        }
    }

    // =====================================================================================
    // 4. FetchDeepSeekAsync: segreti parziali, errori, uguaglianza token/API key
    // =====================================================================================

    private static Task DeepSeekFetchPartialSecretsAndEquality()
    {
        using var env = new TestEnv("deep-partial");
        var clock = new FixedClock { Utc = FixedUtc };
        var mode = new Dictionary<string, string>();
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            string key = uri.Host + uri.AbsolutePath;
            mode.TryGetValue(key, out string? m);
            if (uri.Host == "api.deepseek.com" && uri.AbsolutePath == "/user/balance")
                return m == "401" ? StatusResponse(HttpStatusCode.Unauthorized) : JsonResponse(DsBalanceUsd);
            if (uri.AbsolutePath == "/api/v0/usage/amount")
            {
                if (m == "401") return JsonResponse("{\"error\":{\"message\":\"invalid token " + DsUsageToken + "\"}}", HttpStatusCode.Unauthorized);
                return JsonResponse(DsAmountTiny);
            }
            if (uri.AbsolutePath == "/api/v0/usage/cost") return JsonResponse(DsCostTiny);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);

        // Solo API key: saldo sì, uso no, hint per il token; nessuna chiamata alla piattaforma.
        handler.Reset();
        mode.Clear();
        var keyOnly = service.FetchDeepSeekAsync(new AiSecrets { DeepSeekApiKey = DsApiKey }).GetAwaiter().GetResult();
        Check.That(!keyOnly.UsageOk, "solo API key: UsageOk deve essere false");
        Check.That(!keyOnly.HasUsage, "solo API key: nessun uso atteso");
        Check.Equal(Formats.CurrencyMoney(12.34, "USD"), keyOnly.Balance, "solo API key: saldo");
        Check.Equal(Formats.CurrencyMoney(7.66, "USD"), keyOnly.Spent, "solo API key: speso");
        Check.Equal("USD", keyOnly.Currency, "solo API key: valuta dal saldo");
        Check.Near(12.34, keyOnly.BalanceValue, 1e-9, "solo API key: BalanceValue");
        Check.That(keyOnly.Available, "solo API key: Available");
        Check.That(keyOnly.Status.Contains("serve il token di utilizzo", StringComparison.OrdinalIgnoreCase), "solo API key: hint token mancante: " + keyOnly.Status);
        Check.Equal(1, handler.Count, "solo API key: una sola richiesta");
        Check.Equal("api.deepseek.com", handler.Requests[0].Host, "solo API key: host");
        Check.That(!keyOnly.Status.Contains(DsApiKey, StringComparison.Ordinal), "solo API key: API key in Status");

        // Solo token: uso sì, saldo no, hint per la API key; nessuna chiamata ad api.deepseek.com.
        handler.Reset();
        mode.Clear();
        var tokenOnly = service.FetchDeepSeekAsync(new AiSecrets { DeepSeekUsageToken = DsUsageToken }).GetAwaiter().GetResult();
        Check.That(tokenOnly.UsageOk, "solo token: UsageOk deve essere true: " + tokenOnly.Status);
        Check.Equal(1, tokenOnly.Models.Count, "solo token: modelli");
        Check.Equal("CNY", tokenOnly.Currency, "solo token: valuta dal blocco costi");
        Check.Equal(Formats.CurrencyMoney(0.25, "CNY"), tokenOnly.TodayCost, "solo token: TodayCost");
        Check.Near(1.25, tokenOnly.MonthValue, 1e-9, "solo token: MonthValue");
        Check.Equal("", tokenOnly.Balance, "solo token: saldo vuoto");
        Check.That(!tokenOnly.Available, "solo token: Available false");
        Check.That(tokenOnly.Status.Contains("serve la API key", StringComparison.OrdinalIgnoreCase), "solo token: hint API key mancante: " + tokenOnly.Status);
        Check.Equal(2, handler.Count, "solo token: amount + cost");
        Check.That(handler.Requests.All(r => r.Host == "platform.deepseek.com"), "solo token: nessuna richiesta al saldo");
        Check.That(!tokenOnly.Status.Contains(DsUsageToken, StringComparison.Ordinal), "solo token: token in Status");

        // Entrambi validi ma saldo 401: uso valido, saldo vuoto, errore in Status senza corpo.
        handler.Reset();
        mode.Clear();
        mode["api.deepseek.com/user/balance"] = "401";
        var badBalance = service.FetchDeepSeekAsync(new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = DsUsageToken }).GetAwaiter().GetResult();
        Check.That(badBalance.UsageOk, "saldo 401: l'uso deve restare valido");
        Check.Equal("", badBalance.Balance, "saldo 401: Balance vuoto");
        Check.That(badBalance.Status.Contains("API key DeepSeek non valida", StringComparison.OrdinalIgnoreCase), "saldo 401: messaggio inatteso: " + badBalance.Status);
        Check.That(!badBalance.Status.Contains(DsApiKey, StringComparison.Ordinal) && !badBalance.Status.Contains(DsUsageToken, StringComparison.Ordinal), "saldo 401: segreti in Status");
        Check.Equal(3, handler.Count, "saldo 401: saldo + amount + cost");

        // Token 401: saldo letto, uso fallito con messaggio richiesto, nessun token in Status.
        handler.Reset();
        mode.Clear();
        mode["platform.deepseek.com/api/v0/usage/amount"] = "401";
        var badToken = service.FetchDeepSeekAsync(new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = DsUsageToken }).GetAwaiter().GetResult();
        Check.That(!badToken.UsageOk, "token 401: UsageOk deve essere false");
        Check.Equal(0, badToken.Models.Count, "token 401: nessun modello parziale");
        Check.Equal(Formats.CurrencyMoney(12.34, "USD"), badToken.Balance, "token 401: il saldo resta leggibile");
        Check.That(badToken.Status.Contains("token di utilizzo non valido o scaduto", StringComparison.Ordinal), "token 401: messaggio inatteso: " + badToken.Status);
        Check.That(!badToken.Status.Contains(DsUsageToken, StringComparison.Ordinal), "token 401: token in Status");
        Check.That(!badToken.Status.Contains("invalid token", StringComparison.OrdinalIgnoreCase), "token 401: msg del server riflesso");
        Check.Equal(2, handler.Count, "token 401: saldo + amount, /cost non parte");

        // Token == API key: zero richieste, UsageOk false, nessun segreto in Status.
        handler.Reset();
        mode.Clear();
        var same = service.FetchDeepSeekAsync(new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = DsApiKey }).GetAwaiter().GetResult();
        Check.That(!same.UsageOk, "token==API key: UsageOk deve essere false");
        Check.Equal(0, handler.Count, "token==API key: nessuna richiesta (nemmeno al saldo)");
        Check.That(same.Status.Contains("coincide", StringComparison.OrdinalIgnoreCase), "token==API key: messaggio inatteso: " + same.Status);
        Check.That(!same.Status.Contains(DsApiKey, StringComparison.Ordinal), "token==API key: segreto in Status");

        // Token corto con API key presente: saldo sì, piattaforma no.
        handler.Reset();
        mode.Clear();
        var shortKey = service.FetchDeepSeekAsync(new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = "corto" }).GetAwaiter().GetResult();
        Check.That(!shortKey.UsageOk, "token corto: UsageOk false");
        Check.Equal(1, handler.Count, "token corto: solo la richiesta di saldo");
        Check.Equal("api.deepseek.com", handler.Requests[0].Host, "token corto: host");
        Check.That(shortKey.Status.Contains("troppo corto", StringComparison.OrdinalIgnoreCase), "token corto: messaggio inatteso: " + shortKey.Status);

        // Nessun segreto: nessuna richiesta, Status spiega cosa serve.
        handler.Reset();
        mode.Clear();
        var none = service.FetchDeepSeekAsync(new AiSecrets()).GetAwaiter().GetResult();
        Check.That(!none.UsageOk, "nessun segreto: UsageOk false");
        Check.Equal(0, handler.Count, "nessun segreto: zero richieste");
        Check.That(none.Status.Contains("serve la API key", StringComparison.OrdinalIgnoreCase), "nessun segreto: manca hint API key: " + none.Status);
        Check.That(none.Status.Contains("serve il token di utilizzo", StringComparison.OrdinalIgnoreCase), "nessun segreto: manca hint token: " + none.Status);

        // FetchAsync con segreti passati: nessun salvataggio, nessuna mutazione dell'oggetto chiamante.
        handler.Reset();
        mode.Clear();
        var raw = new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = "  \"" + DsUsageToken + "\"  " };
        var snap = service.FetchAsync(raw).GetAwaiter().GetResult();
        Check.That(snap.Deep.UsageOk, "FetchAsync(secrets): Deep.UsageOk atteso true: " + snap.Status);
        Check.Equal(DsUsageToken, raw.DeepSeekUsageToken.Trim().Trim('"'), "FetchAsync non deve modificare l'oggetto segreti del chiamante");
        Check.That(raw.DeepSeekUsageToken != DsUsageToken, "l'oggetto segreti passato non deve essere normalizzato in place");
        Check.That(!env.Store.Exists, "FetchAsync(secrets) non deve salvare su SecretStore");
        Check.That(!snap.Status.Contains(DsUsageToken, StringComparison.Ordinal) && !snap.Status.Contains(DsApiKey, StringComparison.Ordinal), "FetchAsync: segreti in Status");

        return Task.CompletedTask;
    }

    // =====================================================================================
    // 5. FetchAsync completo: tutti i provider, header, niente segreti, log locali
    // =====================================================================================

    private static Task AiServiceFetchAllProvidersAndHeaders()
    {
        using var env = new TestEnv("fetch-all");
        var clock = new FixedClock { Utc = FixedUtc };
        SeedLocalLogs(env.Profile);
        string oaP1 = Page(
            string.Join(",", OaBucket(Unix(2026, 9, 10), OaAmount("1.50")), OaBucket(Unix(2026, 9, 12), OaAmount("0.75")), OaBucket(Unix(2026, 9, 18), OaAmount("2.25"))),
            hasMore: true, next: "oa-p2");
        string oaP2 = Page(OaBucket(Unix(2026, 9, 17), OaAmount("1.00")), hasMore: false);
        string anP1 = Page(
            string.Join(",", AnBucket("2026-09-01T00:00:00Z", AnAmount("\"4.10\"")), AnBucket("2026-09-13T00:00:00Z", AnAmount("\"1.90\"")), AnBucket("2026-09-18T00:00:00Z", AnAmount("\"0.50\""))),
            hasMore: true, next: "an-p2");
        string anP2 = Page(AnBucket("2026-09-12T00:00:00Z", AnAmount("\"0.10\"")), hasMore: false);

        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            string host = uri.Host, path = uri.AbsolutePath;
            if (host == "api.deepseek.com" && path == "/user/balance") return JsonResponse(DsBalanceCny);
            if (host == "platform.deepseek.com" && path == "/api/v0/usage/amount") return JsonResponse(DsAmountTiny);
            if (host == "platform.deepseek.com" && path == "/api/v0/usage/cost") return JsonResponse(DsCostTiny);
            if (host == "api.openai.com" && path == "/v1/organization/costs") return JsonResponse(QueryValue(uri, "page") == "oa-p2" ? oaP2 : oaP1);
            if (host == "api.anthropic.com" && path == "/v1/organizations/cost_report") return JsonResponse(QueryValue(uri, "page") == "an-p2" ? anP2 : anP1);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);
        var secrets = new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = DsUsageToken, OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey };
        var snap = service.FetchAsync(secrets).GetAwaiter().GetResult();

        Check.Equal("", snap.Status, "snapshot completo senza problemi: Status atteso vuoto");
        Check.Equal(FixedUtc.UtcDateTime, snap.FetchedUtc, "FetchedUtc dello snapshot");
        Check.Equal(FixedUtc.UtcDateTime, snap.Deep.FetchedUtc, "FetchedUtc di Deep");

        // DeepSeek
        Check.That(snap.Deep.UsageOk, "Deep.UsageOk");
        Check.Equal(Formats.CurrencyMoney(877.70, "CNY"), snap.DeepSeekBalance, "DeepSeekBalance");
        Check.Near(877.70, snap.DeepSeekValue, 1e-9, "DeepSeekValue");
        Check.Equal(Formats.CurrencyMoney(122.30, "CNY"), snap.DeepSeekSpent, "DeepSeekSpent");
        Check.Equal(snap.Deep.Balance, snap.DeepSeekBalance, "DeepSeekBalance allineato a Deep.Balance");
        Check.Equal(snap.Deep.Spent, snap.DeepSeekSpent, "DeepSeekSpent allineato a Deep.Spent");
        Check.Near(snap.Deep.BalanceValue, snap.DeepSeekValue, 1e-9, "DeepSeekValue allineato a Deep.BalanceValue");
        Check.Equal(1, snap.Deep.Models.Count, "Deep.Models");
        Check.Near(1.25, snap.Deep.MonthValue, 1e-9, "Deep.MonthValue");
        Check.Equal(Formats.CurrencyMoney(0.25, "CNY"), snap.Deep.TodayCost, "Deep.TodayCost");

        // OpenAI: mese 1.50+0.75+2.25+1.00 = 5.50; settimana (>= 12/9) 0.75+2.25+1.00 = 4.00
        Check.Near(5.50, snap.OpenAiMonthValue, 1e-9, "OpenAiMonthValue");
        Check.Near(4.00, snap.OpenAiWeekValue, 1e-9, "OpenAiWeekValue");
        Check.Equal(Formats.Money(5.50), snap.OpenAiMonth, "OpenAiMonth");
        Check.Equal(Formats.Money(4.00), snap.OpenAiWeek, "OpenAiWeek");

        // Anthropic: mese 4.10+1.90+0.50+0.10 = 6.60; settimana (>= 12/9) 1.90+0.50+0.10 = 2.50
        Check.Near(6.60, snap.AnthropicMonthValue, 1e-9, "AnthropicMonthValue");
        Check.Near(2.50, snap.AnthropicWeekValue, 1e-9, "AnthropicWeekValue");
        Check.Equal(Formats.Money(6.60), snap.AnthropicMonth, "AnthropicMonth");
        Check.Equal(Formats.Money(2.50), snap.AnthropicWeek, "AnthropicWeek");

        // Log locali
        Check.Near(300, snap.CodexTokensValue, 1e-9, "CodexTokensValue");
        Check.Equal(Formats.Tokens(300), snap.CodexTokens, "CodexTokens");
        Check.Near(250, snap.CodexWeekTokens, 1e-9, "CodexWeekTokens");
        Check.Near(1500, snap.ClaudeTokensValue, 1e-9, "ClaudeTokensValue");
        Check.Equal(Formats.Tokens(1500), snap.ClaudeTokens, "ClaudeTokens");

        var reqs = handler.Requests;
        Check.Equal(7, reqs.Count, "richieste totali (3 DeepSeek + 2 OpenAI + 2 Anthropic)");
        Check.That(reqs.All(r => r.Method == "GET"), "solo GET");
        Check.That(reqs.All(r => r.Url.StartsWith("https://", StringComparison.Ordinal)), "solo HTTPS");
        Check.That(reqs.All(r => r.Host is "api.deepseek.com" or "platform.deepseek.com" or "api.openai.com" or "api.anthropic.com"), "host non ammesso");

        // Nessun segreto in nessun campo stringa dello snapshot (Status, Deep, campi piatti).
        var allStrings = new List<string>();
        void CollectStrings(object? obj)
        {
            if (obj == null) return;
            if (obj is string s) { allStrings.Add(s); return; }
            foreach (var p in obj.GetType().GetProperties())
            {
                if (p.GetIndexParameters().Length > 0 || !p.CanRead) continue;
                object? v;
                try { v = p.GetValue(obj); } catch { continue; }
                if (v is string) allStrings.Add((string)v);
                else if (v is System.Collections.IEnumerable en && v is not string)
                {
                    foreach (var item in en)
                    {
                        if (item is string istr) allStrings.Add(istr);
                        else if (item is DeepSeekModel dm)
                        {
                            allStrings.Add(dm.Key); allStrings.Add(dm.Name);
                        }
                        else if (item is DeepSeekDay dd)
                        {
                            allStrings.Add(dd.Label);
                        }
                    }
                }
            }
        }
        CollectStrings(snap);
        CollectStrings(snap.Deep);
        string joined = string.Join("\n", allStrings);
        foreach (var secret in new[] { DsApiKey, DsUsageToken, OaKey, AnKey })
            Check.That(!joined.Contains(secret, StringComparison.Ordinal), "un segreto è comparso nello snapshot: " + secret[..Math.Min(6, secret.Length)] + "…");

        foreach (var r in reqs)
        {
            Check.Equal("HWWidgetNext/2.0", r.UserAgent, "User-Agent dichiarato su " + r.Url);
            Check.That(!r.UserAgent.Contains("Chrome", StringComparison.OrdinalIgnoreCase), "UA non deve impersonare Chrome");
            var headers = string.Join("\n", r.Headers.Values);
            switch (r.Host)
            {
                case "api.deepseek.com":
                    Check.Equal("Bearer " + DsApiKey, r.Header("Authorization"), "Authorization saldo DeepSeek");
                    Check.Equal("", r.Header("x-app-version"), "x-app-version sul saldo DeepSeek");
                    Check.That(!headers.Contains(DsUsageToken, StringComparison.Ordinal) && !headers.Contains(OaKey, StringComparison.Ordinal) && !headers.Contains(AnKey, StringComparison.Ordinal), "credenziale estranea verso api.deepseek.com");
                    break;
                case "platform.deepseek.com":
                    Check.Equal("Bearer " + DsUsageToken, r.Header("Authorization"), "Authorization piattaforma DeepSeek");
                    Check.Equal("1.0.0", r.Header("x-app-version"), "x-app-version piattaforma DeepSeek");
                    Check.That(!headers.Contains(DsApiKey, StringComparison.Ordinal) && !headers.Contains(OaKey, StringComparison.Ordinal) && !headers.Contains(AnKey, StringComparison.Ordinal), "credenziale estranea verso platform.deepseek.com");
                    break;
                case "api.openai.com":
                    Check.Equal("Bearer " + OaKey, r.Header("Authorization"), "Authorization OpenAI");
                    Check.Equal("", r.Header("x-api-key"), "x-api-key non deve andare a OpenAI");
                    Check.Equal("", r.Header("anthropic-version"), "anthropic-version non deve andare a OpenAI");
                    Check.Equal("", r.Header("x-app-version"), "x-app-version non deve andare a OpenAI");
                    Check.That(!headers.Contains(DsApiKey, StringComparison.Ordinal) && !headers.Contains(DsUsageToken, StringComparison.Ordinal) && !headers.Contains(AnKey, StringComparison.Ordinal), "credenziale estranea verso OpenAI");
                    break;
                case "api.anthropic.com":
                    Check.Equal(AnKey, r.Header("x-api-key"), "x-api-key Anthropic");
                    Check.Equal("2023-06-01", r.Header("anthropic-version"), "anthropic-version");
                    Check.Equal("", r.Header("Authorization"), "Authorization non deve andare ad Anthropic");
                    Check.Equal("", r.Header("x-app-version"), "x-app-version non deve andare ad Anthropic");
                    Check.That(!headers.Contains(DsApiKey, StringComparison.Ordinal) && !headers.Contains(DsUsageToken, StringComparison.Ordinal) && !headers.Contains(OaKey, StringComparison.Ordinal), "credenziale estranea verso Anthropic");
                    break;
            }
        }

        // Query OpenAI
        var oaReqs = reqs.Where(r => r.Host == "api.openai.com").OrderBy(r => r.QueryParams.GetValueOrDefault("page") ?? "", StringComparer.Ordinal).ToList();
        Check.Equal(2, oaReqs.Count, "richieste OpenAI");
        var oaFirst = oaReqs.Single(r => !r.QueryParams.ContainsKey("page"));
        Check.Equal(Unix(2026, 9, 1).ToString(CultureInfo.InvariantCulture), oaFirst.QueryParams.GetValueOrDefault("start_time"), "OpenAI start_time = inizio mese UTC");
        Check.Equal(Unix(2026, 9, 18, 12, 0, 0).ToString(CultureInfo.InvariantCulture), oaFirst.QueryParams.GetValueOrDefault("end_time"), "OpenAI end_time = adesso UTC");
        Check.Equal("1d", oaFirst.QueryParams.GetValueOrDefault("bucket_width"), "OpenAI bucket_width");
        Check.Equal("31", oaFirst.QueryParams.GetValueOrDefault("limit"), "OpenAI limit");
        var oaSecond = oaReqs.Single(r => r.QueryParams.GetValueOrDefault("page") == "oa-p2");
        Check.Equal("1d", oaSecond.QueryParams.GetValueOrDefault("bucket_width"), "OpenAI bucket_width pagina 2");
        Check.Equal("31", oaSecond.QueryParams.GetValueOrDefault("limit"), "OpenAI limit pagina 2");

        // Query Anthropic
        var anReqs = reqs.Where(r => r.Host == "api.anthropic.com").OrderBy(r => r.QueryParams.GetValueOrDefault("page") ?? "", StringComparer.Ordinal).ToList();
        Check.Equal(2, anReqs.Count, "richieste Anthropic");
        var anFirst = anReqs.Single(r => !r.QueryParams.ContainsKey("page"));
        Check.Equal("2026-09-01T00:00:00Z", anFirst.QueryParams.GetValueOrDefault("starting_at"), "Anthropic starting_at RFC3339 inizio mese UTC");
        Check.Equal("1d", anFirst.QueryParams.GetValueOrDefault("bucket_width"), "Anthropic bucket_width");
        Check.Equal("31", anFirst.QueryParams.GetValueOrDefault("limit"), "Anthropic limit");
        Check.That(!anFirst.QueryParams.ContainsKey("ending_at"), "Anthropic non deve inventare ending_at");
        var anSecond = anReqs.Single(r => r.QueryParams.GetValueOrDefault("page") == "an-p2");
        Check.Equal("2026-09-01T00:00:00Z", anSecond.QueryParams.GetValueOrDefault("starting_at"), "Anthropic starting_at pagina 2");
        Check.Equal("1d", anSecond.QueryParams.GetValueOrDefault("bucket_width"), "Anthropic bucket_width pagina 2");
        Check.Equal("31", anSecond.QueryParams.GetValueOrDefault("limit"), "Anthropic limit pagina 2");

        // Query DeepSeek
        foreach (var r in reqs.Where(r => r.Host == "platform.deepseek.com"))
        {
            Check.Equal("9", r.QueryParams.GetValueOrDefault("month"), "DeepSeek month");
            Check.Equal("2026", r.QueryParams.GetValueOrDefault("year"), "DeepSeek year");
        }
        Check.That(handler.Requests.Count == 7, "nessuna richiesta extra (redirect/retry)");

        // I segreti passati non vengono salvati né mutati.
        Check.That(!env.Store.Exists, "FetchAsync(secrets) non deve salvare su SecretStore");
        Check.Equal(DsApiKey, secrets.DeepSeekApiKey, "segreto mutato");
        return Task.CompletedTask;
    }

    private static Task AiServiceNoSecretsNoNetworkAndLogsOnly()
    {
        using var env = new TestEnv("fetch-nokey");
        var clock = new FixedClock { Utc = FixedUtc };
        SeedLocalLogs(env.Profile);
        var handler = new FakeHandler(_ => StatusResponse(HttpStatusCode.InternalServerError));
        using var service = env.Service(handler, clock);

        // Nessun segreto passato: zero richieste, Status vuoto (segretezza: niente hint non richiesti),
        // ma i log locali vengono comunque letti.
        var snap = service.FetchAsync(new AiSecrets()).GetAwaiter().GetResult();
        Check.Equal(0, handler.Count, "nessun segreto: zero chiamate di rete");
        Check.Equal("", snap.Status, "nessun segreto: Status vuoto");
        Check.That(snap.Deep != null, "Deep deve essere non nullo");
        Check.Equal("", snap.Deep!.Status, "nessun segreto: Deep.Status vuoto");
        Check.That(!snap.Deep!.UsageOk, "nessun segreto: UsageOk false");
        Check.Equal("", snap.DeepSeekBalance, "nessun segreto: saldo vuoto");
        Check.Equal("", snap.DeepSeekSpent, "nessun segreto: speso vuoto");
        Check.Equal(0, snap.DeepSeekValue, "nessun segreto: valore saldo 0");
        Check.Equal("", snap.OpenAiWeek, "nessun segreto: OpenAI week vuota");
        Check.Equal("", snap.OpenAiMonth, "nessun segreto: OpenAI month vuota");
        Check.Equal("", snap.AnthropicWeek, "nessun segreto: Anthropic week vuota");
        Check.Equal("", snap.AnthropicMonth, "nessun segreto: Anthropic month vuota");
        Check.Near(0, snap.OpenAiMonthValue, 0, "nessun segreto: OpenAI month value 0");
        Check.Near(0, snap.AnthropicMonthValue, 0, "nessun segreto: Anthropic month value 0");
        Check.Near(300, snap.CodexTokensValue, 1e-9, "nessun segreto: Codex scansionato comunque");
        Check.Equal(Formats.Tokens(300), snap.CodexTokens, "nessun segreto: CodexTokens");
        Check.Near(250, snap.CodexWeekTokens, 1e-9, "nessun segreto: CodexWeekTokens");
        Check.Near(1500, snap.ClaudeTokensValue, 1e-9, "nessun segreto: Claude scansionato comunque");
        Check.Equal(Formats.Tokens(1500), snap.ClaudeTokens, "nessun segreto: ClaudeTokens");

        // Stesso risultato leggendo da SecretStore vuoto (nessun file).
        var loaded = service.FetchAsync().GetAwaiter().GetResult();
        Check.Equal(0, handler.Count, "store vuoto: zero chiamate di rete");
        Check.Equal("", loaded.Status, "store vuoto: Status vuoto");
        Check.Near(300, loaded.CodexTokensValue, 1e-9, "store vuoto: token Codex");
        Check.Near(1500, loaded.ClaudeTokensValue, 1e-9, "store vuoto: token Claude");

        // Solo chiavi OpenAI+Anthropic (nessun segreto DeepSeek): DeepSeek non viene chiamato né
        // segnalato; OpenAI senza dati → stringa vuota; Anthropic con importo 0 → "0,00 $".
        var handler2 = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.openai.com") return JsonResponse(Page("", hasMore: false));
            if (uri.Host == "api.anthropic.com") return JsonResponse(Page(AnBucket("2026-09-18T00:00:00Z", AnAmount("\"0.00\"")), hasMore: false));
            return StatusResponse(HttpStatusCode.InternalServerError);
        });
        using var service2 = env.Service(handler2, clock);
        var partial = service2.FetchAsync(new AiSecrets { OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey }).GetAwaiter().GetResult();
        Check.Equal("", partial.Status, "solo OpenAI/Anthropic: Status vuoto atteso");
        Check.Equal("", partial.Deep.Status, "nessun segreto DeepSeek: Deep.Status non deve lamentarsi");
        Check.That(handler2.Requests.All(r => r.Host is "api.openai.com" or "api.anthropic.com"), "nessuna chiamata DeepSeek senza segreti DeepSeek");
        Check.Equal(2, handler2.Count, "una richiesta OpenAI + una Anthropic");
        Check.Equal("", partial.OpenAiMonth, "OpenAI senza dati: stringa vuota");
        Check.Equal("", partial.OpenAiWeek, "OpenAI senza dati: week vuota");
        Check.Near(0, partial.OpenAiMonthValue, 0, "OpenAI senza dati: valore 0");
        Check.Equal(Formats.Money(0), partial.AnthropicMonth, "Anthropic con importo 0.00: deve essere formattato, non vuoto");
        Check.Equal(Formats.Money(0), partial.AnthropicWeek, "Anthropic week con importo 0.00");
        Check.Near(0, partial.AnthropicMonthValue, 0, "Anthropic zero: valore 0");
        Check.That(partial.AnthropicMonth.Length > 0, "Anthropic zero non deve essere n/d");
        Check.Near(300, partial.CodexTokensValue, 1e-9, "solo provider: log Codex comunque letti");
        Check.Near(1500, partial.ClaudeTokensValue, 1e-9, "solo provider: log Claude comunque letti");

        return Task.CompletedTask;
    }

    private static Task AiServiceFetchFromSecretStoreAndCorruptFile()
    {
        using var env = new TestEnv("fetch-store");
        var clock = new FixedClock { Utc = FixedUtc };
        SeedLocalLogs(env.Profile);
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.deepseek.com") return JsonResponse(DsBalanceUsd);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        env.Store.Save(new AiSecrets { DeepSeekApiKey = DsApiKey });
        using var service = env.Service(handler, clock);

        var snap = service.FetchAsync().GetAwaiter().GetResult();
        Check.Equal(1, handler.Count, "FetchAsync() legge i segreti dallo store e chiama il saldo");
        Check.Equal("Bearer " + DsApiKey, handler.Requests[0].Header("Authorization"), "API key dallo store non usata");
        Check.That(snap.Status.Contains("serve il token di utilizzo", StringComparison.OrdinalIgnoreCase), "solo API key dallo store: hint token atteso: " + snap.Status);
        Check.Equal(Formats.CurrencyMoney(12.34, "USD"), snap.DeepSeekBalance, "saldo dallo store");
        Check.That(!snap.Status.Contains(DsApiKey, StringComparison.Ordinal), "segreto in Status");
        Check.Near(300, snap.CodexTokensValue, 1e-9, "token Codex con store");

        // File dei segreti corrotto: nessuna chiamata, Status descrittivo senza contenuto grezzo,
        // scansione log comunque eseguita.
        handler.Reset();
        string corrupt = "SEGRETO_FILE_CORROTTO_" + new string('Z', 32);
        File.WriteAllText(env.Store.PathOnDisk, corrupt);
        var broken = service.FetchAsync().GetAwaiter().GetResult();
        Check.Equal(0, handler.Count, "segreti corrotti: nessuna chiamata di rete");
        Check.That(broken.Status.Length > 0, "segreti corrotti: Status deve spiegare il problema");
        Check.That(!broken.Status.Contains(corrupt, StringComparison.Ordinal), "segreti corrotti: contenuto del file in Status");
        Check.Equal("", broken.DeepSeekBalance, "segreti corrotti: saldo vuoto");
        Check.Equal("", broken.Deep.Status, "segreti corrotti: Deep.Status vuoto");
        Check.Near(300, broken.CodexTokensValue, 1e-9, "segreti corrotti: log Codex comunque letti");
        Check.Near(1500, broken.ClaudeTokensValue, 1e-9, "segreti corrotti: log Claude comunque letti");

        return Task.CompletedTask;
    }

    // =====================================================================================
    // 6. OpenAI / Anthropic: confini settimana/mese, zeri, paginazione, errori
    // =====================================================================================

    private static Task AiServiceCostWeekBoundariesAndMonthUtc()
    {
        using var env = new TestEnv("cost-boundaries");
        var clock = new FixedClock { Utc = FixedUtc }; // 18/9/2026 12:00 UTC; oggi = 18/9, settimana = 12..18
        var oaBody = Page(string.Join(",",
                OaBucket(Unix(2026, 9, 1), OaAmount("1.00")),
                OaBucket(Unix(2026, 9, 11), OaAmount("2.00")),
                OaBucket(Unix(2026, 9, 12), OaAmount("0.50")),
                OaBucket(Unix(2026, 9, 17), OaAmount("0.25")),
                OaBucket(Unix(2026, 9, 18), OaAmount("0.75"), OaAmount("-5"), OaAmount("\"NaN\""), OaAmount("\"abc\""), "{\"amount\":{}}", OaAmount("3.00")),
                OaBucket(Unix(2026, 9, 19), OaAmount("100.00")),
                OaBucket(Unix(2026, 8, 31), OaAmount("50.00")),
                OaBucket(Unix(2026, 9, 16)),
                "{\"start_time\":\"boh\",\"results\":[{\"amount\":{\"value\":9.99}}]}"
            ), hasMore: false);
        var anBody = Page(string.Join(",",
                AnBucket("2026-09-01T00:00:00Z", AnAmount("\"4.10\"")),
                AnBucket("2026-09-11T00:00:00Z", AnAmount("\"2.00\"")),
                AnBucket("2026-09-12T00:00:00+00:00", AnAmount("\"0.50\"")),
                AnBucket("2026-09-17T00:00:00Z", AnAmount("1.00")),
                AnBucket("2026-09-18T00:00:00Z", AnAmount("\"0.25\""), AnAmount("\"NaN\""), AnAmount("\"-3.00\""), "{\"amount\":{\"value\":0.75}}", "{\"amount\":\"abc\"}"),
                AnBucket("2026-09-19T00:00:00Z", AnAmount("\"50.00\"")),
                AnBucket("non-una-data", AnAmount("\"9.99\"")),
                AnBucket("2026-09-16T00:00:00Z")
            ), hasMore: false);
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.openai.com") return JsonResponse(oaBody);
            if (uri.Host == "api.anthropic.com") return JsonResponse(anBody);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);
        var snap = service.FetchAsync(new AiSecrets { OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey }).GetAwaiter().GetResult();

        Check.Equal("", snap.Status, "confini: nessun problema atteso: " + snap.Status);
        // OpenAI: mese 1.00+2.00+0.50+0.25+0.75+3.00 = 7.50; settimana (>=12/9) 0.50+0.25+0.75+3.00 = 4.50
        Check.Near(7.50, snap.OpenAiMonthValue, 1e-9, "OpenAI mese (scarta negativi/NaN/date fuori range)");
        Check.Near(4.50, snap.OpenAiWeekValue, 1e-9, "OpenAI settimana (data >= oggi-6)");
        Check.Equal(Formats.Money(7.50), snap.OpenAiMonth, "OpenAI mese formattato");
        Check.Equal(Formats.Money(4.50), snap.OpenAiWeek, "OpenAI settimana formattata");
        // Anthropic: mese 4.10+2.00+0.50+1.00+0.25+0.75 = 8.60; settimana (>=12/9) 0.50+1.00+0.25+0.75 = 2.50
        Check.Near(8.60, snap.AnthropicMonthValue, 1e-9, "Anthropic mese");
        Check.Near(2.50, snap.AnthropicWeekValue, 1e-9, "Anthropic settimana");
        Check.Equal(Formats.Money(8.60), snap.AnthropicMonth, "Anthropic mese formattato");
        Check.Equal(Formats.Money(2.50), snap.AnthropicWeek, "Anthropic settimana formattata");
        Check.Equal(2, handler.Count, "una richiesta per provider");
        Check.Equal(0, snap.Deep.Available ? 1 : 0, "DeepSeek non configurato: Available false");
        Check.Equal("", snap.Deep.Status, "DeepSeek non configurato: nessun problema");
        return Task.CompletedTask;
    }

    private static Task AiServiceCostZeroAndNoData()
    {
        using var env = new TestEnv("cost-zero");
        var clock = new FixedClock { Utc = FixedUtc };
        var oaMode = "zero";
        var anMode = "zero";
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.openai.com")
                return JsonResponse(oaMode == "zero"
                    ? Page(OaBucket(Unix(2026, 9, 18), OaAmount("0")), hasMore: false)
                    : Page("", hasMore: false));
            if (uri.Host == "api.anthropic.com")
                return JsonResponse(anMode == "zero"
                    ? Page(AnBucket("2026-09-18T00:00:00Z", AnAmount("\"0.00\"")), hasMore: false)
                    : Page("", hasMore: false));
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);

        var zero = service.FetchAsync(new AiSecrets { OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey }).GetAwaiter().GetResult();
        Check.Equal("", zero.Status, "importi zero: nessun problema");
        Check.Equal(Formats.Money(0), zero.OpenAiMonth, "OpenAI 0.00 formattato (dato presente)");
        Check.Equal(Formats.Money(0), zero.OpenAiWeek, "OpenAI week 0.00 formattato");
        Check.Equal(Formats.Money(0), zero.AnthropicMonth, "Anthropic 0.00 formattato");
        Check.Equal(Formats.Money(0), zero.AnthropicWeek, "Anthropic week 0.00 formattato");
        Check.That(zero.OpenAiMonth.Length > 0 && zero.AnthropicMonth.Length > 0, "zero non deve diventare n/d se il dato esiste");
        Check.Near(0, zero.OpenAiMonthValue, 0, "OpenAI zero value");
        Check.Near(0, zero.AnthropicMonthValue, 0, "Anthropic zero value");

        oaMode = "empty";
        anMode = "empty";
        var empty = service.FetchAsync(new AiSecrets { OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey }).GetAwaiter().GetResult();
        Check.Equal("", empty.Status, "data vuota: nessun problema");
        Check.Equal("", empty.OpenAiMonth, "OpenAI senza dati: stringa vuota");
        Check.Equal("", empty.OpenAiWeek, "OpenAI senza dati: week vuota");
        Check.Equal("", empty.AnthropicMonth, "Anthropic senza dati: stringa vuota");
        Check.Equal("", empty.AnthropicWeek, "Anthropic senza dati: week vuota");
        Check.Near(0, empty.OpenAiMonthValue, 0, "OpenAI senza dati: valore 0");
        Check.Near(0, empty.AnthropicWeekValue, 0, "Anthropic senza dati: valore 0");
        return Task.CompletedTask;
    }

    private static Task AiServiceCostPaginationAndTruncation()
    {
        using var env = new TestEnv("cost-paging");
        var clock = new FixedClock { Utc = FixedUtc };
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            string page = QueryValue(uri, "page");
            int idx = page.Length == 0 ? 0 : int.Parse(page[1..], CultureInfo.InvariantCulture);
            if (uri.Host == "api.openai.com")
            {
                // has_more sempre true: dopo 10 pagine il risultato è troncato
                string next = "p" + (idx + 1).ToString(CultureInfo.InvariantCulture);
                return JsonResponse(Page(OaBucket(Unix(2026, 9, 18), OaAmount("1.00")), hasMore: true, next: next));
            }
            if (uri.Host == "api.anthropic.com")
            {
                bool more = idx < 9; // pagine 0..9 = 10 pagine; l'ultima chiude
                string next = "a" + (idx + 1).ToString(CultureInfo.InvariantCulture);
                return JsonResponse(Page(AnBucket("2026-09-18T00:00:00Z", AnAmount("\"0.10\"")), hasMore: more, next: more ? next : null));
            }
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);
        var snap = service.FetchAsync(new AiSecrets { OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey }).GetAwaiter().GetResult();

        var oaReqs = handler.Requests.Where(r => r.Host == "api.openai.com").ToList();
        var anReqs = handler.Requests.Where(r => r.Host == "api.anthropic.com").ToList();
        Check.Equal(10, oaReqs.Count, "OpenAI: massimo 10 pagine");
        Check.Equal(10, anReqs.Count, "Anthropic: 10 pagine richieste se l'ultima chiude");
        Check.Equal("", oaReqs[0].QueryParams.GetValueOrDefault("page") ?? "", "OpenAI prima pagina senza cursore");
        Check.Equal("p1", oaReqs[1].QueryParams.GetValueOrDefault("page"), "OpenAI seconda pagina col cursore next_page");
        Check.Equal("p9", oaReqs[9].QueryParams.GetValueOrDefault("page"), "OpenAI decima pagina col cursore p9");
        Check.Equal("a1", anReqs[1].QueryParams.GetValueOrDefault("page"), "Anthropic seconda pagina col cursore");
        Check.Equal("a9", anReqs[9].QueryParams.GetValueOrDefault("page"), "Anthropic decima pagina col cursore a9");

        Check.Near(10.00, snap.OpenAiMonthValue, 1e-9, "OpenAI: somma delle 10 pagine lette");
        Check.Near(10.00, snap.OpenAiWeekValue, 1e-9, "OpenAI week: somma delle 10 pagine lette");
        Check.Equal(Formats.Money(10.00), snap.OpenAiMonth, "OpenAI mese troncato formattato");
        Check.That(snap.Status.Contains("OpenAI", StringComparison.Ordinal) && snap.Status.Contains("troncato", StringComparison.OrdinalIgnoreCase),
            "OpenAI troncato: Status deve segnalarlo: " + snap.Status);
        Check.That(snap.Status.Contains("10 pagine", StringComparison.OrdinalIgnoreCase), "OpenAI troncato: manca il limite di 10 pagine: " + snap.Status);

        Check.Near(1.00, snap.AnthropicMonthValue, 1e-9, "Anthropic: 10 pagine × 0.10, ultima con has_more=false");
        Check.Near(1.00, snap.AnthropicWeekValue, 1e-9, "Anthropic week");
        Check.That(!snap.Status.Contains("Anthropic", StringComparison.Ordinal), "Anthropic con 10 pagine chiuse non deve essere segnalato troncato: " + snap.Status);
        Check.That(snap.Status.StartsWith("OpenAI:", StringComparison.Ordinal), "solo OpenAI deve risultare troncato: " + snap.Status);

        // has_more=true ma next_page mancante: dati letti mostrati, Status "troncato".
        var handler2 = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.openai.com") return JsonResponse("{\"object\":\"page\",\"data\":[" + OaBucket(Unix(2026, 9, 18), OaAmount("3.00")) + "],\"has_more\":true}");
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service2 = env.Service(handler2, clock);
        var snap2 = service2.FetchAsync(new AiSecrets { OpenAiAdminKey = OaKey }).GetAwaiter().GetResult();
        Check.Equal(1, handler2.Count, "cursore mancante: una sola richiesta");
        Check.Near(3.00, snap2.OpenAiMonthValue, 1e-9, "cursore mancante: i dati letti restano visibili");
        Check.That(snap2.Status.Contains("troncato", StringComparison.OrdinalIgnoreCase) && snap2.Status.Contains("cursore", StringComparison.OrdinalIgnoreCase),
            "cursore mancante: Status inatteso: " + snap2.Status);
        return Task.CompletedTask;
    }

    private static async Task AiServiceCostProviderErrors()
    {
        using var env = new TestEnv("cost-errors");
        var clock = new FixedClock { Utc = FixedUtc };
        string oaMode = "ok", anMode = "ok";
        const string sentinel = "SEGRETO_BODY_DA_NON_ESPORTARE";
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.openai.com")
            {
                switch (oaMode)
                {
                    case "401": return JsonResponse("{\"error\":{\"message\":\"Incorrect API key provided: " + OaKey + " " + sentinel + "\"}}", HttpStatusCode.Unauthorized);
                    case "302": return RedirectResponse("https://evil.example/openai");
                    case "badjson": return JsonResponse("{non-json " + sentinel);
                    case "limit": return new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent(4 * 1024 * 1024 + 4096) };
                    case "page1": return JsonResponse(Page(OaBucket(Unix(2026, 9, 18), OaAmount("1.00")), hasMore: true, next: "p1"));
                    case "page2fail": return QueryValue(uri, "page") == "p1" ? StatusResponse(HttpStatusCode.InternalServerError) : JsonResponse(Page(OaBucket(Unix(2026, 9, 18), OaAmount("1.00")), hasMore: true, next: "p1"));
                    default: return JsonResponse(Page(OaBucket(Unix(2026, 9, 18), OaAmount("1.00")), hasMore: false));
                }
            }
            if (uri.Host == "api.anthropic.com")
            {
                switch (anMode)
                {
                    case "302": return RedirectResponse("https://evil.example/anthropic");
                    case "429": return StatusResponse(HttpStatusCode.TooManyRequests);
                    default: return JsonResponse(Page(AnBucket("2026-09-18T00:00:00Z", AnAmount("\"2.00\"")), hasMore: false));
                }
            }
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);
        var secrets = new AiSecrets { OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey };

        async Task<AiSnapshot> Run(string oa, string an)
        {
            oaMode = oa;
            anMode = an;
            handler.Reset();
            return await service.FetchAsync(secrets);
        }

        // OpenAI 401: Anthropic continua a funzionare; nessun segreto/corpo in Status.
        var r401 = await Run("401", "ok");
        Check.Equal("", r401.OpenAiMonth, "OpenAI 401: stringa vuota");
        Check.Equal("", r401.OpenAiWeek, "OpenAI 401: week vuota");
        Check.Near(0, r401.OpenAiMonthValue, 0, "OpenAI 401: valore 0");
        Check.Near(2.00, r401.AnthropicMonthValue, 1e-9, "OpenAI 401: Anthropic deve comunque funzionare");
        Check.Equal(Formats.Money(2.00), r401.AnthropicMonth, "OpenAI 401: Anthropic formattato");
        Check.That(r401.Status.Contains("OpenAI", StringComparison.Ordinal) && r401.Status.Contains("non valida", StringComparison.OrdinalIgnoreCase),
            "OpenAI 401: Status inatteso: " + r401.Status);
        Check.That(!r401.Status.Contains(OaKey, StringComparison.Ordinal) && !r401.Status.Contains(sentinel, StringComparison.Ordinal), "OpenAI 401: chiave/corpo in Status");
        Check.Equal(1, handler.Requests.Count(r => r.Host == "api.openai.com"), "OpenAI 401: una sola richiesta, nessun retry");

        // OpenAI 302: non seguito, Anthropic ok.
        var r302 = await Run("302", "ok");
        Check.Equal(1, handler.Requests.Count(r => r.Host == "api.openai.com"), "OpenAI 302: redirect non seguito");
        Check.That(handler.Requests.All(r => !r.Url.Contains("evil.example", StringComparison.Ordinal)), "OpenAI 302: richiesta verso evil.example");
        Check.That(r302.Status.Contains("OpenAI", StringComparison.Ordinal) && r302.Status.Contains("redirect non consentito", StringComparison.OrdinalIgnoreCase),
            "OpenAI 302: Status inatteso: " + r302.Status);
        Check.Equal("", r302.OpenAiMonth, "OpenAI 302: vuoto");
        Check.Near(2.00, r302.AnthropicMonthValue, 1e-9, "OpenAI 302: Anthropic ok");

        // Anthropic 302: non seguito, OpenAI ok.
        var an302 = await Run("ok", "302");
        Check.Equal(1, handler.Requests.Count(r => r.Host == "api.anthropic.com"), "Anthropic 302: redirect non seguito");
        Check.That(handler.Requests.All(r => !r.Url.Contains("evil.example", StringComparison.Ordinal)), "Anthropic 302: richiesta verso evil.example");
        Check.That(an302.Status.Contains("Anthropic", StringComparison.Ordinal) && an302.Status.Contains("redirect non consentito", StringComparison.OrdinalIgnoreCase),
            "Anthropic 302: Status inatteso: " + an302.Status);
        Check.Equal("", an302.AnthropicMonth, "Anthropic 302: vuoto");
        Check.Near(1.00, an302.OpenAiMonthValue, 1e-9, "Anthropic 302: OpenAI ok");

        // Anthropic 429
        var an429 = await Run("ok", "429");
        Check.That(an429.Status.Contains("Anthropic", StringComparison.Ordinal) && an429.Status.Contains("troppe richieste", StringComparison.OrdinalIgnoreCase),
            "Anthropic 429: Status inatteso: " + an429.Status);
        Check.Equal("", an429.AnthropicMonth, "Anthropic 429: vuoto");

        // JSON non valido
        var badJson = await Run("badjson", "ok");
        Check.Equal("", badJson.OpenAiMonth, "OpenAI JSON invalido: vuoto");
        Check.That(badJson.Status.Contains("OpenAI", StringComparison.Ordinal) && badJson.Status.Contains("JSON", StringComparison.OrdinalIgnoreCase),
            "OpenAI JSON invalido: Status inatteso: " + badJson.Status);
        Check.That(!badJson.Status.Contains(sentinel, StringComparison.Ordinal), "OpenAI JSON invalido: corpo in Status");
        Check.Near(2.00, badJson.AnthropicMonthValue, 1e-9, "OpenAI JSON invalido: Anthropic ok");

        // Risposta oltre 4 MB
        var limit = await Run("limit", "ok");
        Check.Equal("", limit.OpenAiMonth, "OpenAI oltre limite: vuoto");
        Check.That(limit.Status.Contains("OpenAI", StringComparison.Ordinal) && limit.Status.Contains("4 MB", StringComparison.OrdinalIgnoreCase),
            "OpenAI oltre limite: Status inatteso: " + limit.Status);
        Check.Near(2.00, limit.AnthropicMonthValue, 1e-9, "OpenAI oltre limite: Anthropic ok");

        // Pagina 1 ok, pagina 2 HTTP 500: si mostrano i dati parziali con errore nello Status.
        var partial = await Run("page2fail", "ok");
        Check.Equal(2, handler.Requests.Count(r => r.Host == "api.openai.com"), "pagina 2 fallita: due richieste OpenAI");
        Check.Near(1.00, partial.OpenAiMonthValue, 1e-9, "pagina 2 fallita: dato parziale mostrato");
        Check.That(partial.Status.Contains("OpenAI", StringComparison.Ordinal) && partial.Status.Contains("HTTP 500", StringComparison.Ordinal),
            "pagina 2 fallita: Status inatteso: " + partial.Status);
        Check.That(!partial.Status.Contains(sentinel, StringComparison.Ordinal), "pagina 2 fallita: corpo in Status");
        Check.Near(2.00, partial.AnthropicMonthValue, 1e-9, "pagina 2 fallita: Anthropic ok");
    }

    private static Task AiServiceLocalMonthVsUtcMonth()
    {
        using var env = new TestEnv("cost-month");
        // 30/9/2026 23:30 UTC = 1/10/2026 01:30 in UTC+2: DeepSeek usa il mese/il giorno LOCALI,
        // OpenAI e Anthropic il mese UTC (settembre).
        var plus2 = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test +2", "Test +2");
        var clock = new FixedClock { Utc = new DateTimeOffset(2026, 9, 30, 23, 30, 0, TimeSpan.Zero), Zone = plus2 };
        const string dsAmountOct = """
            {"code":0,"data":{"biz_data":{
             "total":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"10"}]}],
             "days":[{"date":"2026-10-01","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"10"}]}]}]}}}
            """;
        const string dsCostOct = """
            {"code":0,"data":{"biz_data":[{"currency":"CNY",
             "total":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"0.40"}]}],
             "days":[{"date":"2026-10-01","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"0.40"}]}]}]}]}}
            """;
        var oaBody = Page(string.Join(",",
            OaBucket(Unix(2026, 9, 30), OaAmount("1.00")),
            OaBucket(Unix(2026, 9, 24), OaAmount("0.50")),
            OaBucket(Unix(2026, 9, 23), OaAmount("0.25"))), hasMore: false);
        var anBody = Page(string.Join(",",
            AnBucket("2026-09-30T00:00:00Z", AnAmount("\"2.00\"")),
            AnBucket("2026-09-24T00:00:00Z", AnAmount("\"1.00\"")),
            AnBucket("2026-09-23T00:00:00Z", AnAmount("\"0.50\""))), hasMore: false);
        var handler = new FakeHandler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.deepseek.com" && uri.AbsolutePath == "/user/balance") return JsonResponse(DsBalanceCny);
            if (uri.Host == "platform.deepseek.com" && uri.AbsolutePath == "/api/v0/usage/amount") return JsonResponse(dsAmountOct);
            if (uri.Host == "platform.deepseek.com" && uri.AbsolutePath == "/api/v0/usage/cost") return JsonResponse(dsCostOct);
            if (uri.Host == "api.openai.com") return JsonResponse(oaBody);
            if (uri.Host == "api.anthropic.com") return JsonResponse(anBody);
            return StatusResponse(HttpStatusCode.NotFound);
        });
        using var service = env.Service(handler, clock);
        var snap = service.FetchAsync(new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = DsUsageToken, OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey }).GetAwaiter().GetResult();

        Check.Equal("", snap.Status, "confine mese: nessun problema: " + snap.Status);
        Check.Equal(new DateTime(2026, 9, 30, 23, 30, 0, DateTimeKind.Utc), snap.FetchedUtc, "FetchedUtc = adesso UTC");
        Check.Equal(new DateTime(2026, 9, 30, 23, 30, 0, DateTimeKind.Utc), snap.Deep.FetchedUtc, "Deep.FetchedUtc = adesso UTC");

        // DeepSeek: mese locale ottobre, oggi locale 1/10
        foreach (var r in handler.Requests.Where(r => r.Host == "platform.deepseek.com"))
        {
            Check.Equal("10", r.QueryParams.GetValueOrDefault("month"), "DeepSeek: mese locale (ottobre), non UTC");
            Check.Equal("2026", r.QueryParams.GetValueOrDefault("year"), "DeepSeek: anno locale");
        }
        Check.Equal("1/10", snap.Deep.Days[0].Label, "DeepSeek: etichetta giorno locale 1/10");
        Check.Near(0.40, snap.Deep.TodayValue, 1e-9, "DeepSeek: TodayValue con giorno locale 1/10");
        Check.Equal(Formats.CurrencyMoney(0.40, "CNY"), snap.Deep.TodayCost, "DeepSeek: TodayCost con giorno locale 1/10");
        Check.Equal(Formats.CurrencyMoney(0.40, "CNY"), snap.Deep.MonthCost, "DeepSeek: MonthCost");
        Check.That(snap.Deep.UsageOk, "DeepSeek uso valido anche a cavallo di mese");

        // OpenAI: mese UTC settembre, end_time = adesso UTC; oggi UTC = 30/9, settimana UTC = 24..30
        var oaReq = handler.Requests.Single(r => r.Host == "api.openai.com");
        Check.Equal(Unix(2026, 9, 1).ToString(CultureInfo.InvariantCulture), oaReq.QueryParams.GetValueOrDefault("start_time"), "OpenAI: inizio mese UTC settembre");
        Check.Equal(Unix(2026, 9, 30, 23, 30, 0).ToString(CultureInfo.InvariantCulture), oaReq.QueryParams.GetValueOrDefault("end_time"), "OpenAI: end_time adesso UTC");
        Check.Near(1.75, snap.OpenAiMonthValue, 1e-9, "OpenAI: mese UTC (1.00+0.50+0.25)");
        Check.Near(1.50, snap.OpenAiWeekValue, 1e-9, "OpenAI: settimana UTC 24..30 (0.50+1.00)");
        Check.Equal(Formats.Money(1.75), snap.OpenAiMonth, "OpenAI month formattato");
        Check.Equal(Formats.Money(1.50), snap.OpenAiWeek, "OpenAI week formattata");

        // Anthropic: starting_at 1/9 UTC, oggi UTC 30/9, settimana 24..30
        var anReq = handler.Requests.Single(r => r.Host == "api.anthropic.com");
        Check.Equal("2026-09-01T00:00:00Z", anReq.QueryParams.GetValueOrDefault("starting_at"), "Anthropic: inizio mese UTC settembre");
        Check.Near(3.50, snap.AnthropicMonthValue, 1e-9, "Anthropic: mese UTC");
        Check.Near(3.00, snap.AnthropicWeekValue, 1e-9, "Anthropic: settimana UTC 24..30");
        Check.Equal(Formats.Money(3.50), snap.AnthropicMonth, "Anthropic month formattato");
        Check.Equal(Formats.Money(3.00), snap.AnthropicWeek, "Anthropic week formattata");

        return Task.CompletedTask;
    }

    // =====================================================================================
    // 7. Cancellazione, Dispose, budget
    // =====================================================================================

    private static async Task AiServiceCancellationAndDispose()
    {
        using var env = new TestEnv("cancel-dispose");
        var clock = new FixedClock { Utc = FixedUtc };
        SeedLocalLogs(env.Profile);
        var handler = new FakeHandler(async (req, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return JsonResponse(DsBalanceUsd);
        });
        var service = env.Service(handler, clock);
        try
        {
            // Token già annullato: snapshot con Status "annullato", nessuna richiesta, nessuna eccezione.
            using (var pre = new CancellationTokenSource())
            {
                pre.Cancel();
                var snap = await service.FetchAsync(new AiSecrets { DeepSeekApiKey = DsApiKey }, pre.Token);
                Check.That(snap.Status.Contains("annullato", StringComparison.OrdinalIgnoreCase), "fetch pre-annullato: Status inatteso: " + snap.Status);
                Check.Equal(0, handler.Count, "fetch pre-annullato: nessuna richiesta");
                Check.That(snap.Deep != null && !snap.Deep.UsageOk, "fetch pre-annullato: Deep deve essere vuoto e non valido");
                Check.Equal("", snap.DeepSeekBalance, "fetch pre-annullato: nessun saldo");
            }

            // Annullamento durante la richiesta: ritorna presto con snapshot parziale e Status "annullato".
            handler.Reset();
            using (var cts = new CancellationTokenSource())
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var task = service.FetchAsync(new AiSecrets { DeepSeekApiKey = DsApiKey }, cts.Token);
                await Task.Delay(40);
                cts.Cancel();
                var snap = await task;
                sw.Stop();
                Check.That(snap.Status.Contains("annullato", StringComparison.OrdinalIgnoreCase), "fetch annullato: Status inatteso: " + snap.Status);
                Check.That(sw.Elapsed < TimeSpan.FromSeconds(5), $"fetch annullato troppo lento: {sw.Elapsed.TotalSeconds:0.0}s");
                Check.That(!snap.Status.Contains(DsApiKey, StringComparison.Ordinal), "fetch annullato: segreto in Status");
                Check.That(snap.Deep != null && !snap.Deep.UsageOk, "fetch annullato: Deep non valido");
            }
        }
        finally
        {
            // Dispose idempotente; l'handler passato dai test NON viene disposato (disposeHandler: false).
            service.Dispose();
            service.Dispose();
            Check.That(!handler.Disposed, "Dispose non deve disporre l'handler iniettato dai test");
            Check.Throws<ObjectDisposedException>(() => service.FetchAsync(new AiSecrets()).GetAwaiter().GetResult(), "FetchAsync dopo Dispose");
            Check.Throws<ObjectDisposedException>(() => service.VerifyDeepSeekAsync("", "").GetAwaiter().GetResult(), "VerifyDeepSeekAsync dopo Dispose");
            Check.Throws<ObjectDisposedException>(() => service.FetchDeepSeekAsync(new AiSecrets()).GetAwaiter().GetResult(), "FetchDeepSeekAsync dopo Dispose");
        }
    }

    private static async Task AiServiceHandlerThrows_NeverThrows()
    {
        using var env = new TestEnv("handler-throws");
        var clock = new FixedClock { Utc = FixedUtc };
        var handler = new FakeHandler(async (req, ct) =>
        {
            await Task.Yield();
            throw new InvalidOperationException("BOOM " + DsUsageToken + " " + OaKey + " SEGRETO_BODY");
        });
        using var service = env.Service(handler, clock);
        var secrets = new AiSecrets { DeepSeekApiKey = DsApiKey, DeepSeekUsageToken = DsUsageToken, OpenAiAdminKey = OaKey, AnthropicAdminKey = AnKey };

        // Un'eccezione imprevista dell'handler non deve mai uscire da FetchAsync.
        var snap = await service.FetchAsync(secrets);
        Check.That(snap != null, "FetchAsync con handler che lancia deve restituire uno snapshot");
        Check.That(snap!.Status.Contains("DeepSeek", StringComparison.Ordinal), "handler che lancia: problema DeepSeek mancante: " + snap.Status);
        Check.That(snap.Status.Contains("OpenAI", StringComparison.Ordinal), "handler che lancia: problema OpenAI mancante: " + snap.Status);
        Check.That(snap.Status.Contains("Anthropic", StringComparison.Ordinal), "handler che lancia: problema Anthropic mancante: " + snap.Status);
        Check.That(!snap.Status.Contains(DsUsageToken, StringComparison.Ordinal) && !snap.Status.Contains(DsApiKey, StringComparison.Ordinal) &&
                   !snap.Status.Contains(OaKey, StringComparison.Ordinal) && !snap.Status.Contains(AnKey, StringComparison.Ordinal) &&
                   !snap.Status.Contains("SEGRETO_BODY", StringComparison.Ordinal) && !snap.Status.Contains("BOOM", StringComparison.Ordinal),
            "handler che lancia: messaggio dell'eccezione o segreti riflessi in Status");
        Check.Equal("", snap.DeepSeekBalance, "handler che lancia: saldo vuoto");
        Check.Equal("", snap.OpenAiMonth, "handler che lancia: OpenAI vuoto");
        Check.Equal("", snap.AnthropicMonth, "handler che lancia: Anthropic vuoto");

        // Nemmeno VerifyDeepSeekAsync e FetchDeepSeekAsync devono lanciare.
        var ver = await service.VerifyDeepSeekAsync(DsApiKey, DsUsageToken);
        Check.That(!ver.Ok, "Verify con handler che lancia non deve riuscire");
        Check.That(ver.Message.Length > 0, "Verify con handler che lancia senza messaggio");
        Check.That(!ver.Message.Contains(DsUsageToken, StringComparison.Ordinal) && !ver.Message.Contains("BOOM", StringComparison.Ordinal), "Verify: token o dettaglio eccezione nel messaggio");
        var deep = await service.FetchDeepSeekAsync(secrets);
        Check.That(!deep.UsageOk, "FetchDeepSeekAsync con handler che lancia: UsageOk true");
        Check.That(deep.Status.Length > 0, "FetchDeepSeekAsync con handler che lancia senza Status");
        Check.That(!deep.Status.Contains(DsApiKey, StringComparison.Ordinal) && !deep.Status.Contains(DsUsageToken, StringComparison.Ordinal), "FetchDeepSeekAsync: segreto in Status");
    }

    private static Task AiServiceBudgetNotHere()
    {
        // Il budget vive in WidgetConfig (AiBudgets); i modelli/servizi AI non devono contenerlo.
        foreach (var t in new[] { typeof(AiSnapshot), typeof(DeepSeekUsage), typeof(DeepSeekVerification), typeof(AiService) })
        {
            Check.That(!t.GetProperties().Any(p => p.Name.Contains("Budget", StringComparison.OrdinalIgnoreCase)), "campo budget in " + t.Name);
            Check.That(!t.GetMethods().Any(m => m.Name.Contains("Budget", StringComparison.OrdinalIgnoreCase)), "metodo budget in " + t.Name);
        }
        Check.That(typeof(WidgetConfig).GetProperty("AiBudgets") != null, "il budget deve restare in WidgetConfig (shell)");
        Check.That(!typeof(DeepSeekUsage).GetProperties().Any(p => p.Name.Contains("Week", StringComparison.OrdinalIgnoreCase)), "DeepSeekUsage non ha settimana (solo mese/giorni)");
        return Task.CompletedTask;
    }

    // =====================================================================================
    // 8. LocalCliTokenScanner
    // =====================================================================================

    private static Task LocalCliScanner_CodexAndClaudeFixtures()
    {
        string root = NewTempDir("scanner");
        try
        {
            string home = Path.Combine(root, "home");
            string codexA = Path.Combine(home, ".codex", "sessions", "2026", "09", "18", "rollout-a.jsonl");
            WriteFile(codexA,
                CodexTokenLine(100) + "\n" +
                "not json\n" +
                CodexTokenLine(250) + "\n" +
                "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null}}\n" +
                "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"content\":\"token_count\"}}\n");
            SetAgeDays(codexA, 1);
            string codexB = Path.Combine(home, ".codex", "sessions", "2026", "09", "10", "rollout-b.jsonl");
            WriteFile(codexB, CodexTokenLine(40) + "\n" + CodexTokenLine(75) + "\n");
            SetAgeDays(codexB, 10);
            string codexC = Path.Combine(home, ".codex", "sessions", "2026", "09", "12", "nested", "rollout-c.jsonl");
            WriteFile(codexC, CodexTokenLine(25) + "\n");
            SetAgeDays(codexC, 6);
            string codexIgnored = Path.Combine(home, ".codex", "sessions", "ignored.json");
            WriteFile(codexIgnored, CodexTokenLine(999) + "\n");
            SetAgeDays(codexIgnored, 1);
            string codexNoExt = Path.Combine(home, ".codex", "sessions", "rollout.txt");
            WriteFile(codexNoExt, CodexTokenLine(888) + "\n");

            string claudeA = Path.Combine(home, ".claude", "projects", "p1", "session-a.jsonl");
            WriteFile(claudeA,
                ClaudeAssistantLine(100, 20, 5, 200) + "\n" +
                ClaudeUserLine(9999) + "\n" +
                ClaudeAssistantLine(50, 10, includeRole: false) + "\n" +
                "riga non json\n" +
                "{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"usage\":{\"input_tokens\":\"bad\",\"output_tokens\":5}}}\n" +
                "{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"usage\":{\"input_tokens\":-100,\"output_tokens\":0}}}\n");
            SetAgeDays(claudeA, 2);
            string claudeB = Path.Combine(home, ".claude", "projects", "p2", "session-b.jsonl");
            WriteFile(claudeB, ClaudeAssistantLine(1000, 100, 0, 0) + "\n");
            SetAgeDays(claudeB, 29);
            string claudeOld = Path.Combine(home, ".claude", "projects", "p2", "old.jsonl");
            WriteFile(claudeOld, ClaudeAssistantLine(7777, 0, 0, 0) + "\n");
            SetAgeDays(claudeOld, 40);
            string claudeIgnored = Path.Combine(home, ".claude", "projects", "p2", "note.txt");
            WriteFile(claudeIgnored, ClaudeAssistantLine(5555, 0, 0, 0) + "\n");
            SetAgeDays(claudeIgnored, 1);

            var scanner = new LocalCliTokenScanner(home);
            Check.Equal(3000, scanner.Limits.MaxFiles, "limite predefinito file");
            Check.Equal(2 * 1024 * 1024, scanner.Limits.MaxBytesPerFile, "limite predefinito byte per file");
            Check.Equal(6, scanner.Limits.MaxDepth, "limite predefinito profondità");
            Check.Equal(30, scanner.Limits.ClaudeMaxAgeDays, "limite predefinito età Claude");
            Check.Equal(7, scanner.Limits.CodexWeekDays, "limite predefinito settimana Codex");

            var (codexTotal, codexWeek, claudeTotal) = scanner.Scan();
            // Codex: 250 (a, recente) + 75 (b, vecchio: totale sì, settimana no) + 25 (c, 6 giorni: settimana sì) = 350 / 275
            Check.Near(350, codexTotal, 1e-9, "CodexTotal");
            Check.Near(275, codexWeek, 1e-9, "CodexWeek (LastWriteTimeUtc >= now-7g)");
            // Claude: 325 + 60 + 5 = 390 (a) + 1100 (b, 29 giorni) = 1490; old.jsonl (40g) e note.txt esclusi
            Check.Near(1490, claudeTotal, 1e-9, "ClaudeTotal (solo assistant, ultimi 30 giorni, solo .jsonl)");
            Check.Equal(5, scanner.CachedEntries, "cache: 3 file Codex + 2 file Claude");

            // Seconda scansione senza modifiche: stessi valori (cache), cache stabile.
            var again = scanner.Scan();
            Check.Near(350, again.CodexTotal, 1e-9, "seconda scansione CodexTotal");
            Check.Near(275, again.CodexWeek, 1e-9, "seconda scansione CodexWeek");
            Check.Near(1490, again.ClaudeTotal, 1e-9, "seconda scansione ClaudeTotal");
            Check.Equal(5, scanner.CachedEntries, "cache stabile dopo seconda scansione");

            // File Codex modificato (nuovo evento cumulativo): cache invalidata da lunghezza/mtime.
            File.AppendAllText(codexA, CodexTokenLine(400) + "\n");
            SetAgeDays(codexA, 1);
            var changed = scanner.Scan();
            Check.Near(350 - 250 + 400, changed.CodexTotal, 1e-9, "CodexTotal dopo modifica file a");
            Check.Near(275 - 250 + 400, changed.CodexWeek, 1e-9, "CodexWeek dopo modifica file a");

            // File Claude modificato: nuovo messaggio assistant.
            File.AppendAllText(claudeA, ClaudeAssistantLine(10, 0, 0, 0) + "\n");
            SetAgeDays(claudeA, 2);
            var changed2 = scanner.Scan();
            Check.Near(1490 + 10, changed2.ClaudeTotal, 1e-9, "ClaudeTotal dopo modifica file a");

            // Cancellazione: i totali diminuiscono e la cache viene potata.
            File.Delete(codexB);
            File.Delete(claudeB);
            var pruned = scanner.Scan();
            Check.Near(400 + 25, pruned.CodexTotal, 1e-9, "CodexTotal dopo cancellazione b");
            Check.Near(400 + 25, pruned.CodexWeek, 1e-9, "CodexWeek dopo cancellazione b");
            Check.Near(400, pruned.ClaudeTotal, 1e-9, "ClaudeTotal dopo cancellazione b");
            Check.Equal(3, scanner.CachedEntries, "cache potata dopo cancellazione (2 Codex + 1 Claude)");

            // File che diventa vecchio (>30 giorni per Claude): escluso e rimosso dalla cache.
            SetAgeDays(claudeA, 31);
            var aged = scanner.Scan();
            Check.Near(0, aged.ClaudeTotal, 1e-9, "ClaudeTotal con unico file oltre 30 giorni");
            Check.Equal(2, scanner.CachedEntries, "cache Claude potata per file vecchio");
        }
        finally
        {
            TryDeleteDir(root);
        }
        return Task.CompletedTask;
    }

    private static Task LocalCliScanner_LimitsDepthTailAndReparse()
    {
        // ---- profondità massima (2) e max file (2 per radice)
        string root = NewTempDir("scanner-depth");
        try
        {
            string home = Path.Combine(root, "home");
            WriteFile(Path.Combine(home, ".codex", "sessions", "f0.jsonl"), CodexTokenLine(1) + "\n");
            WriteFile(Path.Combine(home, ".codex", "sessions", "d1", "f1.jsonl"), CodexTokenLine(2) + "\n");
            WriteFile(Path.Combine(home, ".codex", "sessions", "d1", "d2", "f2.jsonl"), CodexTokenLine(4) + "\n");
            WriteFile(Path.Combine(home, ".codex", "sessions", "d1", "d2", "d3", "f3.jsonl"), CodexTokenLine(8) + "\n");
            WriteFile(Path.Combine(home, ".claude", "projects", "p", "c1.jsonl"), ClaudeAssistantLine(100, 0, 0, 0) + "\n");
            WriteFile(Path.Combine(home, ".claude", "projects", "p", "q", "r", "c3.jsonl"), ClaudeAssistantLine(900, 0, 0, 0) + "\n");
            var depthLimits = new LocalCliScanLimits { MaxFiles = 100, MaxDepth = 2, MaxBytesPerFile = 2 * 1024 * 1024 };
            var scanner = new LocalCliTokenScanner(home, depthLimits);
            var (ct, cw, cl) = scanner.Scan();
            Check.Near(1 + 2 + 4, ct, 1e-9, "Codex: inclusi file fino a profondità 2, escluso f3 (profondità 3)");
            Check.Near(1 + 2 + 4, cw, 1e-9, "CodexWeek: tutti recenti");
            Check.Near(100, cl, 1e-9, "Claude: inclusi a profondità 1, escluso a profondità 3");
        }
        finally
        {
            TryDeleteDir(root);
        }

        // ---- max file 2 per radice: privilegia i più recenti
        root = NewTempDir("scanner-cap");
        try
        {
            string home = Path.Combine(root, "home");
            string[] ages = { "4", "3", "2", "1" };
            int[] codexValues = { 10, 20, 30, 40 };
            int[] claudeValues = { 100, 200, 300, 400 };
            for (int i = 0; i < 4; i++)
            {
                string cf = Path.Combine(home, ".codex", "sessions", $"f{i}.jsonl");
                WriteFile(cf, CodexTokenLine(codexValues[i]) + "\n");
                SetAgeMinutes(cf, int.Parse(ages[i], CultureInfo.InvariantCulture));
                string clf = Path.Combine(home, ".claude", "projects", "p", $"c{i}.jsonl");
                WriteFile(clf, ClaudeAssistantLine(claudeValues[i], 0, 0, 0) + "\n");
                SetAgeMinutes(clf, int.Parse(ages[i], CultureInfo.InvariantCulture));
            }
            var scanner = new LocalCliTokenScanner(home, new LocalCliScanLimits { MaxFiles = 2 });
            var (ct, cw, cl) = scanner.Scan();
            Check.Near(40 + 30, ct, 1e-9, "MaxFiles=2: Codex deve prendere i due file più recenti (40+30)");
            Check.Near(40 + 30, cw, 1e-9, "MaxFiles=2: CodexWeek due più recenti");
            Check.Near(400 + 300, cl, 1e-9, "MaxFiles=2: Claude deve prendere i due file più recenti (400+300)");
            Check.Equal(4, scanner.CachedEntries, "MaxFiles=2: cache limitata a 4 file");
        }
        finally
        {
            TryDeleteDir(root);
        }

        // ---- coda di 2 MB (qui 1024 byte per rapidità): solo l'ultimo evento/uso nella coda
        root = NewTempDir("scanner-tail");
        try
        {
            string home = Path.Combine(root, "home");
            string pad = new string('x', 900);
            string codexLast = Path.Combine(home, ".codex", "sessions", "tail-last.jsonl");
            WriteFile(codexLast, CodexTokenLine(111) + "\n" + (pad + "\n") + (pad + "\n") + CodexTokenLine(222) + "\n");
            string codexStart = Path.Combine(home, ".codex", "sessions", "tail-start.jsonl");
            WriteFile(codexStart, CodexTokenLine(333) + "\n" + (pad + "\n") + (pad + "\n") + (pad + "\n") + (pad + "\n"));
            string claudeLast = Path.Combine(home, ".claude", "projects", "p", "tail-last.jsonl");
            WriteFile(claudeLast, ClaudeAssistantLine(500, 0, 0, 0) + "\n" + (pad + "\n") + (pad + "\n") + ClaudeAssistantLine(700, 0, 0, 0) + "\n");
            string claudeStart = Path.Combine(home, ".claude", "projects", "p", "tail-start.jsonl");
            WriteFile(claudeStart, ClaudeAssistantLine(500, 0, 0, 0) + "\n" + (pad + "\n") + (pad + "\n") + (pad + "\n") + (pad + "\n"));
            var scanner = new LocalCliTokenScanner(home, new LocalCliScanLimits { MaxBytesPerFile = 1024, MaxFiles = 100 });
            var (ct, cw, cl) = scanner.Scan();
            Check.Near(222, ct, 1e-9, "Codex: letto solo l'ultimo token_count nella coda da 1024 byte");
            Check.Near(222, cw, 1e-9, "CodexWeek: coda");
            Check.Near(700, cl, 1e-9, "Claude: lette solo le righe assistant nella coda da 1024 byte");
        }
        finally
        {
            TryDeleteDir(root);
        }

        // ---- reparse point (junction): non deve essere seguito
        root = NewTempDir("scanner-reparse");
        try
        {
            string home = Path.Combine(root, "home");
            string outside = Path.Combine(root, "outside");
            WriteFile(Path.Combine(outside, "secret.jsonl"), CodexTokenLine(9999) + "\n" + ClaudeAssistantLine(8888, 0, 0, 0) + "\n");
            WriteFile(Path.Combine(home, ".codex", "sessions", "ok.jsonl"), CodexTokenLine(7) + "\n");
            string sessions = Path.Combine(home, ".codex", "sessions");
            string projects = Path.Combine(home, ".claude", "projects");
            Directory.CreateDirectory(sessions);
            Directory.CreateDirectory(projects);
            string linkCodex = Path.Combine(sessions, "link");
            string linkClaude = Path.Combine(projects, "link");
            bool madeCodex = TryCreateJunction(linkCodex, outside);
            bool madeClaude = TryCreateJunction(linkClaude, outside);
            try
            {
                var scanner = new LocalCliTokenScanner(home);
                var (ct, _, cl) = scanner.Scan();
                if (madeCodex)
                    Check.Near(7, ct, 1e-9, "Codex: la junction non deve essere seguita (token 9999 escluso)");
                if (madeClaude)
                    Check.Near(0, cl, 1e-9, "Claude: la junction non deve essere seguita (token 8888 escluso)");
                Check.That(madeCodex || madeClaude, "impossibile creare una junction per il test reparse point (saltato)");
            }
            finally
            {
                if (madeCodex) TryRemoveJunction(linkCodex);
                if (madeClaude) TryRemoveJunction(linkClaude);
            }
        }
        finally
        {
            TryDeleteDir(root);
        }

        return Task.CompletedTask;
    }

    private static Task LocalCliScanner_MissingProfileAndNoThrow()
    {
        // Profilo inesistente: zeri, nessuna eccezione.
        string root = NewTempDir("scanner-missing");
        try
        {
            var missing = new LocalCliTokenScanner(Path.Combine(root, "non-esiste"));
            var (ct, cw, cl) = missing.Scan();
            Check.Near(0, ct, 0, "profilo inesistente: CodexTotal");
            Check.Near(0, cw, 0, "profilo inesistente: CodexWeek");
            Check.Near(0, cl, 0, "profilo inesistente: ClaudeTotal");
            Check.Equal(0, missing.CachedEntries, "profilo inesistente: cache vuota");

            // Profilo che è un file, non una directory.
            string fileProfile = Path.Combine(root, "unfile.txt");
            File.WriteAllText(fileProfile, "x");
            var asFile = new LocalCliTokenScanner(fileProfile);
            var r2 = asFile.Scan();
            Check.Near(0, r2.CodexTotal, 0, "profilo-file: CodexTotal");
            Check.Near(0, r2.ClaudeTotal, 0, "profilo-file: ClaudeTotal");

            // Percorso non valido: il costruttore non lancia e Scan restituisce zeri.
            var invalid = new LocalCliTokenScanner("Z:\\<>|percorso|non|valido");
            var r3 = invalid.Scan();
            Check.Near(0, r3.CodexTotal, 0, "profilo non valido: CodexTotal");
            Check.Near(0, r3.CodexWeek, 0, "profilo non valido: CodexWeek");
            Check.Near(0, r3.ClaudeTotal, 0, "profilo non valido: ClaudeTotal");

            // Directory esistenti ma vuote.
            Directory.CreateDirectory(Path.Combine(root, "vuoto", ".codex", "sessions"));
            Directory.CreateDirectory(Path.Combine(root, "vuoto", ".claude", "projects"));
            var empty = new LocalCliTokenScanner(Path.Combine(root, "vuoto"));
            var r4 = empty.Scan();
            Check.Near(0, r4.CodexTotal + r4.CodexWeek + r4.ClaudeTotal, 0, "profilo vuoto: zeri");
            Check.Equal(0, empty.CachedEntries, "profilo vuoto: cache vuota");
        }
        finally
        {
            TryDeleteDir(root);
        }
        return Task.CompletedTask;
    }

    // =====================================================================================
    // Helper: handler finto, orologio, file temporanei, fixture OpenAI/Anthropic
    // =====================================================================================

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = FixedUtc;
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Utc;
        public override TimeZoneInfo LocalTimeZone => Zone;
    }

    private sealed class RecordedRequest
    {
        public string Method = "", Url = "", Host = "", Path = "", Query = "", UserAgent = "";
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> QueryParams = new(StringComparer.OrdinalIgnoreCase);

        public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : "";

        public static RecordedRequest From(HttpRequestMessage req)
        {
            var uri = req.RequestUri!;
            var r = new RecordedRequest
            {
                Method = req.Method.Method,
                Url = uri.AbsoluteUri,
                Host = uri.Host,
                Path = uri.AbsolutePath,
                Query = uri.Query,
                UserAgent = string.Join(" ", req.Headers.TryGetValues("User-Agent", out var ua) ? ua : Array.Empty<string>()),
            };
            foreach (var h in req.Headers) r.Headers[h.Key] = string.Join(", ", h.Value);
            string q = uri.Query.TrimStart('?');
            if (q.Length > 0)
            {
                foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int idx = pair.IndexOf('=');
                    string k = idx < 0 ? pair : pair[..idx];
                    string v = idx < 0 ? "" : pair[(idx + 1)..];
                    r.QueryParams[Uri.UnescapeDataString(k)] = Uri.UnescapeDataString(v.Replace("+", " "));
                }
            }
            return r;
        }
    }

    private class FakeHandler : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly List<RecordedRequest> _requests = new();
        private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = (req, _) => Task.FromResult(responder(req));
        }

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public IReadOnlyList<RecordedRequest> Requests
        {
            get { lock (_gate) return _requests.ToList(); }
        }

        public int Count
        {
            get { lock (_gate) return _requests.Count; }
        }

        /// <summary>true se qualcuno ha chiamato Dispose sull'handler (AiService non deve farlo).</summary>
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }

        public void Reset()
        {
            lock (_gate) _requests.Clear();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder;
            lock (_gate)
            {
                _requests.Add(RecordedRequest.From(request));
                responder = _responder;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return await responder(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private static HttpResponseMessage JsonResponse(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage StatusResponse(HttpStatusCode status)
        => new(status) { Content = new StringContent("{\"error\":{\"message\":\"SEGRETO_BODY_DA_NON_ESPORTARE\"}}", Encoding.UTF8, "application/json") };

    private static HttpResponseMessage RedirectResponse(string location)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(location);
        r.Content = new StringContent("SEGRETO_BODY_REDIRECT");
        return r;
    }

    /// <summary>Contenuto che genera più di 4 MB in streaming, senza Content-Length (testa il limite reale).</summary>
    private sealed class EndlessContent : HttpContent
    {
        private readonly long _bytes;
        public EndlessContent(long bytes) => _bytes = bytes;
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => WriteAsync(stream, CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) => WriteAsync(stream, cancellationToken);
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        private async Task WriteAsync(Stream stream, CancellationToken ct)
        {
            var chunk = new byte[64 * 1024];
            Array.Fill(chunk, (byte)' ');
            long left = _bytes;
            while (left > 0)
            {
                int n = (int)Math.Min(chunk.Length, left);
                await stream.WriteAsync(chunk.AsMemory(0, n), ct).ConfigureAwait(false);
                left -= n;
            }
        }
    }

    private sealed class TestEnv : IDisposable
    {
        public string Root { get; }
        public string Profile { get; }
        public string DataDir { get; }
        public AppPaths Paths { get; }
        public SecretStore Store { get; }

        public TestEnv(string name)
        {
            Root = Path.Combine(Path.GetTempPath(), "hwwn-ai-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
            Profile = Path.Combine(Root, "profile");
            DataDir = Path.Combine(Root, "data");
            Directory.CreateDirectory(Profile);
            Paths = AppPaths.Resolve(Array.Empty<string>(), DataDir);
            Store = new SecretStore(Paths);
        }

        public AiService Service(HttpMessageHandler handler, TimeProvider clock)
            => new(Store, handler, clock, new LocalCliTokenScanner(Profile));

        public void Dispose() => TryDeleteDir(Root);
    }

    /// <summary>Invarianti di autenticazione per le chiamate DeepSeek: host ammessi, header solo sull'host giusto, mai segreti incrociati.</summary>
    private static void AssertDeepSeekAuthHeaders(IReadOnlyList<RecordedRequest> reqs)
    {
        Check.That(reqs.Count > 0, "nessuna richiesta DeepSeek da verificare");
        foreach (var r in reqs)
        {
            string allHeaders = string.Join("\n", r.Headers.Values);
            if (r.Host == "api.deepseek.com")
            {
                Check.Equal("/user/balance", r.Path, "saldo DeepSeek: path");
                Check.Equal("Bearer " + DsApiKey, r.Header("Authorization"), "saldo DeepSeek: Authorization con API key");
                Check.That(!allHeaders.Contains(DsUsageToken, StringComparison.Ordinal), "saldo DeepSeek: token di sessione inviato all'API ufficiale");
                Check.Equal("", r.Header("x-app-version"), "saldo DeepSeek: x-app-version non ammesso");
                Check.Equal("", r.Header("x-api-key"), "saldo DeepSeek: x-api-key non ammesso");
            }
            else if (r.Host == "platform.deepseek.com")
            {
                Check.That(r.Path is "/api/v0/usage/amount" or "/api/v0/usage/cost", "piattaforma DeepSeek: path inatteso " + r.Path);
                Check.Equal("Bearer " + DsUsageToken, r.Header("Authorization"), "piattaforma DeepSeek: Authorization con token di sessione");
                Check.Equal("1.0.0", r.Header("x-app-version"), "piattaforma DeepSeek: x-app-version");
                Check.That(!allHeaders.Contains(DsApiKey, StringComparison.Ordinal), "piattaforma DeepSeek: API key inviata alla piattaforma");
                Check.Equal("", r.Header("x-api-key"), "piattaforma DeepSeek: x-api-key non ammesso");
            }
            else
            {
                Check.That(false, "host inatteso nelle chiamate DeepSeek: " + r.Url);
            }
            Check.Equal("HWWidgetNext/2.0", r.UserAgent, "UA nelle chiamate DeepSeek");
        }
    }

    private static string QueryValue(Uri uri, string name)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = pair.IndexOf('=');
            string k = idx < 0 ? pair : pair[..idx];
            if (!string.Equals(Uri.UnescapeDataString(k), name, StringComparison.OrdinalIgnoreCase)) continue;
            return idx < 0 ? "" : Uri.UnescapeDataString(pair[(idx + 1)..].Replace("+", " "));
        }
        return "";
    }

    private static long Unix(int year, int month, int day, int hour = 0, int minute = 0, int second = 0)
        => new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero).ToUnixTimeSeconds();

    private static string OaAmount(string rawJsonNumber)
        => "{\"object\":\"organization.costs.result\",\"amount\":{\"value\":" + rawJsonNumber + ",\"currency\":\"usd\"},\"line_item\":null}";

    private static string OaBucket(long startUnix, params string[] results)
        => "{\"object\":\"bucket\",\"start_time\":" + startUnix.ToString(CultureInfo.InvariantCulture) +
           ",\"end_time\":" + (startUnix + 86400).ToString(CultureInfo.InvariantCulture) +
           ",\"results\":[" + string.Join(",", results) + "]}";

    private static string AnAmount(string rawAmountJson)
        => "{\"amount\":" + rawAmountJson + ",\"currency\":\"USD\",\"cost_type\":\"tokens\"}";

    private static string AnBucket(string startingAt, params string[] results)
        => "{\"starting_at\":\"" + startingAt + "\",\"results\":[" + string.Join(",", results) + "]}";

    private static string Page(string bucketsJson, bool hasMore, string? next = null, bool includeNext = true)
        => "{\"object\":\"page\",\"data\":[" + bucketsJson + "],\"has_more\":" + (hasMore ? "true" : "false") +
           (includeNext ? ",\"next_page\":" + (next == null ? "null" : "\"" + next + "\"") : "") + "}";

    // ---- file fixture log CLI ----

    private static string CodexTokenLine(double totalTokens)
        => "{\"timestamp\":\"2026-09-18T10:00:00Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"total_tokens\":" +
           totalTokens.ToString("0", CultureInfo.InvariantCulture) + "}}}}";

    private static string ClaudeAssistantLine(double input, double output, double cacheCreate = 0, double cacheRead = 0, bool includeRole = true)
    {
        string usage = "{\"input_tokens\":" + input.ToString("0", CultureInfo.InvariantCulture) +
                       ",\"output_tokens\":" + output.ToString("0", CultureInfo.InvariantCulture) +
                       ",\"cache_creation_input_tokens\":" + cacheCreate.ToString("0", CultureInfo.InvariantCulture) +
                       ",\"cache_read_input_tokens\":" + cacheRead.ToString("0", CultureInfo.InvariantCulture) + "}";
        return includeRole
            ? "{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"usage\":" + usage + "}}"
            : "{\"type\":\"assistant\",\"message\":{\"usage\":" + usage + "}}";
    }

    private static string ClaudeUserLine(double input)
        => "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"usage\":{\"input_tokens\":" + input.ToString("0", CultureInfo.InvariantCulture) + "}}}";

    /// <summary>Fixture comuni per i test di FetchAsync: Codex 300 totali / 250 settimana, Claude 1500.</summary>
    private static void SeedLocalLogs(string profile)
    {
        string codexA = Path.Combine(profile, ".codex", "sessions", "2026", "09", "18", "a.jsonl");
        WriteFile(codexA, CodexTokenLine(120) + "\n" + CodexTokenLine(250) + "\n");
        SetAgeDays(codexA, 1);
        string codexB = Path.Combine(profile, ".codex", "sessions", "2026", "09", "10", "b.jsonl");
        WriteFile(codexB, CodexTokenLine(50) + "\n");
        SetAgeDays(codexB, 10);
        string claude = Path.Combine(profile, ".claude", "projects", "p", "a.jsonl");
        WriteFile(claude,
            ClaudeAssistantLine(700, 100, 50, 150) + "\n" + // 1000
            ClaudeUserLine(9999) + "\n" +
            ClaudeAssistantLine(400, 100, 0, 0) + "\n"); // 500 → totale 1500
        SetAgeDays(claude, 2);
    }

    private static string NewTempDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), "hwwn-ai-" + tag + "-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteFile(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void SetAgeDays(string path, double daysAgo)
        => File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysAgo));

    private static void SetAgeMinutes(string path, int minutesAgo)
        => File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));

    private static bool TryCreateJunction(string link, string target)
    {
        try
        {
            if (Directory.Exists(link)) return false;
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(5000);
            return p.ExitCode == 0 && Directory.Exists(link);
        }
        catch
        {
            return false;
        }
    }

    private static void TryRemoveJunction(string link)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c rmdir \"" + link + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch { }
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }
}
