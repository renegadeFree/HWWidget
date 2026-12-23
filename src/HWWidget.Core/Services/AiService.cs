using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext.Infrastructure;
using HWWidgetNext.Models;
using HWWidgetNext.Security;
using HWWidgetNext.Services.Ai;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Services;

/// <summary>Esito della verifica manuale del token di utilizzo DeepSeek (non salva nulla).</summary>
public sealed record DeepSeekVerification(bool Ok, string Message, DeepSeekUsage Usage);

/// <summary>
/// Servizio AI del fork: DeepSeek (saldo ufficiale + uso/costi dalla piattaforma con token
/// di sessione manuale), costi OpenAI/Anthropic del mese UTC e degli ultimi 7 giorni, token
/// dai log locali Codex/Claude. Nessuna raccolta automatica di token, nessun WebView2, nessun
/// log di segreti o corpi. Gli errori di rete/parsing non lanciano: finiscono in Status.
/// </summary>
public sealed class AiService : IDisposable
{
    private readonly SecretStore _store;
    private readonly HttpClient _http;
    private readonly DeepSeekService _deepSeek;
    private readonly OpenAiCostService _openAi;
    private readonly AnthropicCostService _anthropic;
    private readonly LocalCliTokenScanner _scanner;
    private readonly TimeProvider _clock;
    private int _disposed;

    /// <summary>Costruttore della shell: nessuna rete, nessun hardware, nessuna I/O nel costruttore.</summary>
    public AiService(SecretStore store, HttpMessageHandler? handler = null)
        : this(store, handler, TimeProvider.System, null)
    {
    }

    /// <summary>
    /// Overload per i test: orologio iniettabile e scanner su profilo temporaneo.
    /// Il client HTTP è sempre costruito con <see cref="NetworkPolicy.CreateClient"/> (niente redirect).
    /// </summary>
    public AiService(SecretStore store, HttpMessageHandler? handler, TimeProvider clock, LocalCliTokenScanner? scanner = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        _store = store;
        _clock = clock;
        _http = NetworkPolicy.CreateClient(handler);
        _deepSeek = new DeepSeekService(_http, clock);
        _openAi = new OpenAiCostService(_http);
        _anthropic = new AnthropicCostService(_http);
        _scanner = scanner ?? new LocalCliTokenScanner();
    }

    /// <summary>
    /// Carica i segreti da SecretStore e produce uno snapshot completo. Non salva nulla.
    /// Se non ci sono segreti non fa chiamate di rete; la scansione dei log locali avviene
    /// comunque su thread pool. Non lancia per errori di rete/parsing (anche la cancellazione
    /// produce uno snapshot con Status "aggiornamento annullato").
    /// </summary>
    public async Task<AiSnapshot> FetchAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        AiSecrets secrets;
        string loadError = "";
        try
        {
            if (!_store.TryLoad(out var loaded, out string error) || loaded == null)
            {
                secrets = new AiSecrets();
                loadError = string.IsNullOrWhiteSpace(error) ? "segreti non leggibili" : error;
            }
            else
            {
                secrets = loaded;
            }
        }
        catch (Exception)
        {
            secrets = new AiSecrets();
            loadError = "segreti non leggibili";
        }
        try
        {
            return await FetchCoreAsync(secrets, loadError, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return FailureSnapshot(loadError);
        }
    }

    /// <summary>Come <see cref="FetchAsync(CancellationToken)"/> ma usa i segreti passati, senza leggerli né salvarli.</summary>
    public async Task<AiSnapshot> FetchAsync(AiSecrets secrets, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            return await FetchCoreAsync(secrets ?? new AiSecrets(), "", ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return FailureSnapshot("");
        }
    }

    /// <summary>
    /// Verifica il token di utilizzo DeepSeek senza salvarlo (il salvataggio spetta alla shell
    /// solo se Ok). Fail-closed; non lancia eccezioni per rete/parsing/cancellazione.
    /// </summary>
    public async Task<DeepSeekVerification> VerifyDeepSeekAsync(string apiKey, string usageToken, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            return await _deepSeek.VerifyAsync(apiKey, usageToken, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var usage = new DeepSeekUsage { FetchedUtc = _clock.GetUtcNow().UtcDateTime, Status = "DeepSeek uso: richiesta annullata" };
            return new DeepSeekVerification(false, "verifica annullata", usage);
        }
        catch (Exception)
        {
            var usage = new DeepSeekUsage { FetchedUtc = _clock.GetUtcNow().UtcDateTime, Status = "DeepSeek uso: errore imprevisto" };
            return new DeepSeekVerification(false, "verifica non riuscita per un errore imprevisto", usage);
        }
    }

    /// <summary>Legge saldo + uso/costi DeepSeek con i segreti indicati; utile per la shell e i test.</summary>
    public async Task<DeepSeekUsage> FetchDeepSeekAsync(AiSecrets secrets, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            return await _deepSeek.FetchAsync(secrets ?? new AiSecrets(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new DeepSeekUsage
            {
                FetchedUtc = _clock.GetUtcNow().UtcDateTime,
                Status = ct.IsCancellationRequested ? "DeepSeek uso: richiesta annullata" : "DeepSeek uso: timeout della richiesta (20 s)",
            };
        }
        catch (Exception)
        {
            return new DeepSeekUsage
            {
                FetchedUtc = _clock.GetUtcNow().UtcDateTime,
                Status = "DeepSeek: errore imprevisto durante la lettura",
            };
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _http.Dispose(); } catch { }
    }

    // ------------------------------------------------------------------ orchestrazione

    private async Task<AiSnapshot> FetchCoreAsync(AiSecrets rawSecrets, string prefixProblem, CancellationToken ct)
    {
        DateTimeOffset nowOffset = _clock.GetUtcNow();
        DateTime nowUtc = nowOffset.UtcDateTime;
        var secrets = rawSecrets.Clone();
        secrets.Normalize();

        if (ct.IsCancellationRequested)
        {
            var cancelled = new AiSnapshot
            {
                FetchedUtc = nowUtc,
                Deep = new DeepSeekUsage { FetchedUtc = nowUtc },
                Status = Combine(prefixProblem, "aggiornamento annullato"),
            };
            return cancelled;
        }

        // Scansione log locali sempre (senza chiavi è l'unica fonte token), su thread pool.
        Task<(double CodexTotal, double CodexWeek, double ClaudeTotal)> scanTask = Task.Run(() =>
        {
            try { return _scanner.Scan(); }
            catch { return (0d, 0d, 0d); }
        });

        bool hasDeep = secrets.DeepSeekApiKey.Length > 0 || secrets.DeepSeekUsageToken.Length > 0;
        bool hasOpenAi = secrets.OpenAiAdminKey.Length > 0;
        bool hasAnthropic = secrets.AnthropicAdminKey.Length > 0;

        Task<DeepSeekUsage> deepTask = hasDeep
            ? SafeDeepAsync(secrets, ct)
            : Task.FromResult(new DeepSeekUsage { FetchedUtc = nowUtc });

        Task<CostFetchOutcome?> openAiTask = hasOpenAi
            ? SafeCostAsync("OpenAI", () => _openAi.FetchAsync(secrets.OpenAiAdminKey, nowOffset, ct))
            : Task.FromResult<CostFetchOutcome?>(null);
        Task<CostFetchOutcome?> anthropicTask = hasAnthropic
            ? SafeCostAsync("Anthropic", () => _anthropic.FetchAsync(secrets.AnthropicAdminKey, nowOffset, ct))
            : Task.FromResult<CostFetchOutcome?>(null);

        await Task.WhenAll(deepTask, openAiTask, anthropicTask).ConfigureAwait(false);
        DeepSeekUsage deep = await deepTask.ConfigureAwait(false) ?? new DeepSeekUsage { FetchedUtc = nowUtc };
        CostFetchOutcome? openAi = await openAiTask.ConfigureAwait(false);
        CostFetchOutcome? anthropic = await anthropicTask.ConfigureAwait(false);

        (double CodexTotal, double CodexWeek, double ClaudeTotal) scan;
        try
        {
            scan = await scanTask.ConfigureAwait(false);
        }
        catch
        {
            scan = (0d, 0d, 0d);
        }
        // Senza segreti (o con errore di lettura) il servizio non deve lanciare: il risultato
        // della scansione è già limitato e protetto all'interno dello scanner.

        var snapshot = new AiSnapshot
        {
            FetchedUtc = nowUtc,
            Deep = deep,
        };
        snapshot.DeepSeekBalance = deep.Balance;
        snapshot.DeepSeekValue = deep.BalanceValue;
        snapshot.DeepSeekSpent = deep.Spent;

        if (openAi != null)
        {
            snapshot.OpenAiWeek = openAi.WeekText;
            snapshot.OpenAiMonth = openAi.MonthText;
            snapshot.OpenAiWeekValue = openAi.WeekValue;
            snapshot.OpenAiMonthValue = openAi.MonthValue;
        }
        if (anthropic != null)
        {
            snapshot.AnthropicWeek = anthropic.WeekText;
            snapshot.AnthropicMonth = anthropic.MonthText;
            snapshot.AnthropicWeekValue = anthropic.WeekValue;
            snapshot.AnthropicMonthValue = anthropic.MonthValue;
        }

        if (double.IsFinite(scan.CodexTotal) && scan.CodexTotal > 0)
        {
            snapshot.CodexTokensValue = scan.CodexTotal;
            snapshot.CodexTokens = Formats.Tokens(scan.CodexTotal);
            if (double.IsFinite(scan.CodexWeek) && scan.CodexWeek > 0)
                snapshot.CodexWeekTokens = scan.CodexWeek;
        }
        if (double.IsFinite(scan.ClaudeTotal) && scan.ClaudeTotal > 0)
        {
            snapshot.ClaudeTokensValue = scan.ClaudeTotal;
            snapshot.ClaudeTokens = Formats.Tokens(scan.ClaudeTotal);
        }

        // Ordine Status: DeepSeek, OpenAI, Anthropic, log (la scansione log non produce problemi).
        var parts = new List<string>();
        if (prefixProblem.Length > 0) parts.Add(prefixProblem);
        if (deep.Status.Length > 0) parts.Add(deep.Status);
        if (openAi != null && openAi.Status.Length > 0) parts.Add(openAi.Status);
        if (anthropic != null && anthropic.Status.Length > 0) parts.Add(anthropic.Status);
        if (ct.IsCancellationRequested) parts.Add("aggiornamento annullato");
        snapshot.Status = string.Join(" · ", parts);
        return snapshot;
    }

    private async Task<DeepSeekUsage> SafeDeepAsync(AiSecrets secrets, CancellationToken ct)
    {
        try
        {
            return await _deepSeek.FetchAsync(secrets, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new DeepSeekUsage
            {
                FetchedUtc = _clock.GetUtcNow().UtcDateTime,
                Status = ct.IsCancellationRequested ? "DeepSeek uso: richiesta annullata" : "DeepSeek uso: timeout della richiesta (20 s)",
            };
        }
        catch (Exception)
        {
            return new DeepSeekUsage
            {
                FetchedUtc = _clock.GetUtcNow().UtcDateTime,
                Status = "DeepSeek: errore imprevisto durante la lettura",
            };
        }
    }

    private static async Task<CostFetchOutcome?> SafeCostAsync(string provider, Func<Task<CostFetchOutcome>> fetch)
    {
        try
        {
            return await fetch().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var outcome = new CostFetchOutcome();
            outcome.AddProblem("richiesta annullata");
            outcome.Status = provider + ": richiesta annullata";
            return outcome;
        }
        catch (Exception)
        {
            var outcome = new CostFetchOutcome();
            outcome.AddProblem("errore imprevisto");
            outcome.Status = provider + ": errore imprevisto";
            return outcome;
        }
    }

    private AiSnapshot FailureSnapshot(string prefixProblem)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        return new AiSnapshot
        {
            FetchedUtc = now,
            Deep = new DeepSeekUsage { FetchedUtc = now },
            Status = Combine(prefixProblem, "errore imprevisto durante l'aggiornamento"),
        };
    }

    private static string Combine(string prefix, string message)
    {
        if (prefix.Length == 0) return message;
        if (message.Length == 0) return prefix;
        return prefix + " · " + message;
    }
}
