using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace HWWidgetNext.Security;

/// <summary>
/// Canale aggiornamenti: controllo del feed firmato, download vincolato all'allowlist con
/// verifica incrementale SHA-256/dimensione e avvio diretto dell'installer (niente shell,
/// niente aggiornamento silenzioso). Se la build non incorpora feed e chiave pubblica
/// valide il servizio è spento e non esegue alcuna richiesta.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly UpdateBuildOptions _options;
    private readonly Version _currentVersion;
    private readonly HttpClient _client;
    private readonly UpdateVerifier? _verifier;
    private readonly string _configError;
    private bool _disposed;

    public UpdateService(AppPaths paths, UpdateBuildOptions? options = null,
        HttpMessageHandler? handler = null, Version? currentVersion = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _options = options ?? UpdateBuildOptions.FromAssembly();
        // La versione dell'app vive nell'assembly Core (2.0.0), indipendente dall'host
        // che la invoca (app, test o tool): usare l'entry assembly darebbe 1.0.0 nei test.
        _currentVersion = currentVersion
            ?? typeof(UpdateService).Assembly.GetName().Version
            ?? new Version(2, 0, 0, 0);
        // Timeout lungo per il download (fino a 400 MB); il controllo del feed applica
        // comunque un limite di 20 s tramite un CTS collegato.
        _client = NetworkPolicy.CreateClient(handler, TimeSpan.FromMinutes(15));
        if (_options.IsConfigured && _options.FeedUri is not null)
        {
            try
            {
                _verifier = new UpdateVerifier(_options.PublicKeyPem);
                _configError = "";
            }
            catch (Exception)
            {
                _configError = "Canale aggiornamenti non configurato: chiave pubblica non valida.";
            }
        }
        else
        {
            _configError = string.IsNullOrWhiteSpace(_options.ConfigError)
                ? "Canale aggiornamenti non configurato."
                : _options.ConfigError;
        }
    }

    public bool IsConfigured => _verifier is not null && _options.FeedUri is not null;
    public string ConfigError => _configError;
    public Version CurrentVersion => _currentVersion;
    public string CurrentText
    {
        get
        {
            Version v = UpdateCodec.NormalizeForCompare(_currentVersion);
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    /// <summary>
    /// Scarica il feed (max 64 KB, timeout 20 s, redirect manuali max 3), verifica il
    /// manifest e restituisce l'eventuale aggiornamento. Non lancia per errori ordinari:
    /// restituisce <see cref="UpdateCheckResult"/> con <c>Ok=false</c> e messaggio chiaro.
    /// La cancellazione richiesta dal chiamante viene propagata.
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (!IsConfigured || _verifier is null || _options.FeedUri is null)
            return UpdateCheckResult.Failure(ConfigError);

        Uri feedUri = _options.FeedUri;
        string[] allowedHosts = UpdatePolicy.GetAllowedHosts(feedUri);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(NetworkPolicy.DefaultTimeout);
        try
        {
            using HttpResponseMessage response = await SendGetWithRedirectsAsync(feedUri, allowedHosts, timeoutCts.Token)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                return UpdateCheckResult.Failure($"Il feed aggiornamenti ha risposto HTTP {(int)response.StatusCode}.");

            byte[] manifestBytes;
            try
            {
                manifestBytes = await NetworkPolicy.ReadLimitedAsync(response, UpdatePolicy.MaxManifestBytes, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                return UpdateCheckResult.Failure("Manifest del feed non valido: " + ex.Message);
            }

            UpdateVerification verification = _verifier.Verify(manifestBytes, _currentVersion, feedUri);
            if (!verification.Ok || verification.Update is null)
            {
                string error = string.IsNullOrWhiteSpace(verification.Error) ? "Manifest non valido." : verification.Error;
                return UpdateCheckResult.Failure(error);
            }
            return UpdateCheckResult.Success(verification.Update);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return UpdateCheckResult.Failure("Timeout durante il controllo aggiornamenti.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return UpdateCheckResult.Failure("Controllo aggiornamenti non riuscito: " + ex.Message);
        }
    }

    /// <summary>
    /// Scarica l'asset in una directory casuale sotto <see cref="AppPaths.UpdateDir"/>,
    /// con file esclusivo, limite dimensione, SHA-256 incrementale e cleanup completo in
    /// caso di errore o cancellazione. Restituisce il percorso del file verificato.
    /// </summary>
    public async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (!IsConfigured)
            throw new InvalidOperationException(ConfigError);
        ArgumentNullException.ThrowIfNull(info);
        if (info.FeedUri is null)
            throw new InvalidOperationException("Feed dell'aggiornamento non valido: URL mancante.");
        if (!UpdatePolicy.TryValidateFeedUri(info.FeedUri.OriginalString, out var feedUri, out string feedError))
            throw new InvalidOperationException("Feed dell'aggiornamento non valido: " + feedError);
        if (_options.FeedUri is null || !string.Equals(feedUri!.AbsoluteUri, _options.FeedUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("L'aggiornamento non proviene dal feed configurato.");
        if (!UpdatePolicy.TryValidateAssetUri(info.AssetUrl, feedUri, out var assetUri, out string assetError))
            throw new InvalidOperationException("URL dell'asset non consentito: " + assetError);
        if (!string.Equals(info.AssetName, UpdatePolicy.ExpectedAssetName, StringComparison.Ordinal))
            throw new InvalidOperationException("Nome dell'asset non consentito.");
        if (info.Size < UpdatePolicy.MinAssetBytes || info.Size > UpdatePolicy.MaxAssetBytes)
            throw new InvalidOperationException("Dimensione dell'asset fuori dall'intervallo consentito.");
        if (!IsHex64(info.Sha256))
            throw new InvalidOperationException("Hash SHA-256 dell'asset non valido.");
        string expectedSha = info.Sha256.ToLowerInvariant();
        string[] allowedHosts = UpdatePolicy.GetAllowedHosts(feedUri!);

        string updateRoot = Path.GetFullPath(_paths.UpdateDir);
        string? runDir = null;
        string? filePath = null;
        try
        {
            using HttpResponseMessage response = await SendGetWithRedirectsAsync(assetUri!, allowedHosts, ct)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidOperationException($"Download dell'installer non riuscito: HTTP {(int)response.StatusCode}.");
            long? declared = response.Content.Headers.ContentLength;
            if (declared.HasValue && (declared.Value < 0 || declared.Value != info.Size))
            {
                throw new InvalidDataException(
                    $"Content-Length {declared.Value} non coerente con la dimensione firmata {info.Size}.");
            }

            Directory.CreateDirectory(updateRoot);
            runDir = Path.Combine(updateRoot, "run-" + Guid.NewGuid().ToString("N"));
            if (!IsContained(updateRoot, runDir))
                throw new InvalidOperationException("Cartella di download fuori dalla directory aggiornamenti.");
            if (Directory.Exists(runDir))
                throw new IOException("Collisione nella directory di download.");
            Directory.CreateDirectory(runDir);
            filePath = Path.Combine(runDir, UpdatePolicy.ExpectedAssetName);
            if (!IsContained(runDir, filePath))
                throw new InvalidOperationException("Percorso del file di download non valido.");

            int lastPercent = -1;
            long lastTicks = 0;
            void Report(long done, bool force)
            {
                if (progress is null) return;
                int percent = info.Size <= 0 ? 100 : (int)Math.Clamp(done * 100 / info.Size, 0, 100);
                long now = Stopwatch.GetTimestamp();
                if (percent <= lastPercent) return;
                if (!force && percent < 100 && now - lastTicks < Stopwatch.Frequency / 10) return;
                lastPercent = percent;
                lastTicks = now;
                progress.Report(info.Size <= 0 ? 1.0 : Math.Clamp((double)done / info.Size, 0.0, 1.0));
            }

            await using (var fs = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             81920, FileOptions.Asynchronous | FileOptions.WriteThrough | FileOptions.SequentialScan))
            {
                await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[81920];
                long written = 0;
                Report(0, force: true);
                while (true)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    if (n > info.Size - written)
                        throw new InvalidDataException($"Dimensione oltre il limite firmato ({info.Size} byte).");
                    hash.AppendData(buffer, 0, n);
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    written += n;
                    Report(written, force: false);
                }
                if (written != info.Size)
                    throw new InvalidDataException($"Dimensione non corrispondente: attesi {info.Size} byte, ricevuti {written}.");
                await fs.FlushAsync(ct).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
                byte[] actual = hash.GetHashAndReset();
                byte[] expected = Convert.FromHexString(expectedSha);
                if (actual.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(actual, expected))
                    throw new InvalidDataException("Hash SHA-256 del file scaricato non corrispondente: aggiornamento annullato.");
                Report(written, force: true);
            }
            return filePath!;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Cleanup(runDir, filePath);
            throw new TimeoutException("Timeout durante il download dell'aggiornamento.");
        }
        catch
        {
            Cleanup(runDir, filePath);
            throw;
        }
    }

    /// <summary>
    /// Avvia l'installer già verificato con esecuzione diretta (nessuna shell), passando
    /// <c>--update --wait-pid &lt;pid&gt;</c>. Accetta solo file esistenti col nome atteso
    /// dentro <see cref="AppPaths.UpdateDir"/>.
    /// </summary>
    public void LaunchInstaller(string path, int currentPid)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Percorso installer mancante.", nameof(path));
        if (currentPid <= 0) throw new ArgumentOutOfRangeException(nameof(currentPid), "PID corrente non valido.");
        string fullPath = Path.GetFullPath(path);
        string updateRoot = Path.GetFullPath(_paths.UpdateDir);
        if (!IsContained(updateRoot, fullPath))
            throw new InvalidOperationException("L'installer deve trovarsi nella directory aggiornamenti dell'app.");
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Installer non trovato.", fullPath);
        if (!string.Equals(Path.GetFileName(fullPath), UpdatePolicy.ExpectedAssetName, StringComparison.Ordinal))
            throw new InvalidOperationException("Nome dell'installer non valido.");

        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            WorkingDirectory = Path.GetDirectoryName(fullPath) ?? updateRoot,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("--update");
        startInfo.ArgumentList.Add("--wait-pid");
        startInfo.ArgumentList.Add(currentPid.ToString(CultureInfo.InvariantCulture));
        Process? process = Process.Start(startInfo);
        if (process is null)
            throw new InvalidOperationException("Avvio dell'installer non riuscito.");
        process.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _client.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<HttpResponseMessage> SendGetWithRedirectsAsync(Uri initialUri,
        string[] allowedHosts, CancellationToken ct)
    {
        Uri current = initialUri;
        for (int redirects = 0; ; redirects++)
        {
            ct.ThrowIfCancellationRequested();
            if (!UpdatePolicy.TryValidateAllowedUri(current, allowedHosts, out string currentError))
                throw new InvalidOperationException("URL non consentito: " + currentError);
            HttpResponseMessage response = await NetworkPolicy.SendGetAsync(_client, current, allowedHosts,
                completion: HttpCompletionOption.ResponseHeadersRead, ct: ct).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                Uri? location = response.Headers.Location;
                if (location is null)
                {
                    response.Dispose();
                    throw new InvalidDataException($"Redirect HTTP {status} senza header Location.");
                }
                if (redirects >= UpdatePolicy.MaxRedirects)
                {
                    response.Dispose();
                    throw new InvalidDataException($"Troppi redirect (massimo {UpdatePolicy.MaxRedirects}).");
                }
                Uri? next;
                try
                {
                    next = location.IsAbsoluteUri ? location : new Uri(current, location);
                }
                catch (UriFormatException)
                {
                    response.Dispose();
                    throw new InvalidDataException("Location del redirect non valida.");
                }
                response.Dispose();
                if (!UpdatePolicy.TryValidateAllowedUri(next, allowedHosts, out string redirectError))
                    throw new InvalidOperationException("Redirect non consentito: " + redirectError);
                current = next;
                continue;
            }
            if (status >= 300 && status <= 399)
            {
                response.Dispose();
                throw new InvalidDataException($"Redirect HTTP {status} senza Location o non supportato.");
            }
            return response;
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private static bool IsHex64(string? value)
    {
        if (value is null || value.Length != 64) return false;
        foreach (char c in value)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    private static bool IsContained(string root, string path)
    {
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(path);
        return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
    }

    private static void Cleanup(string? runDir, string? filePath)
    {
        try { if (filePath is not null && File.Exists(filePath)) File.Delete(filePath); } catch { }
        try { if (runDir is not null && Directory.Exists(runDir)) Directory.Delete(runDir, recursive: true); } catch { }
    }
}
