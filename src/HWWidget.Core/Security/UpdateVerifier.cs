using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;

namespace HWWidgetNext.Security;

/// <summary>
/// Verifier fail-closed di un manifest di aggiornamento firmato ECDSA P-256/SHA-256.
/// Non esegue rete e non tocca file: riceve i byte del manifest, la versione corrente
/// e l'URI del feed (da cui deriva l'allowlist degli host).
/// </summary>
public sealed class UpdateVerifier
{
    private static readonly HashSet<string> AllowedFields = new(StringComparer.Ordinal)
    {
        "schema", "version", "tag", "assetName", "assetUrl", "sha256",
        "size", "publishedAt", "notes", "signature",
    };

    private readonly byte[] _publicKeySpki;

    public UpdateVerifier(string publicKeyPem)
    {
        if (!UpdateCrypto.TryImportPublicKeyP256(publicKeyPem, out byte[] spki, out string error))
            throw new ArgumentException("Chiave pubblica ECDSA P-256 non valida: " + error, nameof(publicKeyPem));
        _publicKeySpki = spki;
    }

    /// <summary>
    /// Verifica schema, tipi, campi, versione strettamente maggiore, coerenza tag/versione,
    /// nome asset, URL HTTPS e allowlist host, SHA-256, dimensione, data UTC e firma.
    /// Qualsiasi anomalia restituisce <c>Ok=false</c> con <c>Update=null</c>.
    /// </summary>
    public UpdateVerification Verify(ReadOnlySpan<byte> manifestBytes, Version currentVersion, Uri feedUri)
    {
        try
        {
            return VerifyCore(manifestBytes, currentVersion, feedUri);
        }
        catch (Exception ex)
        {
            return Fail("Manifest non valido: " + ex.Message);
        }
    }

    private UpdateVerification VerifyCore(ReadOnlySpan<byte> manifestBytes, Version currentVersion, Uri feedUri)
    {
        if (manifestBytes.Length == 0)
            return Fail("Manifest vuoto.");
        if (manifestBytes.Length > UpdatePolicy.MaxManifestBytes)
            return Fail($"Manifest troppo grande ({manifestBytes.Length} byte, massimo {UpdatePolicy.MaxManifestBytes}).");
        if (currentVersion is null)
            return Fail("Versione corrente non valida.");
        if (feedUri is null || !feedUri.IsAbsoluteUri
            || !UpdatePolicy.TryValidateFeedUri(feedUri.OriginalString, out var validatedFeed, out _))
        {
            return Fail("Feed non valido: " + (feedUri is null ? "URL mancante." : "URL non consentito."));
        }

        var jsonOptions = new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 4,
        };
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(manifestBytes.ToArray(), jsonOptions);
        }
        catch (JsonException)
        {
            return Fail("Manifest JSON malformato.");
        }
        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fail("Il manifest deve essere un oggetto JSON.");

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!AllowedFields.Contains(property.Name))
                    return Fail("Campo sconosciuto nel manifest: " + property.Name + ".");
                if (!fields.TryAdd(property.Name, property.Value))
                    return Fail("Campo duplicato nel manifest: " + property.Name + ".");
            }

            if (!TryGetRequiredString(fields, "version", out string versionText, out string fieldError)
                || !TryGetRequiredString(fields, "tag", out string tag, out fieldError)
                || !TryGetRequiredString(fields, "assetName", out string assetName, out fieldError)
                || !TryGetRequiredString(fields, "assetUrl", out string assetUrl, out fieldError)
                || !TryGetRequiredString(fields, "sha256", out string sha256, out fieldError)
                || !TryGetRequiredString(fields, "publishedAt", out string publishedAt, out fieldError)
                || !TryGetRequiredString(fields, "signature", out string signatureText, out fieldError))
            {
                return Fail(fieldError);
            }

            if (!fields.TryGetValue("schema", out JsonElement schemaElement)
                || schemaElement.ValueKind != JsonValueKind.Number
                || !schemaElement.TryGetInt32(out int schema))
            {
                return Fail("Campo schema mancante o non intero.");
            }
            if (schema != UpdatePolicy.SchemaVersion)
                return Fail($"Schema non supportato: {schema} (atteso {UpdatePolicy.SchemaVersion}).");

            if (!fields.TryGetValue("size", out JsonElement sizeElement)
                || sizeElement.ValueKind != JsonValueKind.Number
                || !sizeElement.TryGetInt64(out long size))
            {
                return Fail("Campo size mancante o non intero.");
            }

            string notes = "";
            if (fields.TryGetValue("notes", out JsonElement notesElement) && notesElement.ValueKind != JsonValueKind.Null)
            {
                if (notesElement.ValueKind != JsonValueKind.String)
                    return Fail("Campo notes non valido.");
                notes = notesElement.GetString() ?? "";
            }

            var raw = new UpdateManifest
            {
                Schema = schema,
                Version = versionText,
                Tag = tag,
                AssetName = assetName,
                AssetUrl = assetUrl,
                Sha256 = sha256,
                Size = size,
                PublishedAt = publishedAt,
                Notes = notes.Length == 0 ? null : notes,
                Signature = signatureText,
            };
            var normalized = UpdateCodec.Normalize(raw, out string normalizeError);
            if (normalized is null)
                return Fail("Manifest non valido: " + normalizeError);

            if (!UpdatePolicy.TryValidateAssetUri(normalized.AssetUrl, validatedFeed!, out var assetUri, out string assetError))
                return Fail("assetUrl non consentito: " + assetError);

            if (!UpdateCodec.TryNormalizeManifestVersion(normalized.Version, out Version manifestVersion, out _, out string versionError))
                return Fail("version non valida: " + versionError);
            Version currentComparable = UpdateCodec.NormalizeForCompare(currentVersion);
            Version manifestComparable = UpdateCodec.NormalizeForCompare(manifestVersion);
            if (manifestComparable.CompareTo(currentComparable) <= 0)
            {
                return Fail($"Nessun aggiornamento: la versione {normalized.Version} non è strettamente maggiore della versione corrente {currentVersion}.");
            }

            if (!TryDecodeSignature(normalized.Signature, out byte[] signature, out string signatureError))
                return Fail(signatureError);

            byte[] canonical = UpdateCodec.CanonicalBytesCore(normalized);
            bool authentic;
            try
            {
                authentic = UpdateCrypto.VerifyP256(_publicKeySpki, canonical, signature);
            }
            catch (CryptographicException)
            {
                authentic = false;
            }
            if (!authentic)
                return Fail("Firma ECDSA P-256 non valida: manifest non autentico o manomesso.");

            if (!UpdatePolicy.TryParsePublishedAtUtc(normalized.PublishedAt, out DateTimeOffset publishedAtUtc,
                    out _, out string dateError))
            {
                return Fail("publishedAt non valido: " + dateError);
            }

            var info = new UpdateInfo
            {
                Version = manifestVersion,
                Tag = normalized.Tag,
                AssetName = normalized.AssetName,
                AssetUrl = assetUri!.AbsoluteUri,
                Sha256 = normalized.Sha256,
                Size = normalized.Size,
                PublishedAt = publishedAtUtc,
                Notes = normalized.Notes ?? "",
                Signature = signatureText,
                FeedUri = validatedFeed,
            };
            return new UpdateVerification(true, "", info);
        }
    }

    private static bool TryGetRequiredString(Dictionary<string, JsonElement> fields, string name,
        out string value, out string error)
    {
        value = "";
        error = "";
        if (!fields.TryGetValue(name, out JsonElement element))
        {
            error = "Campo mancante nel manifest: " + name + ".";
            return false;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            error = "Campo non stringa nel manifest: " + name + ".";
            return false;
        }
        value = element.GetString() ?? "";
        if (value.Length == 0 && name != "publishedAt")
        {
            error = "Campo vuoto nel manifest: " + name + ".";
            return false;
        }
        return true;
    }

    private static bool TryDecodeSignature(string? signatureText, out byte[] signature, out string error)
    {
        signature = Array.Empty<byte>();
        error = "";
        if (string.IsNullOrEmpty(signatureText))
        {
            error = "Firma mancante.";
            return false;
        }
        try
        {
            byte[] decoded = Convert.FromBase64String(signatureText);
            if (decoded.Length != 64)
            {
                error = "Firma ECDSA P-256 non valida: attesi 64 byte in formato IEEE P1363.";
                return false;
            }
            if (!string.Equals(Convert.ToBase64String(decoded), signatureText, StringComparison.Ordinal))
            {
                error = "Firma ECDSA non in base64 canonico.";
                return false;
            }
            signature = decoded;
            return true;
        }
        catch (FormatException)
        {
            error = "Firma ECDSA non in base64 valido.";
            return false;
        }
    }

    private static UpdateVerification Fail(string error) =>
        new(false, string.IsNullOrWhiteSpace(error) ? "Manifest non valido." : error, null);
}
