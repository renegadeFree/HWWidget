using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;

namespace HWWidgetNext.Security;

/// <summary>
/// Regole comuni a firmatario, verifier, servizio di download e strumento di release.
/// Un solo posto decide cosa è un URL di feed/asset valido, quali host sono ammessi e
/// quali limiti si applicano al manifest e all'installer.
/// </summary>
public static class UpdatePolicy
{
    public const int SchemaVersion = 1;
    public const string ExpectedAssetName = "HWWidgetNextSetup.exe";
    public const int MaxManifestBytes = 64 * 1024;
    public const long MinAssetBytes = 5L * 1024 * 1024;
    public const long MaxAssetBytes = 400L * 1024 * 1024;
    public const int MaxRedirects = 3;
    public const int MaxUrlLength = 4096;
    public const int MaxNotesChars = 16_000;

    private static readonly string[] GitHubReleaseHosts =
    {
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
    };

    /// <summary>Valida un feed HTTPS: niente userinfo, porta, frammento, IP literal o localhost.</summary>
    public static bool TryValidateFeedUri(string? url, out Uri? feedUri, out string error) =>
        TryCreateHttpsUri(url, out feedUri, out error);

    /// <summary>Validazione sintattica di un URL HTTPS, senza allowlist (usata dal manifest firmato).</summary>
    internal static bool TryValidateHttpsUriSyntax(string? url, out Uri? uri, out string error) =>
        TryCreateHttpsUri(url, out uri, out error);

    /// <summary>Valida l'URL dell'asset contro la allowlist derivata dal feed.</summary>
    public static bool TryValidateAssetUri(string? assetUrl, Uri feedUri, out Uri? assetUri, out string error)
    {
        assetUri = null;
        if (feedUri is null)
        {
            error = "URL del feed mancante.";
            return false;
        }
        if (!TryValidateFeedUri(feedUri.AbsoluteUri, out var validatedFeed, out error))
            return false;
        if (!TryCreateHttpsUri(assetUrl, out var candidate, out error))
            return false;
        var allowed = GetAllowedHosts(validatedFeed!);
        if (!IsHostAllowed(candidate!.Host, allowed))
        {
            error = "Host dell'asset non consentito: " + candidate.Host;
            return false;
        }
        assetUri = candidate;
        return true;
    }

    /// <summary>Allowlist: sempre il solo host del feed; per feed GitHub anche gli host degli asset release.</summary>
    public static string[] GetAllowedHosts(Uri feedUri)
    {
        ArgumentNullException.ThrowIfNull(feedUri);
        var hosts = new List<string> { feedUri.Host.ToLowerInvariant() };
        if (IsGitHubFeedHost(feedUri.Host))
        {
            foreach (string host in GitHubReleaseHosts)
                if (!Contains(hosts, host)) hosts.Add(host);
        }
        return hosts.ToArray();
    }

    public static bool IsGitHubFeedHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsHostAllowed(string? host, IReadOnlyCollection<string>? allowedHosts)
    {
        if (string.IsNullOrEmpty(host) || allowedHosts is null) return false;
        foreach (string allowed in allowedHosts)
            if (string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Valida un URI già risolto (usato per l'URL iniziale e per ogni hop di redirect).</summary>
    public static bool TryValidateAllowedUri(Uri? uri, IReadOnlyCollection<string>? allowedHosts, out string error)
    {
        if (uri is null)
        {
            error = "URL mancante.";
            return false;
        }
        if (!ValidateUriObject(uri, out error))
            return false;
        if (!IsHostAllowed(uri.Host, allowedHosts))
        {
            error = "Host non consentito: " + uri.Host;
            return false;
        }
        return true;
    }

    /// <summary>
    /// ISO-8601 UTC; restituisce il valore e la forma canonica usata nella firma
    /// (secondi interi, suffisso Z).
    /// </summary>
    public static bool TryParsePublishedAtUtc(string? raw, out DateTimeOffset value, out string canonical, out string error)
    {
        value = default;
        canonical = "";
        error = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "publishedAt mancante.";
            return false;
        }
        string s = raw.Trim();
        bool hasUtcDesignator = s.EndsWith("Z", StringComparison.OrdinalIgnoreCase)
            || s.EndsWith("+00:00", StringComparison.Ordinal)
            || s.EndsWith("+0000", StringComparison.Ordinal);
        if (!hasUtcDesignator || !DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsed) || parsed.Offset != TimeSpan.Zero)
        {
            error = "publishedAt deve essere una data ISO-8601 UTC valida (suffisso Z o +00:00).";
            return false;
        }
        value = parsed.ToUniversalTime();
        canonical = value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryCreateHttpsUri(string? raw, out Uri? uri, out string error)
    {
        uri = null;
        error = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "URL mancante.";
            return false;
        }
        string s = raw.Trim();
        if (s.Length > MaxUrlLength)
        {
            error = "URL troppo lungo.";
            return false;
        }
        foreach (char c in s)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                error = "URL contiene spazi o caratteri di controllo.";
                return false;
            }
        }
        if (!Uri.TryCreate(s, UriKind.Absolute, out var parsed))
        {
            error = "URL non valido.";
            return false;
        }
        if (!ValidateUriObject(parsed, out error))
            return false;
        uri = parsed;
        return true;
    }

    private static bool ValidateUriObject(Uri uri, out string error)
    {
        error = "";
        if (!uri.IsAbsoluteUri)
        {
            error = "URL non assoluto.";
            return false;
        }
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Sono ammessi solo URL HTTPS.";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "Credenziali nell'URL non ammesse.";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            error = "Frammento nell'URL non ammesso.";
            return false;
        }
        if (!uri.IsDefaultPort || HasExplicitPort(uri))
        {
            error = "Porta esplicita nell'URL non ammessa.";
            return false;
        }
        string host = uri.Host;
        if (string.IsNullOrEmpty(host))
        {
            error = "Host mancante.";
            return false;
        }
        if (host.EndsWith('.'))
        {
            error = "Host con punto finale non ammesso.";
            return false;
        }
        string bare = host.Trim('[', ']');
        bool numericOnly = true;
        foreach (char c in bare)
        {
            if (!(char.IsDigit(c) || c == '.' || c == 'x' || c == 'X'))
            {
                numericOnly = false;
                break;
            }
        }
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            || IPAddress.TryParse(bare, out _)
            || numericOnly
            || Uri.CheckHostName(host) != UriHostNameType.Dns)
        {
            error = "Indirizzi IP letterali non ammessi.";
            return false;
        }
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            error = "Localhost non ammesso.";
            return false;
        }
        return true;
    }

    private static bool HasExplicitPort(Uri uri)
    {
        string s = uri.OriginalString;
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0) return true;
        int start = scheme + 3;
        int end = s.Length;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '/' || c == '?' || c == '#')
            {
                end = i;
                break;
            }
        }
        string authority = s[start..end];
        if (authority.StartsWith('['))
        {
            int close = authority.IndexOf(']');
            return close >= 0 && close + 1 < authority.Length && authority[close + 1] == ':';
        }
        return authority.Contains(':', StringComparison.Ordinal);
    }

    private static bool Contains(List<string> list, string value)
    {
        foreach (string item in list)
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
