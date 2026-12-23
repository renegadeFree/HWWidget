using System;
using System.Collections.Generic;
using System.Reflection;

namespace HWWidgetNext.Security;

/// <summary>Dati di un aggiornamento già verificato (firma, campi e allowlist host).</summary>
public sealed class UpdateInfo
{
    public Version Version { get; init; } = new(0, 0, 0);
    public string Tag { get; init; } = "";
    public string AssetName { get; init; } = "";
    public string AssetUrl { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public long Size { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    public string Notes { get; init; } = "";
    public string Signature { get; init; } = "";

    /// <summary>Feed da cui il manifest è stato verificato; definisce l'allowlist per il download.</summary>
    public Uri? FeedUri { get; init; }
}

public sealed record UpdateVerification(bool Ok, string Error, UpdateInfo? Update);

public sealed class UpdateCheckResult
{
    public bool Ok { get; init; }
    public bool UpdateAvailable => Ok && Update is not null;
    public string Error { get; init; } = "";
    public string Message { get; init; } = "";
    public UpdateInfo? Update { get; init; }

    internal static UpdateCheckResult Success(UpdateInfo update) => new()
    {
        Ok = true,
        Update = update,
        Message = $"Aggiornamento {update.Version} disponibile ({update.Tag}).",
    };

    internal static UpdateCheckResult Failure(string error, string? message = null) => new()
    {
        Ok = false,
        Error = string.IsNullOrWhiteSpace(error) ? "Controllo aggiornamenti non riuscito." : error,
        Message = string.IsNullOrWhiteSpace(message)
            ? (string.IsNullOrWhiteSpace(error) ? "Controllo aggiornamenti non riuscito." : error)
            : message,
    };
}

/// <summary>
/// Configurazione del canale aggiornamenti incorporata nella build tramite
/// <see cref="AssemblyMetadataAttribute"/> (<c>UpdateFeedUrl</c>, <c>UpdatePublicKeyPem</c>).
/// Senza entrambi i valori validi il canale resta spento e non viene fatta alcuna richiesta.
/// </summary>
public sealed class UpdateBuildOptions
{
    public string FeedUrl { get; }
    public Uri? FeedUri { get; }
    public string PublicKeyPem { get; }
    public bool IsConfigured { get; }
    public string ConfigError { get; }

    public UpdateBuildOptions(string? feedUrl, string? publicKeyPem) : this(feedUrl, publicKeyPem, metadataConflict: false)
    {
    }

    private UpdateBuildOptions(string? feedUrl, string? publicKeyPem, bool metadataConflict)
    {
        if (metadataConflict)
        {
            FeedUrl = "";
            FeedUri = null;
            PublicKeyPem = "";
            IsConfigured = false;
            ConfigError = "Canale aggiornamenti non configurato: metadata UpdateFeedUrl/UpdatePublicKeyPem duplicati e contraddittori.";
            return;
        }
        var problems = new List<string>();
        string rawFeed = feedUrl?.Trim() ?? "";
        string rawKey = publicKeyPem?.Trim() ?? "";
        Uri? parsedFeed = null;
        if (rawFeed.Length == 0)
        {
            problems.Add("UpdateFeedUrl mancante");
        }
        else if (!UpdatePolicy.TryValidateFeedUri(rawFeed, out parsedFeed, out string feedError))
        {
            problems.Add("UpdateFeedUrl non valido: " + feedError);
        }
        if (rawKey.Length == 0)
        {
            problems.Add("UpdatePublicKeyPem mancante");
        }
        else if (!UpdateCrypto.TryImportPublicKeyP256(rawKey, out _, out string keyError))
        {
            problems.Add("UpdatePublicKeyPem non valida: " + keyError);
        }

        FeedUri = parsedFeed;
        FeedUrl = parsedFeed?.AbsoluteUri ?? rawFeed;
        PublicKeyPem = rawKey;
        IsConfigured = problems.Count == 0 && parsedFeed is not null;
        ConfigError = IsConfigured
            ? ""
            : "Canale aggiornamenti non configurato: " + string.Join("; ", problems) + ".";
    }

    public static UpdateBuildOptions Create(string? feedUrl, string? publicKeyPem) =>
        new(feedUrl, publicKeyPem);

    /// <summary>Legge i metadata dall'assembly Core (dove vive questo tipo).</summary>
    public static UpdateBuildOptions FromAssembly()
    {
        string? feed = null;
        string? key = null;
        bool duplicateConflict = false;
        foreach (var attr in typeof(UpdateBuildOptions).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(attr.Key, "UpdateFeedUrl", StringComparison.Ordinal))
            {
                if (feed is not null && !string.Equals(feed, attr.Value, StringComparison.Ordinal)) duplicateConflict = true;
                feed = attr.Value;
            }
            else if (string.Equals(attr.Key, "UpdatePublicKeyPem", StringComparison.Ordinal))
            {
                if (key is not null && !string.Equals(key, attr.Value, StringComparison.Ordinal)) duplicateConflict = true;
                key = attr.Value;
            }
        }
        if (duplicateConflict)
            return new UpdateBuildOptions(null, null, metadataConflict: true);
        return new UpdateBuildOptions(feed, key);
    }
}
