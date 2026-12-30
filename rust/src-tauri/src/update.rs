//! Aggiornatore automatico firmato per `HWWidgetRs.exe`.
//!
//! Flusso: feed "latest release" (GitHub API) -> asset `update.json` -> verifica
//! della firma ECDSA P-256 (CNG `bcrypt.dll`, nessuna crate crypto) -> confronto
//! versione semver -> download dell'exe con redirect manuali e allowlist di host
//! -> verifica SHA-256/dimensione -> sostituzione dell'eseguibile e riavvio.
//!
//! La chiave privata di release sta in `%USERPROFILE%\.hwwidget\release-key.pem`
//! e NON e' nel repository: qui c'e' solo la chiave pubblica (X/Y sotto).

use crate::state::AppState;
use sha2::{Digest, Sha256};
use std::ffi::c_void;
use std::io::{Read, Write};
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Mutex;
use std::time::{Duration, Instant};
use tauri::{AppHandle, Emitter};

/// Chiave pubblica di release (ECDSA P-256, coordinate big-endian, 32 byte ciascuna).
/// La chiave privata sta in `%USERPROFILE%\.hwwidget\release-key.pem` (fuori dal repo).
pub const PUBKEY_X_HEX: &str = "f23a172f6d49f682d7a606e261568a77c04d643c6f1f7f76b7e5812a871ce660";
pub const PUBKEY_Y_HEX: &str = "442949cde44336536609537dc8cd00faaa50b2ab53a19209d39bf426c1dcbe48";

const FEED_URL: &str = "https://api.github.com/repos/renegadeFree/HWWidget/releases/latest";
const ALLOWED_HOSTS: &[&str] = &[
    "api.github.com",
    "github.com",
    "objects.githubusercontent.com",
    "release-assets.githubusercontent.com",
    "raw.githubusercontent.com",
];
const FEED_ENV: &str = "HWWIDGET_UPDATE_FEED";
const WAIT_PID_ENV: &str = "HWWIDGET_UPDATE_WAIT_PID";
const CANON_PREFIX: &str = "hwwidget-update-v1";
const MANIFEST_ASSET: &str = "update.json";
const EXE_ASSET: &str = "HWWidgetRs.exe";
const NEW_EXE: &str = "HWWidgetRs.new.exe";
const OLD_EXE: &str = "HWWidgetRs.old.exe";

const MAX_MANIFEST_BYTES: u64 = 256 * 1024;
const MAX_RELEASE_BYTES: u64 = 1024 * 1024;
const MAX_EXE_BYTES: u64 = 64 * 1024 * 1024;
const JSON_TIMEOUT: Duration = Duration::from_secs(20);
const EXE_TIMEOUT: Duration = Duration::from_secs(120);
const MAX_REDIRECTS: usize = 5;

const AUTO_CHECK_DELAY: Duration = Duration::from_secs(8);
const AUTO_CHECK_INTERVAL: Duration = Duration::from_secs(6 * 60 * 60);
const SCHEDULER_TICK: Duration = Duration::from_secs(60);

/// Stato mostrato all'interfaccia (evento `update-status` + comando di lettura).
#[derive(Clone, Debug, Default, serde::Serialize, serde::Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct UpdateStatus {
    pub state: String, // "idle" | "checking" | "available" | "downloading" | "up_to_date" | "error"
    pub current_version: String,
    pub latest_version: String,
    pub notes: String,
    pub published_at: String,
    pub error: String,
    pub progress: u32, // 0..=100 durante download
    pub auto: bool,    // true se il controllo è partito dallo scheduler automatico
}

/// Manifest `update.json` (asset della release GitHub).
#[derive(Clone, Debug, Default, serde::Deserialize)]
#[serde(default)]
struct Manifest {
    schema: u32,
    version: String,
    tag: String,
    published: String,
    asset: String,
    size: u64,
    sha256: String,
    signature: String,
    notes: String,
}

/// Aggiornamento disponibile trovato dall'ultimo `check` riuscito.
#[derive(Clone, Debug)]
struct Pending {
    manifest: Manifest,
    exe_url: String,
}

static PENDING: Mutex<Option<Pending>> = Mutex::new(None);

/// Rilascia `update_busy` anche in caso di uscita anticipata o panic.
struct BusyGuard<'a>(&'a AtomicBool);
impl Drop for BusyGuard<'_> {
    fn drop(&mut self) {
        self.0.store(false, Ordering::SeqCst);
    }
}

// ---------------------------------------------------------------------------
// API pubblica
// ---------------------------------------------------------------------------

/// Copia dello stato corrente, con `current_version` sempre allineata all'app.
pub fn status(state: &AppState) -> UpdateStatus {
    let mut s = state.update.lock().map(|g| g.clone()).unwrap_or_default();
    s.current_version = crate::paths::APP_VERSION.to_string();
    s
}

/// Avvia un controllo non bloccante; se un controllo o un'installazione sono già
/// in corso la chiamata viene ignorata (single-flight su `update_busy`).
pub fn check(app: &AppHandle, state: &AppState) {
    start_check(app, state, false);
}

/// Avvia l'installazione non bloccante dell'aggiornamento reso disponibile da
/// `check`; se non c'è nulla di pronto segnala un errore, se c'è già un lavoro
/// in corso viene ignorata.
pub fn install(app: &AppHandle, state: &AppState) {
    if state.update_busy.swap(true, Ordering::SeqCst) {
        return;
    }
    let app2 = app.clone();
    let state2 = state.clone();
    let spawned = std::thread::Builder::new()
        .name("hwwidget-update-install".into())
        .spawn(move || {
            let _busy = BusyGuard(&state2.update_busy);
            install_worker(&app2, &state2, false);
        });
    if spawned.is_err() {
        state.update_busy.store(false, Ordering::SeqCst);
        fail(app, state, false, "avvio del download non riuscito");
    }
}

/// All'avvio (PRIMA di Tauri/single-instance): se siamo stati lanciati
/// dall'aggiornatore, aspetta che il processo precedente esca (max 15 s).
pub fn wait_for_previous_process() {
    let pid = std::env::var(WAIT_PID_ENV)
        .ok()
        .and_then(|v| v.trim().parse::<u32>().ok());
    if let Some(pid) = pid {
        #[cfg(windows)]
        unsafe {
            #[link(name = "kernel32")]
            extern "system" {
                fn OpenProcess(access: u32, inherit: i32, pid: u32) -> *mut c_void;
                fn WaitForSingleObject(handle: *mut c_void, milliseconds: u32) -> u32;
                fn CloseHandle(handle: *mut c_void) -> i32;
            }
            const SYNCHRONIZE: u32 = 0x0010_0000;
            let handle = OpenProcess(SYNCHRONIZE, 0, pid);
            if !handle.is_null() {
                WaitForSingleObject(handle, 15_000);
                CloseHandle(handle);
            }
        }
        #[cfg(not(windows))]
        let _ = pid;
    }
    let _ = std::env::remove_var(WAIT_PID_ENV);
}

/// All'avvio: rimuove `<dir exe>\HWWidgetRs.old.exe` se c'è (best effort,
/// qualche tentativo perché il processo precedente potrebbe essere appena uscito).
pub fn cleanup_old_exe() {
    let Ok(exe) = std::env::current_exe() else {
        return;
    };
    let Some(dir) = exe.parent() else {
        return;
    };
    let old = dir.join(OLD_EXE);
    for _ in 0..5 {
        if !old.exists() {
            return;
        }
        if std::fs::remove_file(&old).is_ok() {
            return;
        }
        std::thread::sleep(Duration::from_millis(200));
    }
}

/// Scheduler dei controlli automatici: primo controllo dopo ~8 s (se
/// `prefs.auto_update`), poi ogni 6 h; l'ultimo controllo automatico è tenuto
/// in una variabile locale al thread.
pub fn spawn_scheduler(app: AppHandle, state: AppState) {
    let _ = std::thread::Builder::new()
        .name("hwwidget-update-scheduler".into())
        .spawn(move || {
            std::thread::sleep(AUTO_CHECK_DELAY);
            let mut last_auto: Option<Instant> = None;
            loop {
                let due = last_auto
                    .map(|t| t.elapsed() >= AUTO_CHECK_INTERVAL)
                    .unwrap_or(true);
                if due
                    && state.prefs_snapshot().auto_update
                    && !state.update_busy.load(Ordering::SeqCst)
                {
                    last_auto = Some(Instant::now());
                    start_check(&app, &state, true);
                }
                std::thread::sleep(SCHEDULER_TICK);
            }
        });
}

// ---------------------------------------------------------------------------
// Stato e thread
// ---------------------------------------------------------------------------

fn publish(app: &AppHandle, state: &AppState, status: UpdateStatus) {
    if let Ok(mut slot) = state.update.lock() {
        *slot = status.clone();
    }
    let _ = app.emit("update-status", &status);
}

fn fail(app: &AppHandle, state: &AppState, auto: bool, message: impl Into<String>) {
    let prev = state.update.lock().map(|g| g.clone()).unwrap_or_default();
    publish(
        app,
        state,
        UpdateStatus {
            state: "error".into(),
            current_version: crate::paths::APP_VERSION.into(),
            // Conserva i dati dell'ultimo manifest noto (utili se l'errore
            // avviene durante download/installazione).
            latest_version: prev.latest_version,
            notes: prev.notes,
            published_at: prev.published_at,
            error: message.into(),
            progress: 0,
            auto,
        },
    );
}

fn start_check(app: &AppHandle, state: &AppState, auto: bool) {
    if state.update_busy.swap(true, Ordering::SeqCst) {
        return;
    }
    let app2 = app.clone();
    let state2 = state.clone();
    let spawned = std::thread::Builder::new()
        .name("hwwidget-update-check".into())
        .spawn(move || {
            let _busy = BusyGuard(&state2.update_busy);
            check_worker(&app2, &state2, auto);
        });
    if spawned.is_err() {
        state.update_busy.store(false, Ordering::SeqCst);
        fail(
            app,
            state,
            auto,
            "avvio del controllo aggiornamenti non riuscito",
        );
    }
}

fn check_worker(app: &AppHandle, state: &AppState, auto: bool) {
    let cfg = match feed_config() {
        Ok(cfg) => cfg,
        Err(e) => {
            fail(app, state, auto, e);
            return;
        }
    };
    publish(
        app,
        state,
        UpdateStatus {
            state: "checking".into(),
            current_version: crate::paths::APP_VERSION.into(),
            auto,
            ..Default::default()
        },
    );
    let outcome = match check_remote(&cfg) {
        Ok(o) => o,
        Err(e) => {
            fail(app, state, auto, e);
            return;
        }
    };
    match outcome {
        CheckOutcome::UpToDate(m) => {
            if let Ok(mut slot) = PENDING.lock() {
                *slot = None;
            }
            publish(
                app,
                state,
                UpdateStatus {
                    state: "up_to_date".into(),
                    current_version: crate::paths::APP_VERSION.into(),
                    latest_version: m.version,
                    notes: m.notes,
                    published_at: m.published,
                    auto,
                    ..Default::default()
                },
            );
        }
        CheckOutcome::Available(pending) => {
            {
                let mut slot = PENDING.lock().unwrap_or_else(|e| e.into_inner());
                *slot = Some(pending.clone());
            }
            let m = &pending.manifest;
            publish(
                app,
                state,
                UpdateStatus {
                    state: "available".into(),
                    current_version: crate::paths::APP_VERSION.into(),
                    latest_version: m.version.clone(),
                    notes: m.notes.clone(),
                    published_at: m.published.clone(),
                    auto,
                    ..Default::default()
                },
            );
            if state.prefs_snapshot().auto_update {
                // Stesso thread, `update_busy` resta true.
                install_worker(app, state, auto);
            }
        }
    }
}

fn install_worker(app: &AppHandle, state: &AppState, auto: bool) {
    let pending = PENDING.lock().unwrap_or_else(|e| e.into_inner()).clone();
    let Some(pending) = pending else {
        fail(app, state, auto, "nessun aggiornamento disponibile");
        return;
    };
    let m = &pending.manifest;
    let downloading = |progress: u32| UpdateStatus {
        state: "downloading".into(),
        current_version: crate::paths::APP_VERSION.into(),
        latest_version: m.version.clone(),
        notes: m.notes.clone(),
        published_at: m.published.clone(),
        progress,
        auto,
        ..Default::default()
    };
    publish(app, state, downloading(0));
    let cfg = match feed_config() {
        Ok(cfg) => cfg,
        Err(e) => {
            fail(app, state, auto, e);
            return;
        }
    };
    let data = match download_and_verify(&cfg, &pending, &mut |pct| {
        publish(app, state, downloading(pct));
    }) {
        Ok(data) => data,
        Err(e) => {
            fail(app, state, auto, e);
            return;
        }
    };
    if let Err(e) = apply_update(&data, m) {
        fail(app, state, auto, e);
        return;
    }
    // Il nuovo processo è già partito (ci aspetta e poi pulisce `.old`):
    // termina questo. `app.exit(0)` chiude l'event loop; `process::exit` è la
    // rete di sicurezza se l'uscita pulita non avviene in fretta.
    app.exit(0);
    std::thread::sleep(Duration::from_millis(1500));
    std::process::exit(0);
}

// ---------------------------------------------------------------------------
// Controllo: release GitHub -> update.json -> firma -> versione
// ---------------------------------------------------------------------------

#[derive(Debug)]
enum CheckOutcome {
    UpToDate(Manifest),
    Available(Pending),
}

fn check_remote(cfg: &FeedConfig) -> Result<CheckOutcome, String> {
    let release = fetch_release(cfg)?;
    let manifest_bytes = http_get_bytes(
        cfg,
        &release.update_json_url,
        MAX_MANIFEST_BYTES,
        JSON_TIMEOUT,
    )?;
    let manifest = parse_manifest(&manifest_bytes)?;
    if !is_newer(&manifest.version, crate::paths::APP_VERSION)? {
        return Ok(CheckOutcome::UpToDate(manifest));
    }
    Ok(CheckOutcome::Available(Pending {
        manifest,
        exe_url: release.exe_url,
    }))
}

#[derive(Default, serde::Deserialize)]
#[serde(default)]
struct ReleaseAsset {
    name: String,
    browser_download_url: String,
}

#[derive(Default, serde::Deserialize)]
#[serde(default)]
struct ReleaseJson {
    assets: Vec<ReleaseAsset>,
}

#[derive(Debug)]
struct ReleaseInfo {
    update_json_url: String,
    exe_url: String,
}

fn parse_release(body: &[u8], allow_local: bool) -> Result<ReleaseInfo, String> {
    let rel: ReleaseJson = serde_json::from_slice(body)
        .map_err(|_| "risposta della release non valida".to_string())?;
    let update = rel
        .assets
        .iter()
        .find(|a| a.name == MANIFEST_ASSET)
        .ok_or_else(|| "asset update.json mancante nella release".to_string())?;
    let exe = rel
        .assets
        .iter()
        .find(|a| a.name == EXE_ASSET)
        .ok_or_else(|| "asset HWWidgetRs.exe mancante nella release".to_string())?;
    validate_url(&update.browser_download_url, allow_local)
        .map_err(|e| format!("asset update.json: {e}"))?;
    validate_url(&exe.browser_download_url, allow_local)
        .map_err(|e| format!("asset HWWidgetRs.exe: {e}"))?;
    Ok(ReleaseInfo {
        update_json_url: update.browser_download_url.clone(),
        exe_url: exe.browser_download_url.clone(),
    })
}

fn fetch_release(cfg: &FeedConfig) -> Result<ReleaseInfo, String> {
    let bytes = http_get_bytes(cfg, &cfg.feed_url, MAX_RELEASE_BYTES, JSON_TIMEOUT)?;
    parse_release(&bytes, cfg.allow_local)
}

// ---------------------------------------------------------------------------
// Manifest, firma, versione
// ---------------------------------------------------------------------------

fn canonical_string(version: &str, sha256: &str, size: u64, asset: &str) -> String {
    format!("{CANON_PREFIX}\n{version}\n{sha256}\n{size}\n{asset}")
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
struct Version(u64, u64, u64);

/// Solo `major.minor.patch` numerici, senza prefissi né zeri iniziali.
fn parse_version(raw: &str) -> Option<Version> {
    let mut parts = raw.split('.');
    let major = version_part(parts.next()?)?;
    let minor = version_part(parts.next()?)?;
    let patch = version_part(parts.next()?)?;
    if parts.next().is_some() {
        return None;
    }
    Some(Version(major, minor, patch))
}

fn version_part(p: &str) -> Option<u64> {
    if p.is_empty() || !p.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    if p.len() > 1 && p.starts_with('0') {
        return None;
    }
    p.parse::<u64>().ok()
}

fn is_newer(manifest_version: &str, current_version: &str) -> Result<bool, String> {
    let latest = parse_version(manifest_version)
        .ok_or_else(|| "manifest non valido: versione non valida".to_string())?;
    let current = parse_version(current_version)
        .ok_or_else(|| "versione dell'applicazione non valida".to_string())?;
    Ok(latest > current)
}

fn is_lower_hex(s: &str, len: usize) -> bool {
    s.len() == len && s.bytes().all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f'))
}

fn validate_manifest_format(m: &Manifest) -> Result<(), String> {
    if m.schema != 1 {
        return Err("manifest non valido: schema non supportato".into());
    }
    if parse_version(&m.version).is_none() {
        return Err("manifest non valido: versione non valida".into());
    }
    if m.tag.trim().is_empty() {
        return Err("manifest non valido: tag mancante".into());
    }
    if chrono::DateTime::parse_from_rfc3339(&m.published).is_err() {
        return Err("manifest non valido: data di pubblicazione non valida".into());
    }
    if m.asset != EXE_ASSET {
        return Err("manifest non valido: asset non supportato".into());
    }
    if m.size == 0 || m.size > MAX_EXE_BYTES {
        return Err("manifest non valido: dimensione non valida".into());
    }
    if !is_lower_hex(&m.sha256, 64) {
        return Err("manifest non valido: sha256 non valido".into());
    }
    if !is_lower_hex(&m.signature, 128) {
        return Err("manifest non valido: firma non valida".into());
    }
    Ok(())
}

fn hex_val(c: u8) -> Option<u8> {
    match c {
        b'0'..=b'9' => Some(c - b'0'),
        b'a'..=b'f' => Some(c - b'a' + 10),
        _ => None,
    }
}

fn hex_decode<const N: usize>(s: &str) -> Option<[u8; N]> {
    let bytes = s.as_bytes();
    if bytes.len() != N * 2 {
        return None;
    }
    let mut out = [0u8; N];
    for (i, slot) in out.iter_mut().enumerate() {
        let hi = hex_val(bytes[i * 2])?;
        let lo = hex_val(bytes[i * 2 + 1])?;
        *slot = (hi << 4) | lo;
    }
    Some(out)
}

fn hex_encode(bytes: &[u8]) -> String {
    const HEX: &[u8; 16] = b"0123456789abcdef";
    let mut out = String::with_capacity(bytes.len() * 2);
    for &b in bytes {
        out.push(HEX[(b >> 4) as usize] as char);
        out.push(HEX[(b & 0x0f) as usize] as char);
    }
    out
}

fn sha256_bytes(data: &[u8]) -> [u8; 32] {
    let out: [u8; 32] = Sha256::digest(data).into();
    out
}

fn sha256_hex(data: &[u8]) -> String {
    hex_encode(&sha256_bytes(data))
}

fn verify_manifest_with_key(m: &Manifest, pub_x_hex: &str, pub_y_hex: &str) -> bool {
    let Some(x) = hex_decode::<32>(pub_x_hex) else {
        return false;
    };
    let Some(y) = hex_decode::<32>(pub_y_hex) else {
        return false;
    };
    let Some(sig) = hex_decode::<64>(&m.signature) else {
        return false;
    };
    let canonical = canonical_string(&m.version, &m.sha256, m.size, &m.asset);
    let hash = sha256_bytes(canonical.as_bytes());
    verify_ecdsa_p256(&x, &y, &hash, &sig)
}

/// Verifica ECDSA P-256 con CNG (`bcrypt.dll`): blob pubblico `ECS1|32|X|Y`,
/// firma IEEE P1363 `r||s` (64 byte), hash SHA-256 (32 byte).
#[cfg(windows)]
fn verify_ecdsa_p256(x: &[u8; 32], y: &[u8; 32], hash: &[u8; 32], sig: &[u8; 64]) -> bool {
    use std::ptr;

    #[link(name = "bcrypt")]
    extern "system" {
        fn BCryptOpenAlgorithmProvider(
            ph_alg: *mut *mut c_void,
            alg_id: *const u16,
            implementation: *const u16,
            flags: u32,
        ) -> i32;
        fn BCryptImportKeyPair(
            alg: *mut c_void,
            import_key: *mut c_void,
            blob_type: *const u16,
            ph_key: *mut *mut c_void,
            input: *const u8,
            input_len: u32,
            flags: u32,
        ) -> i32;
        fn BCryptVerifySignature(
            key: *mut c_void,
            padding: *const c_void,
            hash: *const u8,
            hash_len: u32,
            sig: *const u8,
            sig_len: u32,
            flags: u32,
        ) -> i32;
        fn BCryptDestroyKey(key: *mut c_void) -> i32;
        fn BCryptCloseAlgorithmProvider(alg: *mut c_void, flags: u32) -> i32;
    }

    fn wide(s: &str) -> Vec<u16> {
        s.encode_utf16().chain(std::iter::once(0)).collect()
    }

    let alg_id = wide("ECDSA_P256");
    let blob_type = wide("ECCPUBLICBLOB");
    // BCRYPT_ECCPUBLIC_BLOB: magic "ECS1" (0x31534345 LE), cbKey = 32, X, Y (big-endian).
    let mut blob = [0u8; 72];
    blob[..4].copy_from_slice(&0x3153_4345u32.to_le_bytes());
    blob[4..8].copy_from_slice(&32u32.to_le_bytes());
    blob[8..40].copy_from_slice(x);
    blob[40..72].copy_from_slice(y);

    unsafe {
        let mut alg: *mut c_void = ptr::null_mut();
        if BCryptOpenAlgorithmProvider(&mut alg, alg_id.as_ptr(), ptr::null(), 0) != 0 {
            return false;
        }
        let mut key: *mut c_void = ptr::null_mut();
        let imported = BCryptImportKeyPair(
            alg,
            ptr::null_mut(),
            blob_type.as_ptr(),
            &mut key,
            blob.as_ptr(),
            blob.len() as u32,
            0,
        ) == 0;
        BCryptCloseAlgorithmProvider(alg, 0);
        if !imported || key.is_null() {
            return false;
        }
        let valid = BCryptVerifySignature(
            key,
            ptr::null(),
            hash.as_ptr(),
            hash.len() as u32,
            sig.as_ptr(),
            sig.len() as u32,
            0,
        ) == 0;
        BCryptDestroyKey(key);
        valid
    }
}

#[cfg(not(windows))]
fn verify_ecdsa_p256(_x: &[u8; 32], _y: &[u8; 32], _hash: &[u8; 32], _sig: &[u8; 64]) -> bool {
    false
}

fn parse_manifest(bytes: &[u8]) -> Result<Manifest, String> {
    let manifest: Manifest = serde_json::from_slice(bytes)
        .map_err(|e| format!("manifest non valido: JSON non valido ({e})"))?;
    validate_manifest_format(&manifest)?;
    if !verify_manifest_with_key(&manifest, PUBKEY_X_HEX, PUBKEY_Y_HEX) {
        return Err("firma dell'aggiornamento non valida".into());
    }
    Ok(manifest)
}

// ---------------------------------------------------------------------------
// Rete: allowlist URL, redirect manuali, download con limiti
// ---------------------------------------------------------------------------

/// Configurazione del feed: di default l'API GitHub; `HWWIDGET_UPDATE_FEED`
/// può puntare a un JSON "latest release" alternativo. Solo se l'override è su
/// `127.0.0.1`/`localhost` sono ammessi `http://` e asset su quel host.
struct FeedConfig {
    feed_url: String,
    allow_local: bool,
}

fn is_local_host(host: &str) -> bool {
    host == "127.0.0.1" || host == "localhost"
}

/// Estrae `(schema, host, porta)` da un URL assoluto; `None` se malformato,
/// con userinfo o con caratteri sospetti.
fn parse_scheme_host(raw: &str) -> Option<(String, String, Option<u16>)> {
    let raw = raw.trim();
    if raw.is_empty() || raw.bytes().any(|b| b <= b' ' || b == 0x7f) {
        return None;
    }
    let (scheme, rest) = raw.split_once("://")?;
    let scheme = scheme.to_ascii_lowercase();
    let authority = rest.split(['/', '?', '#']).next().unwrap_or("");
    if authority.is_empty() || authority.contains('@') {
        return None;
    }
    let (host, port) = match authority.split_once(':') {
        Some((h, p)) => {
            if p.is_empty() || p.len() > 5 || !p.bytes().all(|b| b.is_ascii_digit()) {
                return None;
            }
            (h, Some(p.parse::<u16>().ok()?))
        }
        None => (authority, None),
    };
    let host = host.to_ascii_lowercase();
    if host.is_empty()
        || !host
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b == b'.' || b == b'-')
    {
        return None;
    }
    Some((scheme, host, port))
}

fn validate_url(raw: &str, allow_local: bool) -> Result<(), String> {
    let Some((scheme, host, port)) = parse_scheme_host(raw) else {
        return Err("URL non valido".into());
    };
    let local = allow_local && is_local_host(&host);
    if local {
        if scheme != "https" && scheme != "http" {
            return Err(format!("URL non consentito (schema non ammesso): {host}"));
        }
        return Ok(());
    }
    if scheme != "https" {
        return Err(format!("URL non consentito (serve HTTPS): {host}"));
    }
    if !ALLOWED_HOSTS.contains(&host.as_str()) {
        return Err(format!(
            "URL non consentito (host non in allowlist): {host}"
        ));
    }
    if let Some(p) = port {
        if p != 443 {
            return Err(format!("URL non consentito (porta non ammessa): {host}"));
        }
    }
    Ok(())
}

fn feed_config() -> Result<FeedConfig, String> {
    match std::env::var(FEED_ENV) {
        Ok(raw) if !raw.trim().is_empty() => {
            let url = raw.trim().to_string();
            let Some((_scheme, host, _port)) = parse_scheme_host(&url) else {
                return Err("URL del feed di aggiornamento non valido".into());
            };
            let allow_local = is_local_host(&host);
            validate_url(&url, allow_local)?;
            Ok(FeedConfig {
                feed_url: url,
                allow_local,
            })
        }
        _ => Ok(FeedConfig {
            feed_url: FEED_URL.to_string(),
            allow_local: false,
        }),
    }
}

fn http_error_message(code: u16) -> String {
    match code {
        403 => "il server ha risposto HTTP 403 (possibile limite di richieste GitHub)".into(),
        404 => "il server ha risposto HTTP 404 (release o asset non trovato)".into(),
        429 => "il server ha risposto HTTP 429 (troppe richieste)".into(),
        _ => format!("il server ha risposto HTTP {code}"),
    }
}

fn resolve_location(current: &str, location: &str) -> Result<String, String> {
    let loc = location.trim();
    if loc.is_empty() {
        return Err("redirect senza destinazione".into());
    }
    if loc.contains("://") {
        return Ok(loc.to_string());
    }
    if !loc.starts_with('/') {
        return Err("redirect non valido".into());
    }
    let Some((scheme, _host, _port)) = parse_scheme_host(current) else {
        return Err("redirect non valido".into());
    };
    let rest = &current[scheme.len() + 3..];
    let authority = rest.split(['/', '?', '#']).next().unwrap_or("");
    Ok(format!("{scheme}://{authority}{loc}"))
}

const USER_AGENT: &str = concat!("HWWidgetRs/", env!("CARGO_PKG_VERSION"));

/// GET con redirect gestiti a mano (max 5 hop), ogni URL validato contro
/// l'allowlist, status HTTP non-2xx come errore.
fn fetch_with_redirects(
    cfg: &FeedConfig,
    start_url: &str,
    timeout: Duration,
) -> Result<ureq::http::Response<ureq::Body>, String> {
    // Un solo budget complessivo (non per hop) per JSON ed exe.
    let deadline = Instant::now() + timeout;
    let mut url = start_url.trim().to_string();
    for hop in 0..=MAX_REDIRECTS {
        validate_url(&url, cfg.allow_local)?;
        let remaining = deadline.saturating_duration_since(Instant::now());
        if remaining.is_zero() {
            return Err("tempo scaduto durante il download".into());
        }
        let agent: ureq::Agent = ureq::Agent::config_builder()
            .max_redirects(0)
            .http_status_as_error(false)
            .https_only(!cfg.allow_local)
            .timeout_global(Some(remaining))
            // Come ai/http.rs: ureq è compilata con native-tls (schannel su Windows),
            // non con rustls; senza questo il primo download fallirebbe.
            .tls_config(
                ureq::tls::TlsConfig::builder()
                    .provider(ureq::tls::TlsProvider::NativeTls)
                    .build(),
            )
            .build()
            .into();
        let resp = agent
            .get(&url)
            .header("Accept", "application/vnd.github+json")
            .header("User-Agent", USER_AGENT)
            .call()
            .map_err(|e| match e {
                ureq::Error::Timeout(_) => "tempo scaduto durante il download".to_string(),
                other => format!("rete non raggiungibile: {other}"),
            })?;
        let code = resp.status().as_u16();
        if matches!(code, 301 | 302 | 303 | 307 | 308) {
            if hop == MAX_REDIRECTS {
                return Err("troppi redirect dal server".into());
            }
            let location = resp
                .headers()
                .get("location")
                .and_then(|v| v.to_str().ok())
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .ok_or_else(|| "redirect senza Location".to_string())?;
            url = resolve_location(&url, location)?;
            continue;
        }
        if (200..300).contains(&code) {
            return Ok(resp);
        }
        return Err(http_error_message(code));
    }
    Err("troppi redirect dal server".into())
}

/// Legge il corpo con tetto massimo; `progress` riceve i byte accumulati.
fn read_limited(
    resp: &mut ureq::http::Response<ureq::Body>,
    max_bytes: u64,
    progress: &mut dyn FnMut(u64),
) -> Result<Vec<u8>, String> {
    let declared = resp
        .headers()
        .get("content-length")
        .and_then(|v| v.to_str().ok())
        .and_then(|s| s.trim().parse::<u64>().ok());
    if let Some(n) = declared {
        if n > max_bytes {
            return Err("file scaricato troppo grande".into());
        }
    }
    let mut reader = resp.body_mut().as_reader();
    let mut out: Vec<u8> = Vec::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = match reader.read(&mut buf) {
            Ok(0) => break,
            Ok(n) => n,
            Err(e) => return Err(format!("download non riuscito: {e}")),
        };
        if out.len() as u64 + n as u64 > max_bytes {
            return Err("file scaricato troppo grande".into());
        }
        out.extend_from_slice(&buf[..n]);
        progress(out.len() as u64);
    }
    Ok(out)
}

fn http_get_bytes(
    cfg: &FeedConfig,
    url: &str,
    max_bytes: u64,
    timeout: Duration,
) -> Result<Vec<u8>, String> {
    let mut resp = fetch_with_redirects(cfg, url, timeout)?;
    read_limited(&mut resp, max_bytes, &mut |_| {})
}

fn download_exe(
    cfg: &FeedConfig,
    url: &str,
    max_bytes: u64,
    progress: &mut dyn FnMut(u64),
) -> Result<Vec<u8>, String> {
    let mut resp = fetch_with_redirects(cfg, url, EXE_TIMEOUT)?;
    read_limited(&mut resp, max_bytes, progress)
}

/// Scarica l'exe e verifica dimensione e SHA-256 contro il manifest firmato.
fn download_and_verify(
    cfg: &FeedConfig,
    pending: &Pending,
    on_progress: &mut dyn FnMut(u32),
) -> Result<Vec<u8>, String> {
    let m = &pending.manifest;
    on_progress(0);
    let mut last_pct = 0u32;
    let data = {
        let mut progress = |done: u64| {
            let pct = ((done.saturating_mul(100) / m.size.max(1)).min(100)) as u32;
            if pct >= last_pct + 5 || (pct == 100 && last_pct != 100) {
                last_pct = pct;
                on_progress(pct);
            }
        };
        download_exe(cfg, &pending.exe_url, MAX_EXE_BYTES, &mut progress)?
    };
    if data.len() as u64 != m.size {
        return Err("dimensione del file scaricato non corrispondente".into());
    }
    if sha256_hex(&data) != m.sha256 {
        return Err("hash del file scaricato non corrispondente".into());
    }
    on_progress(100);
    Ok(data)
}

// ---------------------------------------------------------------------------
// Applicazione: scrive `.new`, rinomina in `.old`, sostituisce e riavvia
// ---------------------------------------------------------------------------

fn apply_update(data: &[u8], manifest: &Manifest) -> Result<(), String> {
    let exe_path = std::env::current_exe()
        .map_err(|e| format!("percorso dell'eseguibile non determinabile: {e}"))?;
    let dir = exe_path
        .parent()
        .ok_or_else(|| "cartella dell'eseguibile non determinabile".to_string())?
        .to_path_buf();
    let new_path = dir.join(NEW_EXE);
    let old_path = dir.join(OLD_EXE);
    stage_swap(data, manifest, &exe_path, &new_path, &old_path)?;
    spawn_new_process(&exe_path, &old_path)
}

/// Scrive e verifica `.new`, sposta il corrente in `.old`, mette `.new` al
/// posto del corrente; su errore lascia il corrente dov'era e pulisce `.new`.
fn stage_swap(
    data: &[u8],
    manifest: &Manifest,
    exe_path: &Path,
    new_path: &Path,
    old_path: &Path,
) -> Result<(), String> {
    let not_writable = |e: std::io::Error| format!("cartella dell'eseguibile non scrivibile: {e}");

    // 1. Scrivi e sincronizza il nuovo eseguibile.
    let write_result = (|| -> std::io::Result<()> {
        let mut file = std::fs::File::create(new_path)?;
        file.write_all(data)?;
        file.sync_all()
    })();
    if let Err(e) = write_result {
        let _ = std::fs::remove_file(new_path);
        return Err(not_writable(e));
    }

    // 2. Verifica il file effettivamente scritto su disco.
    let written = match std::fs::read(new_path) {
        Ok(bytes) => bytes,
        Err(e) => {
            let _ = std::fs::remove_file(new_path);
            return Err(not_writable(e));
        }
    };
    if written.len() as u64 != manifest.size || sha256_hex(&written) != manifest.sha256 {
        let _ = std::fs::remove_file(new_path);
        return Err("verifica del file scritto non riuscita".into());
    }

    // 3. Rimuovi l'eventuale `.old` residuo, sposta il corrente in `.old`,
    //    metti il nuovo al posto del corrente.
    if old_path.exists() {
        if let Err(e) = std::fs::remove_file(old_path) {
            let _ = std::fs::remove_file(new_path);
            return Err(not_writable(e));
        }
    }
    if let Err(e) = std::fs::rename(exe_path, old_path) {
        let _ = std::fs::remove_file(new_path);
        return Err(not_writable(e));
    }
    if let Err(e) = std::fs::rename(new_path, exe_path) {
        let _ = std::fs::rename(old_path, exe_path);
        let _ = std::fs::remove_file(new_path);
        return Err(format!("sostituzione dell'eseguibile non riuscita: {e}"));
    }
    Ok(())
}

/// Avvia il nuovo processo (che aspetta la nostra uscita e pulisce `.old`);
/// se lo spawn fallisce ripristina il vecchio eseguibile.
fn spawn_new_process(exe_path: &Path, old_path: &Path) -> Result<(), String> {
    let spawn = std::process::Command::new(exe_path)
        .args(std::env::args_os().skip(1))
        .env(WAIT_PID_ENV, std::process::id().to_string())
        .spawn();
    match spawn {
        Ok(_child) => Ok(()),
        Err(e) => {
            let _ = std::fs::remove_file(&exe_path);
            let _ = std::fs::rename(&old_path, &exe_path);
            Err(format!("avvio del nuovo processo non riuscito: {e}"))
        }
    }
}

// ---------------------------------------------------------------------------
// Test
// ---------------------------------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;
    use std::net::{TcpListener, TcpStream};
    use std::sync::atomic::AtomicBool as TestAtomicBool;
    use std::sync::Arc;
    use std::thread::JoinHandle;

    /// Manifest firmato con la chiave di release (versione 9.9.9) per il payload di prova.
    const MANIFEST_NEW: &str = r#"{"schema":1,"version":"9.9.9","tag":"v9.9.9","published":"2026-12-30T19:30:00Z","asset":"HWWidgetRs.exe","size":126976,"sha256":"19f30e6c6f256581e74b87dcf179ea327aa89cbb5425ed21bc61c48ebef357f0","signature":"c53a608b7606c02f52f85770e671a6dfc31a12ca96a6f751773f79b190b4c0fb95bfcb81e1afcc92b773d240281b1ec56159af0af12a451965160cb5ffeaddfc","notes":"Note di prova - aggiornamento firmato"}"#;
    /// Stesso payload, versione 1.0.0 (sicuramente non più nuova di APP_VERSION).
    const MANIFEST_OLD: &str = r#"{"schema":1,"version":"1.0.0","tag":"v1.0.0","published":"2026-12-29T10:00:00Z","asset":"HWWidgetRs.exe","size":126976,"sha256":"19f30e6c6f256581e74b87dcf179ea327aa89cbb5425ed21bc61c48ebef357f0","signature":"b61ffe13724046a9f2adca82c9cfd6157666ef4574f42ac48e408bd9e422760759f9f2a7e3de7631242b24c7e4fc8df30946824b032546322730b7e5f6340e4f","notes":"Versione precedente"}"#;

    // Vettore di test dedicato: chiave usa-e-getta (non è la chiave di release).
    // Stringa canonica firmata: versione 9.9.9, sha 0123...cdef, size 123456, asset HWWidgetRs.exe.
    const TEST_PUB_X: &str = "1aba4300f60dc8fe1f37b7c5df45a50a2035c2bf19c2fc7a2d557f53e474f552";
    const TEST_PUB_Y: &str = "a526d3ac220dc0aeacdfc1d786cc8ed37d1e1917ea4b03fcd40f7802cf45d02f";
    const TEST_SIG: &str = "0ffe0716474d3131e960b464da8d6ba9a216ea98b9612e57c853076fba6230cc96dfd389186e37d55c1ab041ca5182562208a2d0b9f3690368142035ee6d4227";

    fn test_payload() -> Vec<u8> {
        b"HWWidgetRs test payload v9.9.9\n".repeat(4096)
    }

    #[test]
    fn canonical_string_known_values() {
        let sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        assert_eq!(
            canonical_string("2.2.0", sha, 5125120, "HWWidgetRs.exe"),
            format!("hwwidget-update-v1\n2.2.0\n{sha}\n5125120\nHWWidgetRs.exe")
        );
        // Nessuna riga vuota finale, nessuno spazio extra.
        let s = canonical_string("9.9.9", sha, 123456, "HWWidgetRs.exe");
        assert!(!s.ends_with('\n'));
        assert_eq!(s.lines().count(), 5);
        assert_eq!(s.lines().next(), Some("hwwidget-update-v1"));
    }

    #[cfg(windows)]
    #[test]
    fn ecdsa_test_vector_valid_and_tampered() {
        let sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        let canonical = canonical_string("9.9.9", sha, 123456, "HWWidgetRs.exe");
        let hash = sha256_bytes(canonical.as_bytes());
        let x = hex_decode::<32>(TEST_PUB_X).unwrap();
        let y = hex_decode::<32>(TEST_PUB_Y).unwrap();
        let sig = hex_decode::<64>(TEST_SIG).unwrap();

        assert!(
            verify_ecdsa_p256(&x, &y, &hash, &sig),
            "il vettore di test deve verificare"
        );

        // Firma manomessa (un bit).
        let mut bad_sig = sig;
        bad_sig[0] ^= 0x01;
        assert!(!verify_ecdsa_p256(&x, &y, &hash, &bad_sig));
        // Firma troncata/azzerata.
        assert!(!verify_ecdsa_p256(&x, &y, &hash, &[0u8; 64]));
        // Messaggio manomesso (versione diversa nella stringa canonica).
        let other = canonical_string("9.9.8", sha, 123456, "HWWidgetRs.exe");
        let other_hash = sha256_bytes(other.as_bytes());
        assert!(!verify_ecdsa_p256(&x, &y, &other_hash, &sig));
        // Hash manomesso.
        let mut bad_hash = hash;
        bad_hash[31] ^= 0x80;
        assert!(!verify_ecdsa_p256(&x, &y, &bad_hash, &sig));
        // Chiave pubblica sbagliata.
        let wrong_x = hex_decode::<32>(PUBKEY_X_HEX).unwrap();
        let wrong_y = hex_decode::<32>(PUBKEY_Y_HEX).unwrap();
        assert!(!verify_ecdsa_p256(&wrong_x, &wrong_y, &hash, &sig));
    }

    #[test]
    fn version_compare_and_newer() {
        assert_eq!(parse_version("2.1.0"), Some(Version(2, 1, 0)));
        assert!(parse_version("2.2.0") > parse_version("2.1.0"));
        assert!(parse_version("2.10.0") > parse_version("2.9.9"));
        assert!(parse_version("2.1.0") > parse_version("2.0.99"));
        assert_eq!(parse_version("2.1.0"), parse_version("2.1.0"));
        for bad in [
            "",
            "2",
            "2.1",
            "2.1.0.1",
            "v2.2.0",
            "2.2.0-beta",
            "2.02.0",
            "2.1.x",
            " 2.1.0",
            "2.1.0 ",
            "2.1.0\n",
            "1.2.3.4",
        ] {
            assert!(
                parse_version(bad).is_none(),
                "accettata versione non valida: {bad:?}"
            );
        }
        assert_eq!(is_newer("2.2.0", "2.1.0"), Ok(true));
        assert_eq!(is_newer("2.10.0", "2.9.9"), Ok(true));
        assert_eq!(is_newer("2.1.0", "2.1.0"), Ok(false));
        assert_eq!(is_newer("2.0.9", "2.1.0"), Ok(false));
        assert!(is_newer("v2.2.0", "2.1.0").is_err());
        assert!(is_newer("2.2", "2.1.0").is_err());
    }

    #[test]
    fn stage_swap_replaces_exe_and_keeps_current_on_error() {
        let root =
            std::env::temp_dir().join(format!("hwwidget-update-stage-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&root);
        let payload = b"nuovo eseguibile di prova";
        let mut m = parse_manifest(MANIFEST_NEW.as_bytes()).unwrap();
        m.size = payload.len() as u64;
        m.sha256 = sha256_hex(payload);

        // Caso felice: `.old` residuo rimosso, il corrente finisce in `.old`,
        // il nuovo prende il suo posto.
        let dir = root.join("ok");
        std::fs::create_dir_all(&dir).unwrap();
        let exe = dir.join("HWWidgetRs.exe");
        let new = dir.join(NEW_EXE);
        let old = dir.join(OLD_EXE);
        std::fs::write(&exe, b"vecchio").unwrap();
        std::fs::write(&old, b"residuo").unwrap();
        stage_swap(payload, &m, &exe, &new, &old).unwrap();
        assert_eq!(std::fs::read(&exe).unwrap(), payload);
        assert_eq!(std::fs::read(&old).unwrap(), b"vecchio");
        assert!(!new.exists());

        // Manifest non coerente con i dati: nessuna sostituzione, `.new` rimosso.
        let dir = root.join("badhash");
        std::fs::create_dir_all(&dir).unwrap();
        let (exe, new, old) = (
            dir.join("HWWidgetRs.exe"),
            dir.join(NEW_EXE),
            dir.join(OLD_EXE),
        );
        std::fs::write(&exe, b"vecchio").unwrap();
        let mut bad = m.clone();
        bad.sha256 = "0".repeat(64);
        let err = stage_swap(payload, &bad, &exe, &new, &old).unwrap_err();
        assert!(err.contains("verifica del file scritto"), "{err}");
        assert_eq!(std::fs::read(&exe).unwrap(), b"vecchio");
        assert!(!new.exists());
        assert!(!old.exists());

        // `.old` occupato da una directory: errore chiaro, corrente intatto.
        let dir = root.join("locked");
        std::fs::create_dir_all(dir.join(OLD_EXE)).unwrap();
        let (exe, new, old) = (
            dir.join("HWWidgetRs.exe"),
            dir.join(NEW_EXE),
            dir.join(OLD_EXE),
        );
        std::fs::write(&exe, b"vecchio").unwrap();
        let err = stage_swap(payload, &m, &exe, &new, &old).unwrap_err();
        assert!(
            err.contains("cartella dell'eseguibile non scrivibile"),
            "{err}"
        );
        assert_eq!(std::fs::read(&exe).unwrap(), b"vecchio");
        assert!(!new.exists());

        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn manifest_valid_and_invalid() {
        let m = parse_manifest(MANIFEST_NEW.as_bytes()).expect("manifest firmato valido");
        assert_eq!(m.schema, 1);
        assert_eq!(m.version, "9.9.9");
        assert_eq!(m.size, 126976);
        assert_eq!(m.asset, "HWWidgetRs.exe");
        assert_eq!(sha256_hex(&test_payload()), m.sha256);

        // Schema errato.
        let bad = MANIFEST_NEW.replace("\"schema\":1", "\"schema\":2");
        let err = parse_manifest(bad.as_bytes()).unwrap_err();
        assert!(err.contains("schema"), "{err}");
        // Sha non valido: maiuscolo, lunghezza sbagliata, non esadecimale.
        let bad = MANIFEST_NEW.replace("19f30e6c", "19F30E6C");
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("sha256"));
        let bad = MANIFEST_NEW.replace(&m.sha256, &m.sha256[..63]);
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("sha256"));
        let bad = MANIFEST_NEW.replace(&m.sha256, &"z".repeat(64));
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("sha256"));
        // Firma non valida: hex valido ma firmato con un'altra chiave/stringa.
        let mut chars: Vec<char> = m.signature.chars().collect();
        chars[0] = if chars[0] == '0' { '1' } else { '0' };
        let bad_sig: String = chars.into_iter().collect();
        let bad = MANIFEST_NEW.replace(&m.signature, &bad_sig);
        let err = parse_manifest(bad.as_bytes()).unwrap_err();
        assert!(err.contains("firma"), "{err}");
        // Firma non esadecimale.
        let bad = MANIFEST_NEW.replace(&m.signature, &"g".repeat(128));
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("firma"));
        // Versione non valida.
        let bad = MANIFEST_NEW.replace("\"version\":\"9.9.9\"", "\"version\":\"v9.9.9\"");
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("versione"));
        // Dimensione fuori limite.
        let bad = MANIFEST_NEW.replace("\"size\":126976", "\"size\":0");
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("dimensione"));
        let bad = MANIFEST_NEW.replace(
            "\"size\":126976",
            &format!("\"size\":{}", MAX_EXE_BYTES + 1),
        );
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("dimensione"));
        // Asset non supportato (e firma non più valida: qui basta il formato).
        let bad = MANIFEST_NEW.replace("\"asset\":\"HWWidgetRs.exe\"", "\"asset\":\"altro.exe\"");
        assert!(parse_manifest(bad.as_bytes())
            .unwrap_err()
            .contains("asset"));
        // JSON non valido.
        assert!(parse_manifest(b"{\"schema\":1")
            .unwrap_err()
            .contains("manifest non valido"));
        // Data non RFC3339.
        let bad = MANIFEST_NEW.replace("2026-12-30T19:30:00Z", "30/12/2026");
        assert!(parse_manifest(bad.as_bytes()).unwrap_err().contains("data"));
        // Manifest firmato con la chiave del vettore di test: valido per quella
        // chiave, rifiutato dalla chiave di release.
        let vector_manifest = format!(
            r#"{{"schema":1,"version":"9.9.9","tag":"v9.9.9","published":"2026-12-30T19:30:00Z","asset":"HWWidgetRs.exe","size":123456,"sha256":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","signature":"{TEST_SIG}"}}"#
        );
        let vm: Manifest = serde_json::from_str(&vector_manifest).unwrap();
        assert!(verify_manifest_with_key(&vm, TEST_PUB_X, TEST_PUB_Y));
        assert!(!verify_manifest_with_key(&vm, PUBKEY_X_HEX, PUBKEY_Y_HEX));
        assert!(parse_manifest(vector_manifest.as_bytes())
            .unwrap_err()
            .contains("firma"));
    }

    #[test]
    fn release_json_assets() {
        let body = r#"{
          "tag_name": "v9.9.9",
          "published_at": "2026-12-30T19:30:00Z",
          "assets": [
            {"name": "HWWidgetRs.exe.sha256", "browser_download_url": "https://github.com/renegadeFree/HWWidget/releases/download/v9.9.9/HWWidgetRs.exe.sha256", "size": 66},
            {"name": "update.json", "browser_download_url": "https://github.com/renegadeFree/HWWidget/releases/download/v9.9.9/update.json", "size": 442},
            {"name": "HWWidgetRs.exe", "browser_download_url": "https://github.com/renegadeFree/HWWidget/releases/download/v9.9.9/HWWidgetRs.exe", "size": 5125120}
          ]
        }"#;
        let r = parse_release(body.as_bytes(), false).unwrap();
        assert_eq!(
            r.update_json_url,
            "https://github.com/renegadeFree/HWWidget/releases/download/v9.9.9/update.json"
        );
        assert_eq!(
            r.exe_url,
            "https://github.com/renegadeFree/HWWidget/releases/download/v9.9.9/HWWidgetRs.exe"
        );

        // Manca update.json.
        let missing_update = r#"{"tag_name":"v9.9.9","assets":[{"name":"HWWidgetRs.exe","browser_download_url":"https://github.com/x/HWWidgetRs.exe","size":10}]}"#;
        let err = parse_release(missing_update.as_bytes(), false).unwrap_err();
        assert!(err.contains("update.json"), "{err}");
        // Manca HWWidgetRs.exe.
        let missing_exe = r#"{"tag_name":"v9.9.9","assets":[{"name":"update.json","browser_download_url":"https://github.com/x/update.json","size":10}]}"#;
        let err = parse_release(missing_exe.as_bytes(), false).unwrap_err();
        assert!(err.contains("HWWidgetRs.exe"), "{err}");
        // JSON non valido.
        assert!(parse_release(b"<html>", false).is_err());
        // Asset su host non consentito.
        let bad = body.replace(
            "\"https://github.com/renegadeFree/HWWidget/releases/download/v9.9.9/HWWidgetRs.exe\"",
            "\"http://evil.example/HWWidgetRs.exe\"",
        );
        assert!(parse_release(bad.as_bytes(), false).is_err());
        // Asset su http://localhost accettato solo con allow_local (override di test).
        let local = body.replace(
            "\"https://github.com/renegadeFree/HWWidget/releases/download/v9.9.9/HWWidgetRs.exe\"",
            "\"http://127.0.0.1:8080/HWWidgetRs.exe\"",
        );
        assert!(parse_release(local.as_bytes(), false).is_err());
        assert!(parse_release(local.as_bytes(), true).is_ok());
    }

    #[test]
    fn url_allowlist() {
        for ok in [
            "https://api.github.com/repos/renegadeFree/HWWidget/releases/latest",
            "https://github.com/renegadeFree/HWWidget/releases/download/v2.2.0/update.json",
            "https://objects.githubusercontent.com/abc?sig=1&x=2",
            "https://release-assets.githubusercontent.com/xyz",
            "https://raw.githubusercontent.com/renegadeFree/HWWidget/main/update.json",
        ] {
            assert!(
                validate_url(ok, false).is_ok(),
                "rifiutato URL valido: {ok}"
            );
        }
        for bad in [
            "http://github.com/x",
            "https://evil.example/x",
            "https://api.github.com.evil.example/x",
            "https://user@github.com/x",
            "http://127.0.0.1:8080/x",
            "ftp://github.com/x",
            "https://github.com:8443/x",
            "not-a-url",
            "https:///x",
            "",
            "https://github.com/x y",
        ] {
            assert!(
                validate_url(bad, false).is_err(),
                "accettato URL non consentito: {bad}"
            );
        }
        // Override locale: http/https su 127.0.0.1/localhost con qualsiasi porta.
        assert!(validate_url("http://127.0.0.1:8080/x", true).is_ok());
        assert!(validate_url("http://localhost:1234/x", true).is_ok());
        assert!(validate_url("https://127.0.0.1:8443/x", true).is_ok());
        // Ma gli altri host restano vietati.
        assert!(validate_url("http://127.0.0.1:8080/x", false).is_err());
        assert!(validate_url("http://localhost.evil.example/x", true).is_err());
        assert!(validate_url("https://evil.example/x", true).is_err());
    }

    // --- Server HTTP locale per test end-to-end senza rete reale -------------

    type Reply = (u16, Vec<(String, String)>, Vec<u8>);

    fn ok_json(body: &str) -> Reply {
        (200, Vec::new(), body.as_bytes().to_vec())
    }

    fn serve(
        listener: TcpListener,
        handler: impl Fn(&str) -> Reply + Send + 'static,
    ) -> (Arc<TestAtomicBool>, JoinHandle<()>) {
        listener.set_nonblocking(true).unwrap();
        let stop = Arc::new(TestAtomicBool::new(false));
        let stop2 = stop.clone();
        let handle = std::thread::spawn(move || {
            while !stop2.load(Ordering::SeqCst) {
                match listener.accept() {
                    Ok((mut stream, _)) => handle_conn(&mut stream, &handler),
                    Err(e) if e.kind() == std::io::ErrorKind::WouldBlock => {
                        std::thread::sleep(Duration::from_millis(5));
                    }
                    Err(_) => break,
                }
            }
        });
        (stop, handle)
    }

    fn handle_conn(stream: &mut TcpStream, handler: &impl Fn(&str) -> Reply) {
        let _ = stream.set_nonblocking(false);
        let _ = stream.set_read_timeout(Some(Duration::from_secs(5)));
        let mut buf = [0u8; 8192];
        let n = stream.read(&mut buf).unwrap_or(0);
        let req = String::from_utf8_lossy(&buf[..n]);
        let path = req
            .lines()
            .next()
            .and_then(|l| l.split_whitespace().nth(1))
            .unwrap_or("/")
            .to_string();
        let (status, headers, body) = handler(&path);
        let reason = match status {
            200 => "OK",
            302 => "Found",
            404 => "Not Found",
            _ => "Status",
        };
        let mut head = format!(
            "HTTP/1.1 {status} {reason}\r\nContent-Length: {}\r\nConnection: close\r\n",
            body.len()
        );
        for (k, v) in headers {
            head.push_str(&format!("{k}: {v}\r\n"));
        }
        head.push_str("\r\n");
        let _ = stream.write_all(head.as_bytes());
        let _ = stream.write_all(&body);
        let _ = stream.flush();
    }

    fn release_json(base: &str, manifest_path: &str, exe_path: &str, exe_size: usize) -> String {
        format!(
            r#"{{"tag_name":"v9.9.9","published_at":"2026-12-30T19:30:00Z","assets":[{{"name":"update.json","browser_download_url":"{base}{manifest_path}","size":0}},{{"name":"HWWidgetRs.exe","browser_download_url":"{base}{exe_path}","size":{exe_size}}}]}}"#
        )
    }

    #[cfg(windows)]
    #[test]
    fn loopback_check_download_verify() {
        let payload = test_payload();
        let mut tampered_payload = payload.clone();
        tampered_payload[0] ^= 0xff;

        let listener = TcpListener::bind(("127.0.0.1", 0)).unwrap();
        let port = listener.local_addr().unwrap().port();
        let base = format!("http://127.0.0.1:{port}");
        let new_manifest = MANIFEST_NEW.to_string();
        let old_manifest = MANIFEST_OLD.to_string();
        let m = parse_manifest(MANIFEST_NEW.as_bytes()).unwrap();
        let mut sig_chars: Vec<char> = m.signature.chars().collect();
        sig_chars[0] = if sig_chars[0] == '0' { '1' } else { '0' };
        let bad_sig_manifest =
            MANIFEST_NEW.replace(&m.signature, &sig_chars.into_iter().collect::<String>());

        let payload_for_server = payload.clone();
        let base_for_server = base.clone();
        let (stop, handle) = serve(listener, move |path| {
            let b = &base_for_server;
            match path {
                "/latest" => ok_json(&release_json(
                    b,
                    "/update.json",
                    "/download",
                    payload_for_server.len(),
                )),
                "/latest-old" => ok_json(&release_json(
                    b,
                    "/update-old.json",
                    "/download",
                    payload_for_server.len(),
                )),
                "/latest-badsig" => ok_json(&release_json(
                    b,
                    "/update-badsig.json",
                    "/download",
                    payload_for_server.len(),
                )),
                "/latest-badhash" => ok_json(&release_json(
                    b,
                    "/update.json",
                    "/download-tampered",
                    payload_for_server.len(),
                )),
                "/update.json" => ok_json(&new_manifest),
                "/update-old.json" => ok_json(&old_manifest),
                "/update-badsig.json" => ok_json(&bad_sig_manifest),
                "/download" => (
                    302,
                    vec![("Location".to_string(), format!("{b}/asset/HWWidgetRs.exe"))],
                    Vec::new(),
                ),
                "/download-tampered" => (
                    302,
                    vec![("Location".to_string(), format!("{b}/asset/tampered"))],
                    Vec::new(),
                ),
                "/asset/HWWidgetRs.exe" => (200, Vec::new(), payload_for_server.clone()),
                "/asset/tampered" => (200, Vec::new(), tampered_payload.clone()),
                "/loop" => (
                    302,
                    vec![("Location".to_string(), format!("{b}/loop"))],
                    Vec::new(),
                ),
                "/redirect-evil" => (
                    302,
                    vec![(
                        "Location".to_string(),
                        "https://evil.example/update.json".to_string(),
                    )],
                    Vec::new(),
                ),
                _ => (404, Vec::new(), Vec::new()),
            }
        });

        let cfg = |path: &str| FeedConfig {
            feed_url: format!("{base}{path}"),
            allow_local: true,
        };

        // 1) Versione più nuova: check -> pending -> download con redirect -> verifica.
        let outcome = check_remote(&cfg("/latest")).expect("check locale riuscito");
        let CheckOutcome::Available(pending) = outcome else {
            panic!("atteso Available");
        };
        assert_eq!(pending.manifest.version, "9.9.9");
        assert!(pending.exe_url.starts_with(&base));
        let mut progress = Vec::new();
        let data = download_and_verify(&cfg("/latest"), &pending, &mut |p| progress.push(p))
            .expect("download e verifica riusciti");
        assert_eq!(data, payload);
        assert_eq!(progress.first(), Some(&0));
        assert_eq!(progress.last(), Some(&100));
        assert!(
            progress.windows(2).all(|w| w[0] <= w[1]),
            "progress non monotono: {progress:?}"
        );

        // 2) Versione non più nuova -> UpToDate, non errore.
        match check_remote(&cfg("/latest-old")).expect("check vecchia versione") {
            CheckOutcome::UpToDate(m) => assert_eq!(m.version, "1.0.0"),
            CheckOutcome::Available(_) => panic!("versione vecchia trattata come aggiornamento"),
        }

        // 3) Firma non valida -> errore.
        let err = check_remote(&cfg("/latest-badsig")).unwrap_err();
        assert!(err.contains("firma"), "{err}");

        // 4) Exe manomesso -> hash non corrispondente, nessuna installazione.
        let CheckOutcome::Available(pending_bad) = check_remote(&cfg("/latest-badhash")).unwrap()
        else {
            panic!("atteso Available");
        };
        let err =
            download_and_verify(&cfg("/latest-badhash"), &pending_bad, &mut |_| {}).unwrap_err();
        assert!(err.contains("hash"), "{err}");

        // 5) Feed http locale ma allow_local=false -> rifiutato prima della rete.
        let blocked = FeedConfig {
            feed_url: format!("{base}/latest"),
            allow_local: false,
        };
        let err = check_remote(&blocked).unwrap_err();
        assert!(err.contains("non consentito"), "{err}");

        // 6) Più di 5 redirect -> errore.
        let err = fetch_with_redirects(
            &cfg("/loop"),
            &format!("{base}/loop"),
            Duration::from_secs(5),
        )
        .unwrap_err();
        assert!(err.contains("troppi redirect"), "{err}");

        // 7) Redirect verso un host non in allowlist -> rifiutato.
        let err = fetch_with_redirects(
            &cfg("/redirect-evil"),
            &format!("{base}/redirect-evil"),
            Duration::from_secs(5),
        )
        .unwrap_err();
        assert!(err.contains("non consentito"), "{err}");

        stop.store(true, Ordering::SeqCst);
        handle.join().unwrap();
    }
}
