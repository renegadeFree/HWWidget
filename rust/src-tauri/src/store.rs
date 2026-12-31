//! Persistenza locale: scrittura atomica, backup delle impostazioni, preferenze e
//! import esplicito dei soli widget dalla vecchia HWWidget.

use crate::model::{clean_text, is_valid_widget_id, WidgetConfig};
use crate::paths::AppPaths;
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use std::fs;
use std::io::{self, Read, Write};
use std::path::{Path, PathBuf};
use std::sync::{Mutex, MutexGuard};

/// Serializza le scritture su disco: i comandi Tauri asincroni possono salvare lo
/// stesso widget in parallelo (editor + auto-grow), e due `MoveFileExW` concorrenti
/// sullo stesso file possono fallire. Le operazioni sono brevi: un lock globale basta.
static STORE_LOCK: Mutex<()> = Mutex::new(());

fn store_guard() -> MutexGuard<'static, ()> {
    STORE_LOCK.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
}

pub const MAX_SETTINGS_BYTES: u64 = 256 * 1024;
pub const MAX_PREFS_BYTES: u64 = 64 * 1024;

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Preferences {
    pub language: String,
    pub ai_refresh_minutes: u32,
    /// Aggiornamenti automatici: controllo all'avvio e ogni 6 h, download, verifica
    /// della firma e installazione con riavvio. Attivo di default.
    pub auto_update: bool,
    pub autostart: bool,
    pub hud_hotkey: String,
    pub reduce_motion: bool,
    /// Preferenze globali dell'Hub (pagina Aspetto).
    pub theme: String,
    pub accent: String,
    pub ui_scale: f64,
    pub default_backdrop: String,
    pub default_panel_opacity: f64,
    /// Raggio angoli globale dei widget (px): `-1` = automatico (segui Windhawk/Windows),
    /// `0..=40` = raggio manuale. I widget possono avere un override (`cornerRadius`).
    pub widget_corner_radius: f64,
    /// Migrazioni una-tantum della 2.3.0: chiavi importate dalla versione classica e
    /// widget sbloccati (i widget importati dalla classica erano `locked=true`).
    pub legacy_keys_imported: bool,
    pub locked_cleared: bool,
}

impl Default for Preferences {
    fn default() -> Self {
        Self {
            language: "it".into(),
            ai_refresh_minutes: 15,
            auto_update: true,
            autostart: false,
            hud_hotkey: "Ctrl+Alt+H".into(),
            reduce_motion: false,
            theme: "dark".into(),
            accent: "#4CC2FF".into(),
            ui_scale: 1.0,
            default_backdrop: "blur".into(),
            default_panel_opacity: 0.45,
            widget_corner_radius: crate::corners::AUTO,
            legacy_keys_imported: false,
            locked_cleared: false,
        }
    }
}

impl Preferences {
    pub fn sanitized(mut self) -> Self {
        if !matches!(self.language.as_str(), "it" | "en") {
            self.language = "it".into();
        }
        if ![5, 15, 60, 180].contains(&self.ai_refresh_minutes) {
            self.ai_refresh_minutes = 15;
        }
        // auto_update resta la scelta dell'utente (default: attivo).
        self.hud_hotkey = clean_text(&self.hud_hotkey, 32);
        if self.hud_hotkey.is_empty() {
            self.hud_hotkey = "Ctrl+Alt+H".into();
        }
        if !matches!(self.theme.as_str(), "system" | "dark" | "light") {
            self.theme = "dark".into();
        }
        if !crate::model::is_valid_color(&self.accent) || self.accent == "auto" {
            self.accent = "#4CC2FF".into();
        }
        if !matches!(self.ui_scale, 0.9 | 1.0 | 1.1 | 1.25) {
            self.ui_scale = 1.0;
        }
        if !matches!(self.default_backdrop.as_str(), "blur" | "mica" | "micaalt" | "acrylic" | "none") {
            self.default_backdrop = "blur".into();
        }
        if !self.default_panel_opacity.is_finite() {
            self.default_panel_opacity = 0.45;
        }
        self.default_panel_opacity = self.default_panel_opacity.clamp(0.3, 1.0);
        if !self.widget_corner_radius.is_finite() || self.widget_corner_radius < 0.0 {
            self.widget_corner_radius = crate::corners::AUTO;
        } else {
            self.widget_corner_radius = self
                .widget_corner_radius
                .round()
                .clamp(0.0, crate::corners::MAX_RADIUS);
        }
        self
    }
}

fn read_limited(path: &Path, max_bytes: u64) -> io::Result<Vec<u8>> {
    let meta = fs::metadata(path)?;
    if meta.len() > max_bytes {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            format!("file troppo grande ({} byte)", meta.len()),
        ));
    }
    let mut file = fs::File::open(path)?;
    let mut buf = Vec::with_capacity(meta.len() as usize);
    file.read_to_end(&mut buf)?;
    if buf.len() as u64 > max_bytes {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "file troppo grande"));
    }
    Ok(buf)
}

#[cfg(windows)]
fn replace_file_atomic(tmp: &Path, target: &Path) -> io::Result<()> {
    use std::os::windows::ffi::OsStrExt;
    #[link(name = "kernel32")]
    extern "system" {
        fn MoveFileExW(existing: *const u16, new_name: *const u16, flags: u32) -> i32;
    }
    const MOVEFILE_REPLACE_EXISTING: u32 = 0x1;
    const MOVEFILE_WRITE_THROUGH: u32 = 0x8;
    let from: Vec<u16> = tmp.as_os_str().encode_wide().chain(Some(0)).collect();
    let to: Vec<u16> = target.as_os_str().encode_wide().chain(Some(0)).collect();
    let ok = unsafe {
        MoveFileExW(
            from.as_ptr(),
            to.as_ptr(),
            MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH,
        )
    };
    if ok == 0 {
        Err(io::Error::last_os_error())
    } else {
        Ok(())
    }
}

#[cfg(not(windows))]
fn replace_file_atomic(tmp: &Path, target: &Path) -> io::Result<()> {
    fs::rename(tmp, target)
}

/// Scrittura atomica: file temporaneo nella stessa cartella, flush su disco, poi
/// replace. Se `backup` è indicato, il file precedente viene ruotato lì.
pub fn atomic_write(path: &Path, data: &[u8], backup: Option<&Path>) -> io::Result<()> {
    let dir = path
        .parent()
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidInput, "percorso senza cartella"))?;
    fs::create_dir_all(dir)?;
    let name = path
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("settings.json");
    let tmp = dir.join(format!(".{name}.{}.tmp", unique_suffix()));
    {
        let mut file = fs::File::create(&tmp)?;
        file.write_all(data)?;
        file.sync_all()?;
    }
    if let Some(backup) = backup {
        if path.exists() {
            let _ = fs::copy(path, backup);
        }
    }
    let result = replace_file_atomic(&tmp, path);
    let _ = fs::remove_file(&tmp);
    result
}

fn unique_suffix() -> String {
    use std::time::{SystemTime, UNIX_EPOCH};
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_nanos())
        .unwrap_or(0);
    format!("{:x}{:x}", std::process::id(), nanos & 0xffff_ffff)
}

fn backup_path(path: &Path) -> PathBuf {
    let mut name = path.as_os_str().to_os_string();
    name.push(".bak");
    PathBuf::from(name)
}

/// Carica i widget: file principale, fallback al `.bak` solo per le impostazioni.
/// Restituisce anche gli avvisi leggibili (mai contenuto di file o segreti).
pub fn load_widgets(paths: &AppPaths) -> (Vec<WidgetConfig>, Vec<String>) {
    let mut widgets = Vec::new();
    let mut warnings = Vec::new();
    if let Err(e) = paths.ensure_dirs() {
        warnings.push(format!("cartella dati non accessibile: {e}"));
        return (widgets, warnings);
    }
    let entries = match fs::read_dir(&paths.widgets_dir) {
        Ok(e) => e,
        Err(e) => {
            warnings.push(format!("cartella widget non leggibile: {e}"));
            return (widgets, warnings);
        }
    };
    let mut files: Vec<PathBuf> = entries
        .filter_map(|e| e.ok())
        .map(|e| e.path())
        .filter(|p| {
            p.extension().and_then(|e| e.to_str()) == Some("json")
                && p.file_name()
                    .and_then(|n| n.to_str())
                    .map(|n| n.starts_with("settings"))
                    .unwrap_or(false)
        })
        .collect();
    files.sort();

    let mut seen: HashSet<String> = HashSet::new();
    for file in files {
        let parsed = parse_widget_file(&file);
        let (mut config, used_backup) = match parsed {
            Ok(v) => (v, false),
            Err(primary) => {
                let bak = backup_path(&file);
                match parse_widget_file(&bak) {
                    Ok(v) => {
                        warnings.push(format!(
                            "{} illeggibile ({primary}); recuperato dal backup",
                            file.file_name().and_then(|n| n.to_str()).unwrap_or("file")
                        ));
                        (v, true)
                    }
                    Err(_) => {
                        warnings.push(format!(
                            "{} ignorato: {primary}",
                            file.file_name().and_then(|n| n.to_str()).unwrap_or("file")
                        ));
                        continue;
                    }
                }
            }
        };
        config = config.sanitized();
        if !seen.insert(config.id.clone()) {
            warnings.push(format!("widget con id duplicato ignorato: {}", config.id));
            continue;
        }
        if used_backup {
            let _ = save_widget(paths, &config);
        } else {
            // Riallinea il nome file all'id normalizzato.
            let expected = paths.widget_file(&config.id);
            if expected != file {
                let _ = fs::remove_file(&file);
                let _ = save_widget(paths, &config);
            }
        }
        widgets.push(config);
    }

    widgets.sort_by(|a, b| {
        let am = (a.id != "main") as u8;
        let bm = (b.id != "main") as u8;
        am.cmp(&bm).then_with(|| a.id.cmp(&b.id))
    });
    (widgets, warnings)
}

fn parse_widget_file(path: &Path) -> Result<WidgetConfig, String> {
    let bytes = read_limited(path, MAX_SETTINGS_BYTES).map_err(|e| e.to_string())?;
    let text = String::from_utf8(bytes).map_err(|_| "contenuto non UTF-8".to_string())?;
    serde_json::from_str::<WidgetConfig>(&text).map_err(|e| format!("JSON non valido: {e}"))
}

pub fn save_widget(paths: &AppPaths, config: &WidgetConfig) -> Result<WidgetConfig, String> {
    let _guard = store_guard();
    let clean = config.clone().sanitized();
    let path = paths.widget_file(&clean.id);
    let bak = backup_path(&path);
    let json = serde_json::to_vec_pretty(&clean).map_err(|e| e.to_string())?;
    atomic_write(&path, &json, Some(&bak)).map_err(|e| format!("salvataggio non riuscito: {e}"))?;
    Ok(clean)
}

pub fn delete_widget(paths: &AppPaths, id: &str) -> Result<(), String> {
    let _guard = store_guard();
    if !is_valid_widget_id(id) {
        return Err("id widget non valido".into());
    }
    let path = paths.widget_file(id);
    let _ = fs::remove_file(backup_path(&path));
    match fs::remove_file(&path) {
        Ok(()) => Ok(()),
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(()),
        Err(e) => Err(format!("eliminazione non riuscita: {e}")),
    }
}

pub fn next_widget_id(existing: &[WidgetConfig], base: &str) -> String {
    let mut base = base
        .to_ascii_lowercase()
        .chars()
        .filter(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || *c == '-' || *c == '_')
        .collect::<String>();
    if base.is_empty() {
        base = "widget".into();
    }
    base.truncate(24);
    let ids: HashSet<&str> = existing.iter().map(|w| w.id.as_str()).collect();
    if !ids.contains(base.as_str()) && base != "main" {
        return base;
    }
    for n in 2..=9999 {
        let candidate = format!("{base}-{n}");
        if !ids.contains(candidate.as_str()) {
            return candidate;
        }
    }
    format!("widget-{}", unique_suffix())
}

pub fn load_preferences(paths: &AppPaths) -> (Preferences, Option<String>) {
    let path = &paths.preferences_file;
    match read_limited(path, MAX_PREFS_BYTES) {
        Ok(bytes) => match serde_json::from_slice::<Preferences>(&bytes) {
            Ok(p) => (p.sanitized(), None),
            Err(e) => (
                Preferences::default(),
                Some(format!("preferenze non valide, uso i valori predefiniti: {e}")),
            ),
        },
        Err(e) if e.kind() == io::ErrorKind::NotFound => (Preferences::default(), None),
        Err(e) => (
            Preferences::default(),
            Some(format!("preferenze non leggibili: {e}")),
        ),
    }
}

pub fn save_preferences(paths: &AppPaths, prefs: &Preferences) -> Result<Preferences, String> {
    let _guard = store_guard();
    let clean = prefs.clone().sanitized();
    let json = serde_json::to_vec_pretty(&clean).map_err(|e| e.to_string())?;
    atomic_write(&paths.preferences_file, &json, None)
        .map_err(|e| format!("salvataggio preferenze non riuscito: {e}"))?;
    Ok(clean)
}

// ------------------------------------------------------------------ legacy import

pub fn default_legacy_dir() -> PathBuf {
    if let Ok(appdata) = std::env::var("APPDATA") {
        if !appdata.trim().is_empty() {
            return PathBuf::from(appdata).join("HWWidget");
        }
    }
    PathBuf::from(".")
}

#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ImportReport {
    pub imported: usize,
    pub skipped: usize,
    pub messages: Vec<String>,
}

fn value_str(v: &serde_json::Value, keys: &[&str]) -> String {
    for k in keys {
        if let Some(s) = v.get(*k).and_then(|x| x.as_str()) {
            return s.to_string();
        }
    }
    String::new()
}

fn value_bool(v: &serde_json::Value, keys: &[&str], fallback: bool) -> bool {
    for k in keys {
        if let Some(b) = v.get(*k).and_then(|x| x.as_bool()) {
            return b;
        }
    }
    fallback
}

fn value_f64(v: &serde_json::Value, keys: &[&str], fallback: f64) -> f64 {
    for k in keys {
        if let Some(n) = v.get(*k).and_then(|x| x.as_f64()) {
            return n;
        }
    }
    fallback
}

fn value_u32(v: &serde_json::Value, keys: &[&str], fallback: u32) -> u32 {
    for k in keys {
        if let Some(n) = v.get(*k).and_then(|x| x.as_u64()) {
            if n <= u32::MAX as u64 {
                return n as u32;
            }
        }
    }
    fallback
}

fn value_string_list(v: &serde_json::Value, keys: &[&str]) -> Vec<String> {
    for k in keys {
        if let Some(arr) = v.get(*k).and_then(|x| x.as_array()) {
            return arr
                .iter()
                .filter_map(|x| x.as_str().map(|s| s.to_string()))
                .collect();
        }
    }
    Vec::new()
}

fn value_map_f64(v: &serde_json::Value, keys: &[&str]) -> std::collections::HashMap<String, f64> {
    for k in keys {
        if let Some(obj) = v.get(*k).and_then(|x| x.as_object()) {
            return obj
                .iter()
                .filter_map(|(k, x)| x.as_f64().map(|n| (k.clone(), n)))
                .collect();
        }
    }
    std::collections::HashMap::new()
}

fn value_map_str(v: &serde_json::Value, keys: &[&str]) -> std::collections::HashMap<String, String> {
    for k in keys {
        if let Some(obj) = v.get(*k).and_then(|x| x.as_object()) {
            return obj
                .iter()
                .filter_map(|(k, x)| x.as_str().map(|s| (k.clone(), s.to_string())))
                .collect();
        }
    }
    std::collections::HashMap::new()
}

/// Converte un widget della vecchia HWWidget (campi abbreviati) nel nuovo schema.
pub fn convert_legacy(old: &serde_json::Value, id: &str) -> Result<WidgetConfig, String> {
    use crate::model::{AppTheme, BackdropKind, GraphStyle, WidgetLayout};
    if !old.is_object() {
        return Err("radice non valida".into());
    }
    let mut c = WidgetConfig {
        id: id.to_string(),
        name: clean_text(&value_str(old, &["name", "Name"]), 64),
        has_position: value_bool(old, &["hasPos", "HasPos"], false),
        monitor: Some(value_str(old, &["monitor", "Monitor"]))
            .filter(|s| !s.is_empty()),
        offset_x: value_f64(old, &["offX", "OffX"], 0.0),
        offset_y: value_f64(old, &["offY", "OffY"], 0.0),
        width: value_f64(old, &["width", "Width"], 360.0),
        height: value_f64(old, &["height", "Height"], 170.0),
        show_network: value_bool(old, &["showNet", "ShowNet"], true),
        show_cpu: value_bool(old, &["showCpu", "ShowCpu"], true),
        show_gpu: value_bool(old, &["showGpu", "ShowGpu"], true),
        show_ram: value_bool(old, &["showRam", "ShowRam"], true),
        show_disk: value_bool(old, &["showDisk", "ShowDisk"], true),
        show_ai: value_bool(old, &["showAi", "ShowAi"], false),
        show_deepseek: value_bool(old, &["showDs", "ShowDs"], false),
        show_secondary: value_bool(old, &["showSecondary", "ShowSecondary"], true),
        show_title: value_bool(old, &["showTitle", "ShowTitle"], false),
        ai_providers: {
            let list = value_string_list(old, &["aiProviders", "AiProviders"]);
            if list.is_empty() {
                vec!["deepseek".into(), "openai".into(), "anthropic".into()]
            } else {
                list
            }
        },
        ai_budgets: value_map_f64(old, &["aiBudgets", "AiBudgets"]),
        order: value_string_list(old, &["order", "Order"]),
        layout: match value_str(old, &["layout", "Layout"]).to_lowercase().as_str() {
            "cards" => WidgetLayout::Cards,
            "tiles" => WidgetLayout::Tiles,
            "panel" => WidgetLayout::Panel,
            "panelgraph" => WidgetLayout::PanelGraph,
            _ => WidgetLayout::Rows,
        },
        graph_style: match value_str(old, &["graphStyleName", "GraphStyleName"]).to_lowercase().as_str() {
            "line" => GraphStyle::Line,
            "bars" => GraphStyle::Bars,
            "step" => GraphStyle::Step,
            _ => GraphStyle::Area,
        },
        theme: match value_str(old, &["theme", "Theme"]).to_lowercase().as_str() {
            "dark" => AppTheme::Dark,
            "light" => AppTheme::Light,
            _ => AppTheme::System,
        },
        backdrop: match value_str(old, &["backdrop", "Backdrop"]).to_lowercase().as_str() {
            "mica" => BackdropKind::Mica,
            "micaalt" => BackdropKind::MicaAlt,
            "acrylic" => BackdropKind::Acrylic,
            "none" => BackdropKind::None,
            _ => BackdropKind::Blur,
        },
        panel_opacity: value_f64(old, &["panelOpacity", "PanelOpacity"], 0.45),
        text_scale: value_f64(old, &["textScale", "TextScale"], 1.0),
        row_scale: value_f64(old, &["rowScale", "RowScale"], 1.0),
        ui_scale: value_f64(old, &["uiScale", "UiScale"], 1.0),
        colors: value_map_str(old, &["colors", "Colors"]),
        graph_width_scale: value_f64(old, &["graphWidthScale", "GraphWidthScale"], 1.0),
        graph_height_scale: value_f64(old, &["graphHeightScale", "GraphHeightScale"], 1.0),
        graph_seconds: value_u32(old, &["graphSeconds", "GraphSeconds"], 60),
        interval_seconds: value_f64(old, &["intervalSeconds", "IntervalSeconds"], 1.0),
        topmost: value_bool(old, &["topmost", "Topmost"], true),
        keep_on_desktop: value_bool(old, &["keepOnDesktop", "KeepOnDesktop"], false),
        // I widget importati dalla classica partono sbloccati (la classica li bloccava
        // di default e l'utente non trovava il modo di ridimensionarli); «Blocca posizione
        // e dimensioni» nel menu contestuale resta disponibile.
        locked: false,
        click_through: value_bool(old, &["clickThrough", "ClickThrough"], false),
        closed: value_bool(old, &["closed", "Closed"], false),
        software_render: value_bool(old, &["softwareRender", "SoftwareRender"], true),
        ..Default::default()
    };
    // I vecchi file non hanno gli id moderni: normalizza tramite sanitize.
    if c.id != id {
        c.id = id.to_string();
    }
    Ok(c.sanitized())
}

pub fn import_legacy(paths: &AppPaths, legacy_dir: Option<&Path>, force: bool) -> Result<ImportReport, String> {
    let dir = legacy_dir
        .map(Path::to_path_buf)
        .unwrap_or_else(default_legacy_dir);
    if !dir.exists() {
        return Err(format!("cartella legacy non trovata: {}", dir.display()));
    }
    let mut report = ImportReport::default();
    let entries = fs::read_dir(&dir).map_err(|e| format!("cartella legacy non leggibile: {e}"))?;
    let mut files: Vec<PathBuf> = entries
        .filter_map(|e| e.ok())
        .map(|e| e.path())
        .filter(|p| {
            p.extension().and_then(|e| e.to_str()) == Some("json")
                && p.file_name()
                    .and_then(|n| n.to_str())
                    .map(|n| n.starts_with("settings"))
                    .unwrap_or(false)
        })
        .collect();
    files.sort();
    let existing = load_widgets(paths).0;
    let mut used: HashSet<String> = existing.iter().map(|w| w.id.clone()).collect();

    for file in files {
        let name = file.file_name().and_then(|n| n.to_str()).unwrap_or("file").to_string();
        let bytes = match read_limited(&file, MAX_SETTINGS_BYTES) {
            Ok(b) => b,
            Err(e) => {
                report.skipped += 1;
                report.messages.push(format!("{name}: saltato ({e})"));
                continue;
            }
        };
        let value: serde_json::Value = match serde_json::from_slice(&bytes) {
            Ok(v) => v,
            Err(e) => {
                report.skipped += 1;
                report.messages.push(format!("{name}: saltato (JSON non valido: {e})"));
                continue;
            }
        };
        let base_id = if name == "settings.json" {
            "main".to_string()
        } else {
            name.trim_start_matches("settings-")
                .trim_end_matches(".json")
                .to_string()
        };
        let base_id = if is_valid_widget_id(&base_id) { base_id } else { "widget".into() };
        let mut id = base_id.clone();
        if used.contains(&id) {
            if !force {
                report.skipped += 1;
                report.messages.push(format!("{name}: già presente ({id}), usare --force per sovrascrivere"));
                continue;
            }
        } else {
            let mut n = 2;
            while used.contains(&id) {
                id = format!("{base_id}-{n}");
                n += 1;
            }
        }
        match convert_legacy(&value, &id) {
            Ok(cfg) => match save_widget(paths, &cfg) {
                Ok(saved) => {
                    used.insert(saved.id.clone());
                    report.imported += 1;
                    report.messages.push(format!("{name}: importato come {}", saved.id));
                }
                Err(e) => {
                    report.skipped += 1;
                    report.messages.push(format!("{name}: {e}"));
                }
            },
            Err(e) => {
                report.skipped += 1;
                report.messages.push(format!("{name}: saltato ({e})"));
            }
        }
    }
    if report.imported == 0 && report.skipped == 0 {
        report.messages.push("nessun widget legacy trovato".into());
    }
    Ok(report)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::model::WidgetLayout;

    fn temp_dir(tag: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "hwwidget-test-{tag}-{}-{}",
            std::process::id(),
            unique_suffix()
        ));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    #[test]
    fn save_load_roundtrip_and_backup_fallback() {
        let dir = temp_dir("store");
        let paths = AppPaths::from_data_dir(dir.clone());
        paths.ensure_dirs().unwrap();
        let mut cfg = WidgetConfig::default();
        cfg.id = "main".into();
        cfg.name = "Fisso".into();
        cfg = save_widget(&paths, &cfg).unwrap();
        // secondo salvataggio crea il .bak del primo
        cfg.width = 420.0;
        save_widget(&paths, &cfg).unwrap();
        let (loaded, warnings) = load_widgets(&paths);
        assert_eq!(loaded.len(), 1);
        assert_eq!(loaded[0].width, 420.0);
        assert!(warnings.is_empty());

        // corrompi il principale: deve recuperare dal backup
        fs::write(paths.widget_file("main"), b"{rotto").unwrap();
        let (loaded, warnings) = load_widgets(&paths);
        assert_eq!(loaded.len(), 1);
        assert_eq!(warnings.len(), 1);
        assert!(warnings[0].contains("recuperato dal backup"));
        let _ = fs::remove_dir_all(dir);
    }

    #[test]
    fn unique_ids_and_delete() {
        let dir = temp_dir("ids");
        let paths = AppPaths::from_data_dir(dir.clone());
        let existing = vec![WidgetConfig { id: "cpu".into(), ..Default::default() }];
        assert_eq!(next_widget_id(&existing, "cpu"), "cpu-2");
        assert_eq!(next_widget_id(&existing, "gpu"), "gpu");
        let cfg = WidgetConfig { id: "cpu-2".into(), name: "CPU".into(), ..Default::default() };
        save_widget(&paths, &cfg).unwrap();
        assert!(paths.widget_file("cpu-2").exists());
        delete_widget(&paths, "cpu-2").unwrap();
        assert!(!paths.widget_file("cpu-2").exists());
        assert!(delete_widget(&paths, "../evil").is_err());
        let _ = fs::remove_dir_all(dir);
    }

    #[test]
    fn preferences_defaults_and_clamps() {
        let p = Preferences { language: "de".into(), ai_refresh_minutes: 7, auto_update: false, ..Default::default() }.sanitized();
        assert_eq!(p.language, "it");
        assert_eq!(p.ai_refresh_minutes, 15);
        assert!(!p.auto_update);
        // Default: aggiornamenti automatici attivi.
        assert!(Preferences::default().auto_update);
        // Un vecchio preferences.json senza autoUpdate (ma con checkUpdatesStartup=false)
        // ricade sul default attivo: l'aggiornamento abilita gli aggiornamenti automatici.
        let old: Preferences = serde_json::from_str(r#"{"language":"it","aiRefreshMinutes":5,"checkUpdatesStartup":false}"#).unwrap();
        assert!(old.auto_update);
        // Angoli dei widget: default automatico (-1); manuale intero 0..=40; valori
        // assenti o non validi ricadono sull'automatico.
        assert_eq!(Preferences::default().widget_corner_radius, -1.0);
        assert_eq!(old.widget_corner_radius, -1.0);
        let manual: Preferences = serde_json::from_str(r#"{"widgetCornerRadius":20}"#).unwrap();
        assert_eq!(manual.widget_corner_radius, 20.0);
        let p = Preferences { widget_corner_radius: 12.6, ..Default::default() }.sanitized();
        assert_eq!(p.widget_corner_radius, 13.0);
        let p = Preferences { widget_corner_radius: 999.0, ..Default::default() }.sanitized();
        assert_eq!(p.widget_corner_radius, crate::corners::MAX_RADIUS);
        for bad in [-5.0, f64::NAN, f64::INFINITY] {
            let p = Preferences { widget_corner_radius: bad, ..Default::default() }.sanitized();
            assert_eq!(p.widget_corner_radius, -1.0);
        }
    }

    #[test]
    fn legacy_conversion_maps_old_fields() {
        let old = serde_json::json!({
            "name": "Vecchio", "showNet": false, "showCpu": true, "showGpu": false,
            "showRam": false, "showDisk": false,
            "layout": "PanelGraph", "graphStyleName": "Step", "theme": "Dark",
            "backdrop": "Mica", "width": 500, "order": ["cpu"], "colors": {"cpu": "#FFB84D"},
            "graphSeconds": 120, "plain": "ignored"
        });
        let c = convert_legacy(&old, "old-1").unwrap();
        assert_eq!(c.id, "old-1");
        assert!(!c.locked);
        assert_eq!(c.layout, WidgetLayout::PanelGraph);
        assert!(!c.show_network && c.show_cpu && !c.show_gpu);
        assert_eq!(c.graph_seconds, 120);
        assert_eq!(c.elements(), vec!["cpu"]);
    }

    #[test]
    fn legacy_locked_is_not_inherited() {
        let old = serde_json::json!({ "name": "Bloccato", "locked": true, "Locked": true });
        assert!(!convert_legacy(&old, "w").unwrap().locked);
    }

    #[test]
    fn one_time_migration_flags_default_off_and_roundtrip() {
        let p = Preferences::default();
        assert!(!p.legacy_keys_imported && !p.locked_cleared);
        let old: Preferences = serde_json::from_str(r#"{"language":"it"}"#).unwrap();
        assert!(!old.legacy_keys_imported && !old.locked_cleared);
    }
}
