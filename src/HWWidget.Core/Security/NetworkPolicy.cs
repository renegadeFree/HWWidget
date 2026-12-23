using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace HWWidgetNext.Security;

/// <summary>
/// Regole HTTP comuni: solo HTTPS, host espliciti, nessun redirect automatico (gli header
/// di autenticazione non devono mai seguire un salto verso un altro host), risposte
/// limitate in dimensione, timeout obbligatorio. TLS resta quello di default di .NET.
/// </summary>
public static class NetworkPolicy
{
    public const int DefaultMaxResponseBytes = 4 * 1024 * 1024;
    public const string UserAgent = "HWWidgetNext/2.0";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    public static HttpClient CreateClient(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        HttpMessageHandler inner = handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 4,
        };
        var client = new HttpClient(inner, disposeHandler: handler is null)
        {
            Timeout = timeout ?? DefaultTimeout,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    public static void EnsureEndpoint(Uri uri, params string[] allowedHosts)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Sono ammessi solo endpoint HTTPS assoluti.");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("Credenziali nell'URL non ammesse.");
        if (uri.IsDefaultPort == false)
            throw new InvalidOperationException("Porta non predefinita non ammessa.");
        if (uri.Fragment.Length > 0)
            throw new InvalidOperationException("Frammento nell'URL non ammesso.");
        if (allowedHosts.Length == 0 || !allowedHosts.Any(h => string.Equals(h, uri.Host, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Host non consentito: " + uri.Host);
    }

    public static Uri Https(string url) => new(url, UriKind.Absolute);

    public static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Content.Headers.ContentLength is long declared && declared > maxBytes)
            throw new InvalidDataException($"Risposta troppo grande ({declared} byte).");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int total = 0;
        while (true)
        {
            int n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
            if (total > maxBytes) throw new InvalidDataException("Risposta oltre il limite consentito.");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    public static async Task<string> ReadStringLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct = default) =>
        System.Text.Encoding.UTF8.GetString(await ReadLimitedAsync(response, maxBytes, ct).ConfigureAwait(false));

    public static async Task<HttpResponseMessage> SendGetAsync(HttpClient client, Uri uri, string[] allowedHosts,
        IReadOnlyDictionary<string, string>? headers = null, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead,
        CancellationToken ct = default)
    {
        EnsureEndpoint(uri, allowedHosts);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (headers != null)
            foreach (var kv in headers)
                request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        // Nessun redirect automatico: un 3xx è un errore, non un salto di host.
        return await client.SendAsync(request, completion, ct).ConfigureAwait(false);
    }
}

public sealed class RedactedException : Exception
{
    public RedactedException(string message) : base(message) { }
    public RedactedException(string message, Exception inner) : base(message, inner) { }
}
