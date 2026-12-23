using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext.Security;

namespace HWWidgetNext.Services.Ai;

/// <summary>
/// Esito di una GET già filtrata da <see cref="NetworkPolicy"/>: corpo solo per 2xx,
/// messaggio utente già ripulito (mai corpi, header o segreti).
/// </summary>
internal sealed record AiHttpResult(bool Ok, int StatusCode, string Body, string Error)
{
    public static AiHttpResult Success(int status, string body) => new(true, status, body, "");
    public static AiHttpResult Fail(int status, string error) => new(false, status, "", error);
    public static AiHttpResult Cancelled => new(false, 0, "", "richiesta annullata");
    public static AiHttpResult Timeout => new(false, 0, "", "timeout della richiesta (20 s)");
}

/// <summary>
/// Unico punto di uscita HTTP dei servizi AI. Ogni richiesta viene verificata con
/// <see cref="NetworkPolicy.EnsureEndpoint"/> sull'host esatto, inviata con
/// <see cref="HttpCompletionOption.ResponseHeadersRead"/> (nessun buffer illimitato),
/// senza seguire redirect, e il corpo viene letto con
/// <see cref="NetworkPolicy.ReadStringLimitedAsync"/> entro 4 MB.
/// Gli header di autenticazione arrivano dal chiamante e restano sulla singola richiesta:
/// non esistono header di default sul client oltre allo User-Agent dichiarato.
/// </summary>
internal static class AiHttp
{
    public const int MaxResponseBytes = NetworkPolicy.DefaultMaxResponseBytes; // 4 MB

    public static async Task<AiHttpResult> GetAsync(HttpClient client, Uri uri, string allowedHost,
        IReadOnlyDictionary<string, string>? headers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(uri);
        // Timeout di 20 s valido per l'intera operazione (header + lettura del corpo): con
        // ResponseHeadersRead il Timeout di HttpClient coprirebbe solo l'arrivo degli header.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(NetworkPolicy.DefaultTimeout);
        CancellationToken requestCt = timeoutCts.Token;
        try
        {
            NetworkPolicy.EnsureEndpoint(uri, allowedHost);
            using var response = await NetworkPolicy.SendGetAsync(
                client, uri, new[] { allowedHost }, headers,
                HttpCompletionOption.ResponseHeadersRead, requestCt).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            // Nessun redirect automatico: un 3xx è un errore e non viene seguito (nessuna seconda
            // richiesta, nessun header di autenticazione verso un altro host).
            if (status >= 300 && status <= 399)
                return AiHttpResult.Fail(status, $"redirect non consentito (HTTP {status})");
            if (!response.IsSuccessStatusCode)
                return AiHttpResult.Fail(status, "");
            try
            {
                string body = await NetworkPolicy.ReadStringLimitedAsync(response, MaxResponseBytes, requestCt).ConfigureAwait(false);
                return AiHttpResult.Success(status, body);
            }
            catch (InvalidDataException)
            {
                return AiHttpResult.Fail(status, "risposta oltre il limite di 4 MB");
            }
        }
        catch (OperationCanceledException)
        {
            // Timeout dei 20 s (header o corpo) oppure cancellazione del chiamante.
            return ct.IsCancellationRequested ? AiHttpResult.Cancelled : AiHttpResult.Timeout;
        }
        catch (HttpRequestException)
        {
            return AiHttpResult.Fail(0, "errore di rete");
        }
        catch (IOException)
        {
            return AiHttpResult.Fail(0, "errore di rete");
        }
        catch (InvalidOperationException)
        {
            return AiHttpResult.Fail(0, "endpoint non consentito");
        }
        catch (Exception)
        {
            return AiHttpResult.Fail(0, "errore imprevisto");
        }
    }

    /// <summary>Messaggio per l'utente di un esito non riuscito; mai il corpo o il token.</summary>
    public static string Describe(AiHttpResult result, string unauthorizedMessage)
    {
        if (result.Ok) return "";
        if (result.Error.Length > 0) return result.Error;
        return result.StatusCode switch
        {
            401 or 403 => unauthorizedMessage,
            429 => "troppe richieste (HTTP 429)",
            404 => "endpoint non trovato (HTTP 404)",
            _ => $"HTTP {result.StatusCode}",
        };
    }
}
