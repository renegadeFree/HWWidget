using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HWWidgetNext.Security;

/// <summary>
/// Manifest di aggiornamento schema 1. La firma ECDSA P-256/SHA-256 (IEEE P1363, base64)
/// copre <see cref="CanonicalBytes"/>, cioè la forma testuale deterministica documentata
/// sul metodo; il campo <c>signature</c> non fa parte della forma canonica.
/// </summary>
public sealed class UpdateManifest
{
    public const string CanonicalDomain = "HWWidgetNext.UpdateManifest.v1";

    [JsonPropertyName("schema")] public int Schema { get; init; } = UpdatePolicy.SchemaVersion;
    [JsonPropertyName("version")] public string Version { get; init; } = "";
    [JsonPropertyName("tag")] public string Tag { get; init; } = "";
    [JsonPropertyName("assetName")] public string AssetName { get; init; } = "";
    [JsonPropertyName("assetUrl")] public string AssetUrl { get; init; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; init; } = "";
    [JsonPropertyName("size")] public long Size { get; init; }
    [JsonPropertyName("publishedAt")] public string PublishedAt { get; init; } = "";
    [JsonPropertyName("notes")] public string? Notes { get; init; }
    [JsonPropertyName("signature")] public string? Signature { get; init; }

    /// <summary>
    /// Forma canonica firmata e verificata (UTF-8 senza BOM, newline LF, campi in ordine fisso,
    /// una riga per campo, compreso un LF finale):
    /// <code>
    /// HWWidgetNext.UpdateManifest.v1
    /// schema=1
    /// version=&lt;x.y.z o x.y.z.w, forma canonica di System.Version&gt;
    /// tag=&lt;version oppure "v"+version&gt;
    /// assetName=HWWidgetNextSetup.exe
    /// assetUrl=&lt;URI https assoluto normalizzato&gt;
    /// sha256=&lt;64 hex minuscoli&gt;
    /// size=&lt;intero decimale invariante&gt;
    /// publishedAt=&lt;yyyy-MM-ddTHH:mm:ssZ UTC&gt;
    /// notes=&lt;base64 UTF-8 di notes, vuoto se assente&gt;
    /// </code>
    /// La firma è ECDSA P-256 SHA-256 in formato IEEE P1363 (64 byte) codificata in base64 standard.
    /// </summary>
    public byte[] CanonicalBytes()
    {
        var normalized = UpdateCodec.Normalize(this, out string error)
            ?? throw new InvalidOperationException("Manifest non normalizzabile: " + error);
        return UpdateCodec.CanonicalBytesCore(normalized);
    }

    /// <summary>Serializza il manifest (normalizzato) in JSON leggibile; la firma è inclusa se presente.</summary>
    public string ToJson()
    {
        var normalized = UpdateCodec.Normalize(this, out string error)
            ?? throw new InvalidOperationException("Manifest non normalizzabile: " + error);
        return JsonSerializer.Serialize(normalized, UpdateCodec.JsonOptions);
    }

    public static UpdateManifest Create(
        string version, string tag, string assetName, string assetUrl, string sha256,
        long size, DateTimeOffset publishedAt, string? notes = null)
    {
        var raw = new UpdateManifest
        {
            Schema = UpdatePolicy.SchemaVersion,
            Version = version ?? "",
            Tag = tag ?? "",
            AssetName = assetName ?? "",
            AssetUrl = assetUrl ?? "",
            Sha256 = sha256 ?? "",
            Size = size,
            PublishedAt = publishedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            Notes = string.IsNullOrEmpty(notes) ? null : notes,
        };
        return UpdateCodec.Normalize(raw, out string error) ?? throw new ArgumentException(error);
    }

    public static UpdateManifest CreateSigned(
        string version, string tag, string assetName, string assetUrl, string sha256,
        long size, DateTimeOffset publishedAt, ECDsa signingKey) =>
        CreateSigned(version, tag, assetName, assetUrl, sha256, size, publishedAt, null, signingKey);

    public static UpdateManifest CreateSigned(
        string version, string tag, string assetName, string assetUrl, string sha256,
        long size, DateTimeOffset publishedAt, string? notes, ECDsa signingKey) =>
        Sign(Create(version, tag, assetName, assetUrl, sha256, size, publishedAt, notes), signingKey);

    /// <summary>Firma un manifest valido e restituisce una copia normalizzata con la firma impostata.</summary>
    public static UpdateManifest Sign(UpdateManifest manifest, ECDsa signingKey)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(signingKey);
        var normalized = UpdateCodec.Normalize(manifest, out string error)
            ?? throw new ArgumentException("Manifest non valido: " + error, nameof(manifest));
        UpdateCrypto.EnsureP256PrivateKey(signingKey);
        byte[] canonical = UpdateCodec.CanonicalBytesCore(normalized);
        byte[] signature = signingKey.SignData(canonical, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (signature.Length != 64)
            throw new CryptographicException("Firma ECDSA P-256 di lunghezza inattesa.");
        return normalized.WithSignature(Convert.ToBase64String(signature));
    }

    internal UpdateManifest WithSignature(string? signature) => new()
    {
        Schema = Schema,
        Version = Version,
        Tag = Tag,
        AssetName = AssetName,
        AssetUrl = AssetUrl,
        Sha256 = Sha256,
        Size = Size,
        PublishedAt = PublishedAt,
        Notes = Notes,
        Signature = signature,
    };
}

internal static class UpdateCodec
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Valida e normalizza i campi del manifest (non richiede la firma).</summary>
    internal static UpdateManifest? Normalize(UpdateManifest? raw, out string error)
    {
        error = "";
        if (raw is null)
        {
            error = "manifest mancante.";
            return null;
        }
        if (raw.Schema != UpdatePolicy.SchemaVersion)
        {
            error = $"schema non supportato (atteso {UpdatePolicy.SchemaVersion}).";
            return null;
        }
        if (!TryNormalizeManifestVersion(raw.Version, out _, out string versionText, out string versionError))
        {
            error = "version non valida: " + versionError;
            return null;
        }
        string tag = raw.Tag ?? "";
        if (!tag.Equals(versionText, StringComparison.Ordinal) && !tag.Equals("v" + versionText, StringComparison.Ordinal))
        {
            error = "tag non coerente con version (atteso \"" + versionText + "\" o \"v" + versionText + "\").";
            return null;
        }
        if (!string.Equals(raw.AssetName, UpdatePolicy.ExpectedAssetName, StringComparison.Ordinal))
        {
            error = "assetName non consentito (atteso " + UpdatePolicy.ExpectedAssetName + ").";
            return null;
        }
        if (!UpdatePolicy.TryValidateHttpsUriSyntax(raw.AssetUrl, out var assetUri, out string urlError))
        {
            error = "assetUrl non valido: " + urlError;
            return null;
        }
        string sha = raw.Sha256 ?? "";
        if (sha.Length != 64)
        {
            error = "sha256 deve contenere esattamente 64 cifre esadecimali.";
            return null;
        }
        foreach (char c in sha)
        {
            if (!Uri.IsHexDigit(c))
            {
                error = "sha256 deve contenere esattamente 64 cifre esadecimali.";
                return null;
            }
        }
        if (raw.Size < UpdatePolicy.MinAssetBytes || raw.Size > UpdatePolicy.MaxAssetBytes)
        {
            error = $"size fuori intervallo consentito ({UpdatePolicy.MinAssetBytes}..{UpdatePolicy.MaxAssetBytes} byte).";
            return null;
        }
        if (!UpdatePolicy.TryParsePublishedAtUtc(raw.PublishedAt, out _, out string publishedCanonical, out string dateError))
        {
            error = "publishedAt non valido: " + dateError;
            return null;
        }
        string? notes = raw.Notes;
        if (notes is { Length: > UpdatePolicy.MaxNotesChars })
        {
            error = "notes troppo lungo.";
            return null;
        }
        if (string.IsNullOrEmpty(notes)) notes = null;
        return new UpdateManifest
        {
            Schema = UpdatePolicy.SchemaVersion,
            Version = versionText,
            Tag = tag,
            AssetName = UpdatePolicy.ExpectedAssetName,
            AssetUrl = assetUri!.AbsoluteUri,
            Sha256 = sha.ToLowerInvariant(),
            Size = raw.Size,
            PublishedAt = publishedCanonical,
            Notes = notes,
            Signature = raw.Signature,
        };
    }

    internal static byte[] CanonicalBytesCore(UpdateManifest normalized)
    {
        var sb = new StringBuilder(512);
        sb.Append(UpdateManifest.CanonicalDomain).Append('\n');
        sb.Append("schema=").Append(normalized.Schema.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("version=").Append(normalized.Version).Append('\n');
        sb.Append("tag=").Append(normalized.Tag).Append('\n');
        sb.Append("assetName=").Append(normalized.AssetName).Append('\n');
        sb.Append("assetUrl=").Append(normalized.AssetUrl).Append('\n');
        sb.Append("sha256=").Append(normalized.Sha256).Append('\n');
        sb.Append("size=").Append(normalized.Size.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("publishedAt=").Append(normalized.PublishedAt).Append('\n');
        sb.Append("notes=").Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(normalized.Notes ?? ""))).Append('\n');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    internal static bool TryNormalizeManifestVersion(string? raw, out Version version, out string canonical, out string error)
    {
        version = new Version(0, 0, 0);
        canonical = "";
        error = "";
        if (string.IsNullOrWhiteSpace(raw) || !Version.TryParse(raw, out var parsed)
            || parsed.Major < 0 || parsed.Minor < 0 || parsed.Build < 0)
        {
            error = "attesa una versione x.y.z o x.y.z.w.";
            return false;
        }
        canonical = parsed.ToString();
        if (!string.Equals(raw, canonical, StringComparison.Ordinal))
        {
            error = "usare la forma canonica x.y.z o x.y.z.w senza zeri iniziali o spazi.";
            return false;
        }
        version = parsed;
        return true;
    }

    /// <summary>Confronto anti-downgrade: i componenti mancanti valgono 0 (2.0.0 == 2.0.0.0).</summary>
    internal static Version NormalizeForCompare(Version? version)
    {
        if (version is null) return new Version(0, 0, 0, 0);
        return new Version(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));
    }
}

internal static class UpdateCrypto
{
    /// <summary>Importa esclusivamente un singolo blocco SPKI "PUBLIC KEY" ECDSA P-256.</summary>
    internal static bool TryImportPublicKeyP256(string? pem, out byte[] spki, out string error)
    {
        spki = Array.Empty<byte>();
        error = "";
        if (string.IsNullOrWhiteSpace(pem))
        {
            error = "chiave pubblica mancante.";
            return false;
        }
        ReadOnlySpan<char> text = pem.AsSpan().Trim();
        if (!PemEncoding.TryFind(text, out PemFields fields))
        {
            error = "PEM non valido.";
            return false;
        }
        if (!text[fields.Label].SequenceEqual("PUBLIC KEY".AsSpan()))
        {
            error = "atteso un blocco SPKI 'PUBLIC KEY'.";
            return false;
        }
        if (text[..fields.Location.Start.Value].Trim().Length != 0
            || text[fields.Location.End.Value..].Trim().Length != 0)
        {
            error = "sono ammessi un solo blocco PEM e nessun testo aggiuntivo.";
            return false;
        }
        byte[] der;
        try
        {
            der = Convert.FromBase64String(text[fields.Base64Data].ToString());
        }
        catch (FormatException)
        {
            error = "base64 non valido.";
            return false;
        }
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(der, out int read);
            if (read != der.Length || !IsP256(key))
            {
                error = "la chiave deve essere ECDSA P-256.";
                return false;
            }
            spki = key.ExportSubjectPublicKeyInfo();
            return true;
        }
        catch (CryptographicException)
        {
            error = "chiave pubblica non valida.";
            return false;
        }
        catch (PlatformNotSupportedException)
        {
            error = "algoritmo ECDSA non disponibile.";
            return false;
        }
    }

    internal static bool VerifyP256(byte[] spki, ReadOnlySpan<byte> data, byte[] signature)
    {
        if (signature.Length != 64) return false;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out int read);
        if (read != spki.Length) return false;
        return key.VerifyData(data, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    internal static void EnsureP256PrivateKey(ECDsa key)
    {
        if (!IsP256(key))
            throw new CryptographicException("La chiave di firma deve essere ECDSA P-256.");
        try
        {
            ECParameters parameters = key.ExportParameters(includePrivateParameters: true);
            if (parameters.D is null || parameters.D.Length == 0 || parameters.Q.X is null || parameters.Q.Y is null)
                throw new CryptographicException("La chiave privata ECDSA P-256 non contiene la parte privata.");
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("La chiave privata ECDSA P-256 non è valida: " + ex.Message, ex);
        }
    }

    private static bool IsP256(ECDsa key)
    {
        if (key.KeySize != 256) return false;
        try
        {
            ECParameters parameters = key.ExportParameters(includePrivateParameters: false);
            return parameters.Curve.IsNamed
                && string.Equals(parameters.Curve.Oid?.Value, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
