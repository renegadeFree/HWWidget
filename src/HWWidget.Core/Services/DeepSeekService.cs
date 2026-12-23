using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext.Models;
using HWWidgetNext.Security;
using HWWidgetNext.Services.Ai;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Services;

/// <summary>
/// DeepSeek: saldo dall'API ufficiale (API key) e uso/costi del mese dalle API della
/// piattaforma (token di sessione inserito a mano). Endpoint fissi HTTPS, nessun redirect,
/// risposte limitate a 4 MB, nessun corpo/segreti in messaggi o log.
/// Fail-closed: l'uso è valido solo se entrambe le risposte hanno HTTP 2xx, JSON valido con
/// <c>code</c> numerico == 0 e <c>data.biz_data</c> con dati non vuoti nella struttura attesa.
/// </summary>
public sealed class DeepSeekService
{
    public const string BalanceHost = "api.deepseek.com";
    public const string PlatformHost = "platform.deepseek.com";
    public const string BalanceEndpoint = "https://api.deepseek.com/user/balance";
    public const string AmountEndpoint = "https://platform.deepseek.com/api/v0/usage/amount";
    public const string CostEndpoint = "https://platform.deepseek.com/api/v0/usage/cost";
    public const string PlatformAppVersion = "1.0.0";
    public const int MinUsageTokenLength = 40;
    public const int TypicalUsageTokenLength = 80;

    public const string InvalidUsageTokenMessage =
        "token di utilizzo non valido o scaduto: riprendilo da platform.deepseek.com.";

    public const string UsageTokenEqualsApiKeyMessage =
        "il token di utilizzo coincide con la API key: serve il token di sessione di platform.deepseek.com, non la API key.";

    private const string BalanceUnauthorizedMessage = "API key DeepSeek non valida o non autorizzata";

    private readonly HttpClient _http;
    private readonly TimeProvider _clock;

    public DeepSeekService(HttpClient http, TimeProvider? clock = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Parser fail-closed di amount+cost: restituisce false e un errore utente senza corpi.</summary>
    public static bool Parse(string amountJson, string costJson, DeepSeekUsage usage, DateTime localNow, out string error)
        => DeepSeekParser.TryParseUsage(amountJson, costJson, usage, localNow, out error);

    public static string ShortName(string model) => (model ?? "").Trim() switch
    {
        "deepseek-chat" => "Chat",
        "deepseek-reasoner" => "Reasoner",
        "deepseek-v4-flash" => "V4 Flash",
        "deepseek-v4-pro" => "V4 Pro",
        _ => (model ?? "").Trim(),
    };

    /// <summary>
    /// Legge saldo (se c'è la API key) e uso/costi del mese locale (se c'è il token).
    /// Non lancia per errori di rete/parsing: i problemi finiscono in <see cref="DeepSeekUsage.Status"/>.
    /// </summary>
    public async Task<DeepSeekUsage> FetchAsync(AiSecrets secrets, CancellationToken ct = default)
    {
        var localNow = _clock.GetLocalNow();
        var utcNow = _clock.GetUtcNow().UtcDateTime;
        var usage = new DeepSeekUsage { FetchedUtc = utcNow };
        if (ct.IsCancellationRequested)
        {
            usage.Status = "DeepSeek uso: richiesta annullata";
            return usage;
        }
        try
        {
            var s = (secrets ?? new AiSecrets()).Clone();
            s.Normalize();
            bool hasKey = s.DeepSeekApiKey.Length > 0;
            bool hasToken = s.DeepSeekUsageToken.Length > 0;

            if (!hasKey && !hasToken)
            {
                usage.Status = "DeepSeek saldo: serve la API key per il saldo · " +
                               "DeepSeek uso: serve il token di utilizzo (platform.deepseek.com) per token, richieste e spesa";
                return usage;
            }

            // Token == API key: configurazione rifiutata senza inviare nulla a nessun endpoint.
            if (hasKey && hasToken && string.Equals(s.DeepSeekApiKey, s.DeepSeekUsageToken, StringComparison.Ordinal))
            {
                usage.Status = "DeepSeek uso: " + UsageTokenEqualsApiKeyMessage;
                return usage;
            }

            var problems = new List<string>();
            if (hasKey)
            {
                string balanceError = await FetchBalanceCoreAsync(s.DeepSeekApiKey, usage, ct).ConfigureAwait(false);
                if (balanceError.Length > 0) problems.Add(BalanceProblem(balanceError));
            }
            else
            {
                problems.Add("DeepSeek saldo: serve la API key per il saldo");
            }

            if (hasToken)
            {
                string? precheck = PrecheckToken(s.DeepSeekApiKey, s.DeepSeekUsageToken);
                if (precheck != null)
                {
                    problems.Add("DeepSeek uso: " + precheck);
                }
                else
                {
                    var (ok, error) = await FetchUsageCoreAsync(s.DeepSeekUsageToken, localNow, usage, ct).ConfigureAwait(false);
                    if (!ok) problems.Add("DeepSeek uso: " + error);
                }
            }
            else
            {
                problems.Add("DeepSeek uso: serve il token di utilizzo (platform.deepseek.com) per token, richieste e spesa");
            }

            usage.Status = string.Join(" · ", problems);
            return usage;
        }
        catch (Exception)
        {
            usage.UsageOk = false;
            usage.Status = "DeepSeek: errore imprevisto durante la lettura";
            return usage;
        }
    }

    /// <summary>
    /// Verifica il token di utilizzo senza salvarlo. Ok solo se: token non vuoto, almeno 40
    /// caratteri, diverso dalla API key (ordinale), entrambi gli endpoint 2xx, JSON valido con
    /// code numerico == 0 e biz_data di uso/costi non vuoto e nella struttura attesa.
    /// Se la API key è presente viene letto anche il saldo (best effort: non decide l'esito).
    /// Non lancia eccezioni: ogni errore è un <see cref="DeepSeekVerification"/> con Ok=false.
    /// </summary>
    public async Task<DeepSeekVerification> VerifyAsync(string apiKey, string usageToken, CancellationToken ct = default)
    {
        var localNow = _clock.GetLocalNow();
        var utcNow = _clock.GetUtcNow().UtcDateTime;
        var usage = new DeepSeekUsage { FetchedUtc = utcNow };
        if (ct.IsCancellationRequested)
        {
            usage.Status = "DeepSeek uso: richiesta annullata";
            return new DeepSeekVerification(false, "verifica annullata", usage);
        }
        try
        {
            string key = AiSecrets.NormalizeSecret(apiKey);
            string token = AiSecrets.NormalizeToken(usageToken);
            string? precheck = PrecheckToken(key, token);
            if (precheck != null)
            {
                usage.Status = "DeepSeek uso: " + precheck;
                return new DeepSeekVerification(false, precheck, usage);
            }

            // Il saldo viene letto prima dell'uso (quando la API key è presente) perché la sua
            // valuta decide quale blocco costi scegliere e come formattare importi e giorni.
            // Non decide l'esito della verifica del token: un errore di saldo non la invalida.
            string balanceError = "";
            if (key.Length > 0)
                balanceError = await FetchBalanceCoreAsync(key, usage, ct).ConfigureAwait(false);

            var (ok, error) = await FetchUsageCoreAsync(token, localNow, usage, ct).ConfigureAwait(false);
            if (!ok)
            {
                usage.UsageOk = false;
                string failure = ct.IsCancellationRequested && error == "richiesta annullata" ? "verifica annullata" : error;
                usage.Status = "DeepSeek uso: " + failure;
                return new DeepSeekVerification(false, failure, usage);
            }

            string message = "token di utilizzo verificato.";
            if (token.Length < TypicalUsageTokenLength)
                message += " Il token è più corto del consueto, ma l'API lo ha accettato.";
            if (balanceError.Length > 0)
            {
                usage.Status = BalanceProblem(balanceError);
                message += " Saldo non letto: " + balanceError + ".";
            }
            return new DeepSeekVerification(true, message, usage);
        }
        catch (OperationCanceledException)
        {
            usage.UsageOk = false;
            usage.Status = "DeepSeek uso: richiesta annullata";
            return new DeepSeekVerification(false, "verifica annullata", usage);
        }
        catch (Exception)
        {
            usage.UsageOk = false;
            usage.Status = "DeepSeek uso: errore imprevisto";
            return new DeepSeekVerification(false, "verifica non riuscita per un errore imprevisto", usage);
        }
    }

    /// <summary>Valida il saldo ufficiale e riempie Balance/BalanceValue/Spent/Currency/Available.</summary>
    public static bool TryParseBalance(string json, DeepSeekUsage usage, out string error)
    {
        error = "saldo non leggibile";
        if (usage == null) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("balance_infos", out var infos) || infos.ValueKind != JsonValueKind.Array || infos.GetArrayLength() == 0)
                return false;
            var first = infos[0];
            if (first.ValueKind != JsonValueKind.Object) return false;
            if (!JsonRead.TryNumber(first, "total_balance", out double total) || !double.IsFinite(total)) return false;
            string currency = DeepSeekParser.NormalizeCurrency(JsonRead.String(first, "currency"));
            if (currency.Length == 0)
            {
                error = "saldo non leggibile (valuta mancante)";
                return false;
            }
            double? topped = JsonRead.TryNumber(first, "topped_up_balance", out double t) && double.IsFinite(t) ? t : null;
            bool available = false;
            if (JsonRead.TryBool(root, "is_available", out bool rootAvailable)) available = rootAvailable;
            else if (JsonRead.TryBool(first, "is_available", out bool infoAvailable)) available = infoAvailable;

            usage.BalanceValue = total;
            usage.Currency = currency;
            usage.Available = available;
            usage.Balance = Formats.CurrencyMoney(total, currency);
            usage.Spent = topped.HasValue
                ? Formats.CurrencyMoney(Math.Max(0, topped.Value - total), currency)
                : "";
            error = "";
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ interni

    private static string? PrecheckToken(string apiKey, string token)
    {
        if (token.Length == 0)
            return "token di utilizzo mancante: incolla il token di sessione di platform.deepseek.com.";
        if (apiKey.Length > 0 && string.Equals(apiKey, token, StringComparison.Ordinal))
            return UsageTokenEqualsApiKeyMessage;
        if (token.Length < MinUsageTokenLength)
            return $"token di utilizzo troppo corto ({token.Length} caratteri): ne servono almeno {MinUsageTokenLength}.";
        foreach (char c in token)
            if (c <= 0x20 || c > 0x7E)
                return "token di utilizzo non valido: contiene caratteri non ammessi.";
        return null;
    }

    private static string BalanceProblem(string error)
        => error.StartsWith("saldo", StringComparison.Ordinal) ? "DeepSeek " + error : "DeepSeek saldo: " + error;

    private static Dictionary<string, string> PlatformHeaders(string token)
        => new(StringComparer.Ordinal)
        {
            ["Authorization"] = "Bearer " + token,
            ["x-app-version"] = PlatformAppVersion,
        };

    private async Task<string> FetchBalanceCoreAsync(string apiKey, DeepSeekUsage usage, CancellationToken ct)
    {
        var uri = new Uri(BalanceEndpoint, UriKind.Absolute);
        NetworkPolicy.EnsureEndpoint(uri, BalanceHost);
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Authorization"] = "Bearer " + apiKey,
        };
        var result = await AiHttp.GetAsync(_http, uri, BalanceHost, headers, ct).ConfigureAwait(false);
        if (!result.Ok) return AiHttp.Describe(result, BalanceUnauthorizedMessage);
        return TryParseBalance(result.Body, usage, out string error) ? "" : error;
    }

    private async Task<(bool Ok, string Error)> FetchUsageCoreAsync(string token, DateTimeOffset localNow, DeepSeekUsage usage, CancellationToken ct)
    {
        string query = "month=" + localNow.Month.ToString(CultureInfo.InvariantCulture) +
                       "&year=" + localNow.Year.ToString(CultureInfo.InvariantCulture);
        var headers = PlatformHeaders(token);

        var amountUri = new Uri(AmountEndpoint + "?" + query, UriKind.Absolute);
        NetworkPolicy.EnsureEndpoint(amountUri, PlatformHost);
        var amountResult = await AiHttp.GetAsync(_http, amountUri, PlatformHost, headers, ct).ConfigureAwait(false);
        if (!amountResult.Ok) return (false, AiHttp.Describe(amountResult, InvalidUsageTokenMessage));
        if (!DeepSeekParser.TryValidateAmount(amountResult.Body, out string amountError)) return (false, amountError);
        if (ct.IsCancellationRequested) return (false, "richiesta annullata");

        var costUri = new Uri(CostEndpoint + "?" + query, UriKind.Absolute);
        NetworkPolicy.EnsureEndpoint(costUri, PlatformHost);
        var costResult = await AiHttp.GetAsync(_http, costUri, PlatformHost, headers, ct).ConfigureAwait(false);
        if (!costResult.Ok) return (false, AiHttp.Describe(costResult, InvalidUsageTokenMessage));
        if (!DeepSeekParser.TryValidateCost(costResult.Body, DeepSeekParser.NormalizeCurrency(usage.Currency), out _, out string costError))
            return (false, costError);

        if (!Parse(amountResult.Body, costResult.Body, usage, localNow.DateTime, out string parseError))
            return (false, parseError.Length > 0 ? parseError : "risposta DeepSeek non valida");
        usage.UsageOk = true;
        return (true, "");
    }
}
