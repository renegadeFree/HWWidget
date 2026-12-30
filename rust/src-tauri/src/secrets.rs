//! Segreti AI: file cifrato con DPAPI CurrentUser + entropia applicativa.
//! Nessun backup, nessuna copia in chiaro, nessun valore restituito all'interfaccia.
//! Qui vive anche la migrazione una-tantum delle chiavi dalla HWWidget classica
//! (`%APPDATA%\HWWidget\keys.dat`, DPAPI CurrentUser senza entropia).

use crate::paths::AppPaths;
use serde::{Deserialize, Serialize};
use std::fs;
use std::io::Write;
use std::path::Path;

const MAGIC: &[u8; 4] = b"HWR1";
const ENTROPY: &[u8] = b"HWWidgetRs.DPAPI.v1";
const MAX_SECRET_FILE: u64 = 128 * 1024;

#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct AiSecrets {
    pub deepseek_api_key: String,
    pub deepseek_usage_token: String,
    pub openai_admin_key: String,
    pub anthropic_admin_key: String,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SecretInput {
    #[serde(default)]
    pub deepseek_api_key: String,
    #[serde(default)]
    pub deepseek_usage_token: String,
    #[serde(default)]
    pub openai_admin_key: String,
    #[serde(default)]
    pub anthropic_admin_key: String,
}

#[derive(Clone, Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SecretsStatus {
    pub deepseek_api_key: bool,
    pub deepseek_usage_token: bool,
    pub openai_admin_key: bool,
    pub anthropic_admin_key: bool,
    pub readable: bool,
    pub error: String,
}

impl AiSecrets {
    pub fn has_any(&self) -> bool {
        !self.deepseek_api_key.is_empty()
            || !self.deepseek_usage_token.is_empty()
            || !self.openai_admin_key.is_empty()
            || !self.anthropic_admin_key.is_empty()
    }

    pub fn normalize(mut self) -> Self {
        self.deepseek_api_key = normalize_secret(&self.deepseek_api_key);
        self.deepseek_usage_token = normalize_token(&self.deepseek_usage_token);
        self.openai_admin_key = normalize_secret(&self.openai_admin_key);
        self.anthropic_admin_key = normalize_secret(&self.anthropic_admin_key);
        self
    }

    pub fn apply_update(mut self, update: &SecretInput) -> Self {
        // Un campo vuoto lascia invariata la chiave salvata (comportamento storico).
        if !update.deepseek_api_key.trim().is_empty() {
            self.deepseek_api_key = normalize_secret(&update.deepseek_api_key);
        }
        if !update.deepseek_usage_token.trim().is_empty() {
            self.deepseek_usage_token = normalize_token(&update.deepseek_usage_token);
        }
        if !update.openai_admin_key.trim().is_empty() {
            self.openai_admin_key = normalize_secret(&update.openai_admin_key);
        }
        if !update.anthropic_admin_key.trim().is_empty() {
            self.anthropic_admin_key = normalize_secret(&update.anthropic_admin_key);
        }
        self
    }
}

/// Rimuove spazi/controlli e rifiuta valori che possano iniettare header o file.
pub fn normalize_secret(raw: &str) -> String {
    let t = raw.trim();
    if t.is_empty() || t.len() > 8192 {
        return String::new();
    }
    if t.chars().any(|c| c.is_control()) {
        return String::new();
    }
    t.to_string()
}

/// Accetta anche l'output JSON della console (`{"value":"..."}`) e gli apici.
pub fn normalize_token(raw: &str) -> String {
    let mut t = raw.trim().trim_matches(|c| c == '"' || c == '\'').to_string();
    if t.starts_with('{') {
        if let Ok(v) = serde_json::from_str::<serde_json::Value>(&t) {
            if let Some(inner) = v.get("value").and_then(|x| x.as_str()) {
                t = inner.trim().trim_matches(|c| c == '"' || c == '\'').to_string();
            }
        }
    }
    normalize_secret(&t)
}

#[cfg(windows)]
mod dpapi {
    use std::ffi::c_void;
    use std::ptr;

    #[repr(C)]
    struct DataBlob {
        cb_data: u32,
        pb_data: *mut u8,
    }

    #[link(name = "crypt32")]
    extern "system" {
        fn CryptProtectData(
            data_in: *const DataBlob,
            data_descr: *const u16,
            entropy: *const DataBlob,
            reserved: *mut c_void,
            prompt: *mut c_void,
            flags: u32,
            data_out: *mut DataBlob,
        ) -> i32;
        fn CryptUnprotectData(
            data_in: *const DataBlob,
            data_descr: *mut *mut u16,
            entropy: *const DataBlob,
            reserved: *mut c_void,
            prompt: *mut c_void,
            flags: u32,
            data_out: *mut DataBlob,
        ) -> i32;
    }

    #[link(name = "kernel32")]
    extern "system" {
        fn LocalFree(hmem: *mut c_void) -> *mut c_void;
    }

    const CRYPTPROTECT_UI_FORBIDDEN: u32 = 0x1;

    fn blob(bytes: &[u8]) -> DataBlob {
        DataBlob {
            cb_data: bytes.len() as u32,
            pb_data: bytes.as_ptr() as *mut u8,
        }
    }

    pub fn protect(plain: &[u8], entropy: &[u8]) -> Result<Vec<u8>, String> {
        let input = blob(plain);
        let ent = blob(entropy);
        let mut out = DataBlob { cb_data: 0, pb_data: ptr::null_mut() };
        let ok = unsafe {
            CryptProtectData(
                &input,
                ptr::null(),
                &ent,
                ptr::null_mut(),
                ptr::null_mut(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        };
        if ok == 0 {
            return Err("cifratura DPAPI non riuscita".into());
        }
        let result = unsafe { std::slice::from_raw_parts(out.pb_data, out.cb_data as usize) }.to_vec();
        unsafe { LocalFree(out.pb_data as *mut c_void) };
        Ok(result)
    }

    pub fn unprotect(cipher: &[u8], entropy: &[u8]) -> Result<Vec<u8>, String> {
        let input = blob(cipher);
        let ent = blob(entropy);
        let mut out = DataBlob { cb_data: 0, pb_data: ptr::null_mut() };
        let ok = unsafe {
            CryptUnprotectData(
                &input,
                ptr::null_mut(),
                &ent,
                ptr::null_mut(),
                ptr::null_mut(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        };
        if ok == 0 {
            return Err("decifratura DPAPI non riuscita".into());
        }
        let result = unsafe { std::slice::from_raw_parts(out.pb_data, out.cb_data as usize) }.to_vec();
        unsafe { LocalFree(out.pb_data as *mut c_void) };
        Ok(result)
    }

    /// La versione classica cifra con DPAPI senza entropia (`pOptionalEntropy = null`).
    pub fn unprotect_no_entropy(cipher: &[u8]) -> Result<Vec<u8>, String> {
        let input = blob(cipher);
        let mut out = DataBlob { cb_data: 0, pb_data: ptr::null_mut() };
        let ok = unsafe {
            CryptUnprotectData(
                &input,
                ptr::null_mut(),
                ptr::null(),
                ptr::null_mut(),
                ptr::null_mut(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        };
        if ok == 0 {
            return Err("decifratura DPAPI non riuscita".into());
        }
        let result = unsafe { std::slice::from_raw_parts(out.pb_data, out.cb_data as usize) }.to_vec();
        unsafe { LocalFree(out.pb_data as *mut c_void) };
        Ok(result)
    }

    #[cfg(test)]
    pub fn protect_no_entropy(plain: &[u8]) -> Result<Vec<u8>, String> {
        let input = blob(plain);
        let mut out = DataBlob { cb_data: 0, pb_data: ptr::null_mut() };
        let ok = unsafe {
            CryptProtectData(
                &input,
                ptr::null(),
                ptr::null(),
                ptr::null_mut(),
                ptr::null_mut(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        };
        if ok == 0 {
            return Err("cifratura DPAPI non riuscita".into());
        }
        let result = unsafe { std::slice::from_raw_parts(out.pb_data, out.cb_data as usize) }.to_vec();
        unsafe { LocalFree(out.pb_data as *mut c_void) };
        Ok(result)
    }
}

#[cfg(not(windows))]
mod dpapi {
    pub fn protect(plain: &[u8], _entropy: &[u8]) -> Result<Vec<u8>, String> {
        Ok(plain.to_vec())
    }
    pub fn unprotect(cipher: &[u8], _entropy: &[u8]) -> Result<Vec<u8>, String> {
        Ok(cipher.to_vec())
    }
    pub fn unprotect_no_entropy(cipher: &[u8]) -> Result<Vec<u8>, String> {
        Ok(cipher.to_vec())
    }
    #[cfg(test)]
    pub fn protect_no_entropy(plain: &[u8]) -> Result<Vec<u8>, String> {
        Ok(plain.to_vec())
    }
}

fn read_limited(path: &Path, max: u64) -> Result<Vec<u8>, String> {
    let meta = fs::metadata(path).map_err(|e| e.to_string())?;
    if meta.len() > max {
        return Err("file segreti troppo grande".into());
    }
    fs::read(path).map_err(|e| e.to_string())
}

/// Legge i segreti; se il file non esiste restituisce un insieme vuoto.
pub fn load_secrets(paths: &AppPaths) -> Result<AiSecrets, String> {
    let path = &paths.secrets_file;
    if !path.exists() {
        return Ok(AiSecrets::default());
    }
    let bytes = read_limited(path, MAX_SECRET_FILE)?;
    if bytes.len() < MAGIC.len() + 8 || &bytes[..MAGIC.len()] != MAGIC {
        return Err("file segreti non riconosciuto".into());
    }
    let plain = dpapi::unprotect(&bytes[MAGIC.len()..], ENTROPY)?;
    let secrets: AiSecrets = serde_json::from_slice(&plain).map_err(|_| "contenuto segreti non valido".to_string())?;
    Ok(secrets.normalize())
}

pub fn save_secrets(paths: &AppPaths, secrets: &AiSecrets) -> Result<(), String> {
    let clean = secrets.clone().normalize();
    let plain = serde_json::to_vec(&clean).map_err(|e| e.to_string())?;
    let cipher = dpapi::protect(&plain, ENTROPY)?;
    let mut out = Vec::with_capacity(MAGIC.len() + cipher.len());
    out.extend_from_slice(MAGIC);
    out.extend_from_slice(&cipher);
    fs::create_dir_all(&paths.data_dir).map_err(|e| e.to_string())?;
    let mut file = fs::File::create(&paths.secrets_file).map_err(|e| format!("scrittura segreti non riuscita: {e}"))?;
    file.write_all(&out).map_err(|e| e.to_string())?;
    file.sync_all().map_err(|e| e.to_string())?;
    Ok(())
}

pub fn clear_secrets(paths: &AppPaths) -> Result<(), String> {
    let path = &paths.secrets_file;
    if path.exists() {
        // Sovrascrive prima di rimuovere; nessun backup viene creato.
        if let Ok(meta) = fs::metadata(path) {
            if let Ok(mut file) = fs::OpenOptions::new().write(true).open(path) {
                let junk = vec![0xA5u8; meta.len().min(8192) as usize];
                let mut left = meta.len();
                while left > 0 {
                    let n = left.min(junk.len() as u64) as usize;
                    if file.write_all(&junk[..n]).is_err() {
                        break;
                    }
                    left -= n as u64;
                }
                let _ = file.sync_all();
            }
        }
        fs::remove_file(path).map_err(|e| format!("rimozione segreti non riuscita: {e}"))?;
    }
    Ok(())
}

/// Campi di `keys.dat` della HWWidget classica (PascalCase; accettiamo anche camelCase).
#[derive(Debug, Default, Deserialize)]
#[serde(default)]
struct LegacyKeys {
    #[serde(rename = "DeepSeek", alias = "deepseek")]
    deepseek: String,
    #[serde(rename = "DeepSeekUsage", alias = "deepseekUsage")]
    deepseek_usage: String,
    #[serde(rename = "OpenAi", alias = "openAi", alias = "openai")]
    openai: String,
    #[serde(rename = "Anthropic", alias = "anthropic")]
    anthropic: String,
}

impl LegacyKeys {
    fn into_secrets(self) -> AiSecrets {
        AiSecrets {
            deepseek_api_key: normalize_secret(&self.deepseek),
            deepseek_usage_token: normalize_token(&self.deepseek_usage),
            openai_admin_key: normalize_secret(&self.openai),
            anthropic_admin_key: normalize_secret(&self.anthropic),
        }
    }
}

/// Legge le chiavi dalla versione classica in una cartella dati (per i test e per
/// `%APPDATA%\HWWidget`). Prova `keys.dat`, poi `.bak`; file mancante o illeggibile → None.
pub fn load_legacy_keys_from(dir: &Path) -> Option<AiSecrets> {
    for name in ["keys.dat", "keys.dat.bak"] {
        let path = dir.join(name);
        let Ok(bytes) = read_limited(&path, MAX_SECRET_FILE) else { continue };
        let Ok(plain) = dpapi::unprotect_no_entropy(&bytes) else { continue };
        let Ok(keys) = serde_json::from_slice::<LegacyKeys>(&plain) else { continue };
        let secrets = keys.into_secrets();
        if secrets.has_any() {
            return Some(secrets);
        }
    }
    None
}

pub fn load_legacy_keys() -> Option<AiSecrets> {
    load_legacy_keys_from(&crate::store::default_legacy_dir())
}

/// Ci sono chiavi importabili dalla versione classica?
pub fn legacy_available() -> bool {
    load_legacy_keys().is_some()
}

/// Unisce le chiavi classiche al profilo nuovo senza mai declassare un valore valido:
/// la chiave API DeepSeek classica sostituisce solo una chiave mancante o non `sk-`;
/// token/OpenAI/Anthropic si copiano solo se il nuovo campo è vuoto.
pub fn merge_legacy(current: &AiSecrets, legacy: &AiSecrets) -> AiSecrets {
    let mut out = current.clone();
    let classic_key = legacy.deepseek_api_key.trim();
    if classic_key.starts_with("sk-") && classic_key.len() > 8 && !out.deepseek_api_key.starts_with("sk-") {
        out.deepseek_api_key = classic_key.to_string();
    }
    if out.deepseek_usage_token.is_empty() {
        out.deepseek_usage_token = legacy.deepseek_usage_token.clone();
    }
    if out.openai_admin_key.is_empty() {
        out.openai_admin_key = legacy.openai_admin_key.clone();
    }
    if out.anthropic_admin_key.is_empty() {
        out.anthropic_admin_key = legacy.anthropic_admin_key.clone();
    }
    out.normalize()
}

/// Migrazione una-tantum all'avvio: copia le chiavi classiche nel nuovo profilo se
/// presenti. Ritorna `true` se il file dei segreti è stato scritto.
pub fn migrate_legacy_keys(paths: &AppPaths) -> Result<bool, String> {
    let Some(legacy) = load_legacy_keys() else { return Ok(false) };
    let current = load_secrets(paths).unwrap_or_default();
    let merged = merge_legacy(&current, &legacy);
    if merged == current {
        return Ok(false);
    }
    save_secrets(paths, &merged)?;
    Ok(true)
}

pub fn status(paths: &AppPaths) -> (SecretsStatus, AiSecrets) {
    match load_secrets(paths) {
        Ok(s) => {
            let st = SecretsStatus {
                deepseek_api_key: !s.deepseek_api_key.is_empty(),
                deepseek_usage_token: !s.deepseek_usage_token.is_empty(),
                openai_admin_key: !s.openai_admin_key.is_empty(),
                anthropic_admin_key: !s.anthropic_admin_key.is_empty(),
                readable: true,
                error: String::new(),
            };
            (st, s)
        }
        Err(e) => (
            SecretsStatus {
                readable: false,
                error: e,
                ..Default::default()
            },
            AiSecrets::default(),
        ),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn secret_normalization_rejects_controls_and_trims() {
        assert_eq!(normalize_secret("  sk-abc  "), "sk-abc");
        assert_eq!(normalize_secret("sk-\r\nX-Evil: 1"), "");
        assert_eq!(normalize_secret(&"a".repeat(9000)), "");
    }

    #[test]
    fn token_accepts_console_json_and_quotes() {
        assert_eq!(normalize_token("\"abc123\""), "abc123");
        assert_eq!(
            normalize_token(r#"{"value":"tok-xyz","other":1}"#),
            "tok-xyz"
        );
        assert_eq!(normalize_token("  tok-plain  "), "tok-plain");
    }

    #[test]
    fn empty_update_fields_keep_existing_values() {
        let existing = AiSecrets {
            deepseek_api_key: "k1".into(),
            openai_admin_key: "o1".into(),
            ..Default::default()
        };
        let merged = existing.apply_update(&SecretInput {
            deepseek_api_key: "".into(),
            openai_admin_key: " o2 ".into(),
            ..Default::default()
        });
        assert_eq!(merged.deepseek_api_key, "k1");
        assert_eq!(merged.openai_admin_key, "o2");
    }

    #[cfg(windows)]
    #[test]
    fn dpapi_roundtrip_and_store() {
        let bytes = dpapi::protect(b"segretissimo", ENTROPY).unwrap();
        assert_ne!(&bytes[..], b"segretissimo");
        assert_eq!(dpapi::unprotect(&bytes, ENTROPY).unwrap(), b"segretissimo");
        assert!(dpapi::unprotect(&bytes, b"altra-entropia").is_err());

        let dir = std::env::temp_dir().join(format!("hwwidget-secrets-{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        let paths = AppPaths::from_data_dir(dir.clone());
        let secrets = AiSecrets {
            deepseek_api_key: "sk-test".into(),
            ..Default::default()
        };
        save_secrets(&paths, &secrets).unwrap();
        let raw = fs::read(&paths.secrets_file).unwrap();
        assert_eq!(&raw[..4], MAGIC);
        assert!(!raw.windows(7).any(|w| w == b"sk-test"));
        let (st, loaded) = status(&paths);
        assert!(st.deepseek_api_key && !st.openai_admin_key && st.readable);
        assert_eq!(loaded.deepseek_api_key, "sk-test");
        clear_secrets(&paths).unwrap();
        assert!(!paths.secrets_file.exists());
        let _ = fs::remove_dir_all(dir);
    }

    #[test]
    fn legacy_merge_replaces_only_missing_or_invalid_deepseek_key() {
        let current = AiSecrets {
            deepseek_api_key: "00000000-0000-0000-0000-000000000000".into(),
            deepseek_usage_token: "tok-nuovo".into(),
            ..Default::default()
        };
        let legacy = AiSecrets {
            // Chiave fittizia (non esadecimale): non deve somigliare a una chiave reale.
            deepseek_api_key: "sk-finta-nuova-chiave-0001".into(),
            deepseek_usage_token: "tok-vecchio".into(),
            openai_admin_key: "openai-vecchia".into(),
            ..Default::default()
        };
        let merged = merge_legacy(&current, &legacy);
        assert_eq!(merged.deepseek_api_key, legacy.deepseek_api_key);
        // Il token nuovo (funzionante) non viene sovrascritto.
        assert_eq!(merged.deepseek_usage_token, "tok-nuovo");
        assert_eq!(merged.openai_admin_key, "openai-vecchia");

        // Con una chiave nuova valida si tiene quella.
        let valid_current = AiSecrets {
            deepseek_api_key: "sk-nuovachiave".into(),
            ..Default::default()
        };
        assert_eq!(merge_legacy(&valid_current, &legacy).deepseek_api_key, "sk-nuovachiave");

        // Una chiave classica che non è `sk-` non viene importata.
        let bad_legacy = AiSecrets { deepseek_api_key: "non-una-chiave".into(), ..Default::default() };
        let empty = AiSecrets::default();
        assert_eq!(merge_legacy(&empty, &bad_legacy).deepseek_api_key, "");
    }

    #[cfg(windows)]
    #[test]
    fn legacy_keys_file_uses_entropy_free_dpapi_and_parses_pascal_case() {
        let dir = std::env::temp_dir().join(format!("hwwidget-legacykeys-{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        let json = r#"{"DeepSeek":"sk-finta-legacy-chiave-0001","OpenAi":"","Anthropic":"","DeepSeekUsage":"tok-legacy","RefreshMinutes":15,"CheckUpdatesOnStartup":true}"#;
        let cipher = dpapi::protect_no_entropy(json.as_bytes()).unwrap();
        fs::write(dir.join("keys.dat"), &cipher).unwrap();
        // DPAPI con entropia diversa non deve leggere il file classico.
        assert!(dpapi::unprotect(&cipher, ENTROPY).is_err());
        let loaded = load_legacy_keys_from(&dir).expect("chiavi classiche leggibili");
        assert_eq!(loaded.deepseek_api_key, "sk-finta-legacy-chiave-0001");
        assert_eq!(loaded.deepseek_usage_token, "tok-legacy");
        assert!(loaded.openai_admin_key.is_empty());

        // File principale corrotto: si usa il .bak come la classica.
        fs::write(dir.join("keys.dat"), b"rotto").unwrap();
        fs::write(dir.join("keys.dat.bak"), &cipher).unwrap();
        assert!(load_legacy_keys_from(&dir).is_some());
        let _ = fs::remove_dir_all(dir);
    }
}
