//! Comandi Tauri invocati dall'Hub e dalla finestra widget.
//! Nessun segreto attraversa il confine verso il frontend: solo flag di presenza.

use crate::ai::{AiSnapshot, DeepSeekVerification};
use crate::ai_task;
use crate::autostart;
use crate::clipboard;
use crate::hud;
use crate::model::{config_for_preset, find_preset, WidgetConfig};
use crate::paths::APP_VERSION;
use crate::secrets::{self, SecretInput, SecretsStatus};
use crate::sensors::{History, SensorSnapshot};
use crate::state::AppState;
use crate::store::{self, Preferences};
use crate::update::{self, UpdateStatus};
use crate::windows;
use chrono::{SecondsFormat, Utc};
use serde::Serialize;
use std::time::Duration;
use tauri::{AppHandle, Emitter, EventTarget, Manager, State};

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PathsInfo {
    pub data_dir: String,
    pub widgets_dir: String,
    pub secrets_file: String,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Bootstrap {
    pub version: String,
    pub paths: PathsInfo,
    pub widgets: Vec<WidgetConfig>,
    pub prefs: Preferences,
    pub secrets: SecretsStatus,
    pub snapshot: SensorSnapshot,
    pub history: History,
    pub ai: AiSnapshot,
    pub warnings: Vec<String>,
    pub hud_active: bool,
    pub autostart: bool,
    pub updates_enabled: bool,
    pub update: UpdateStatus,
        /// Esistono chiavi importabili da `%APPDATA%\HWWidget\keys.dat` (versione classica).
        pub legacy_keys_available: bool,
        /// Raggi rilevati (Windhawk/Windows) e usati per l'automatico degli angoli.
        pub corner_profile: crate::corners::CornerProfile,
    }

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct WidgetBootstrap {
    pub config: WidgetConfig,
    pub snapshot: SensorSnapshot,
    pub history: History,
    pub ai: AiSnapshot,
    pub language: String,
        pub hud_active: bool,
        pub backdrop_applied: bool,
        /// Raggio angoli globale (preferenze): -1 = automatico, 0..=40 = manuale.
        pub widget_corner_radius: f64,
        /// Raggi rilevati dalle impostazioni di sistema (Windhawk/Windows).
        pub corner_profile: crate::corners::CornerProfile,
    }

fn paths_info(state: &AppState) -> PathsInfo {
    PathsInfo {
        data_dir: state.paths.data_dir.display().to_string(),
        widgets_dir: state.paths.widgets_dir.display().to_string(),
        secrets_file: state.paths.secrets_file.display().to_string(),
    }
}

#[tauri::command]
pub fn bootstrap(state: State<'_, AppState>) -> Bootstrap {
    let widgets = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
    let prefs = state.prefs_snapshot();
    let (secrets, _) = secrets::status(&state.paths);
    let snapshot = state.snapshot_snapshot();
    let history = state
        .engine
        .lock()
        .map(|e| e.history(60))
        .unwrap_or_else(|_| History::default());
    Bootstrap {
        version: APP_VERSION.to_string(),
        paths: paths_info(&state),
        widgets,
        prefs: prefs.clone(),
        secrets,
        snapshot,
        history,
        ai: state.ai_snapshot(),
        warnings: state.warnings_snapshot(),
        hud_active: state.hud_active(),
        autostart: prefs.autostart,
        updates_enabled: true,
            update: update::status(&state),
            legacy_keys_available: secrets::legacy_available(),
            corner_profile: state.corner_profile_snapshot(),
        }
}

/// Avvia il controllo aggiornamenti in background (thread interno). Se gli aggiornamenti
/// automatici sono attivi, il backend prosegue da solo con download, verifica e riavvio.
#[tauri::command]
pub fn check_update(app: AppHandle, state: State<'_, AppState>) -> UpdateStatus {
    update::check(&app, &state);
    update::status(&state)
}

/// Scarica, verifica (SHA-256 + firma ECDSA P-256) e installa l'aggiornamento disponibile,
/// poi riavvia l'app. Non bloccante: lo stato arriva con l'evento `update-status`.
#[tauri::command]
pub fn install_update(app: AppHandle, state: State<'_, AppState>) -> UpdateStatus {
    update::install(&app, &state);
    update::status(&state)
}

#[tauri::command]
pub fn get_widget(app: AppHandle, state: State<'_, AppState>, id: String) -> Result<WidgetBootstrap, String> {
    let config = state.widget(&id).ok_or_else(|| "widget non trovato".to_string())?;
    let history = state
        .engine
        .lock()
        .map(|e| e.history(config.graph_seconds.clamp(5, 600)))
        .unwrap_or_default();
        let prefs = state.prefs_snapshot();
        let language = prefs.language;
    let backdrop_applied = state
        .backdrop_applied
        .lock()
        .ok()
        .and_then(|m| m.get(&id).copied())
        .unwrap_or(false);
    // L'evento iniziale può precedere il listener JS: lo si ripete appena il widget è montato.
    {
        let app2 = app.clone();
        let state2 = state.inner().clone();
        let id2 = id.clone();
        std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(350));
            let applied = state2
                .backdrop_applied
                .lock()
                .ok()
                .and_then(|m| m.get(&id2).copied())
                .unwrap_or(false);
            let _ = app2.emit_to(
                EventTarget::webview_window(windows::widget_label(&id2)),
                "backdrop-applied",
                serde_json::json!({ "id": id2, "applied": applied }),
            );
        });
    }
    Ok(WidgetBootstrap {
        config,
        snapshot: state.snapshot_snapshot(),
        history,
        ai: state.ai_snapshot(),
            language,
            hud_active: state.hud_active(),
            backdrop_applied,
            widget_corner_radius: prefs.widget_corner_radius,
            corner_profile: state.corner_profile_snapshot(),
        })
}

#[tauri::command]
pub fn get_snapshot(state: State<'_, AppState>) -> SensorSnapshot {
    state.snapshot_snapshot()
}

#[tauri::command]
pub fn get_history(state: State<'_, AppState>, seconds: u32) -> History {
    state
        .engine
        .lock()
        .map(|e| e.history(seconds.clamp(1, 600)))
        .unwrap_or_default()
}

#[tauri::command]
pub fn get_ai(state: State<'_, AppState>) -> AiSnapshot {
    state.ai_snapshot()
}

fn emit_widgets(app: &AppHandle, state: &AppState) {
    if let Ok(list) = state.widgets.lock() {
        let _ = app.emit("widgets-changed", &*list);
    }
}

fn parse_backdrop(value: &str) -> crate::model::BackdropKind {
    match value {
        "mica" => crate::model::BackdropKind::Mica,
        "micaalt" => crate::model::BackdropKind::MicaAlt,
        "acrylic" => crate::model::BackdropKind::Acrylic,
        "none" => crate::model::BackdropKind::None,
        _ => crate::model::BackdropKind::Blur,
    }
}

#[tauri::command]
pub async fn create_widget(
    app: AppHandle,
    state: State<'_, AppState>,
    preset_key: Option<String>,
) -> Result<WidgetConfig, String> {
    let key = preset_key.unwrap_or_else(|| "tutto".into());
    let preset = find_preset(&key).ok_or_else(|| format!("preset sconosciuto: {key}"))?;
    let mut existing = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
    if existing.len() >= 32 {
        return Err("limite di 32 widget raggiunto".into());
    }
    let id = store::next_widget_id(&existing, preset.key_str());
    let mut cfg = config_for_preset(preset, &id);
    let prefs = state.prefs_snapshot();
    cfg.backdrop = parse_backdrop(&prefs.default_backdrop);
    cfg.panel_opacity = prefs.default_panel_opacity;
    cfg = store::save_widget(&state.paths, &cfg)?;
    existing.push(cfg.clone());
    if let Ok(mut list) = state.widgets.lock() {
        *list = existing;
    }
    windows::create_or_show_widget(&app, &state, &cfg);
    crate::hud_menu::sync_widgets(&app, &state);
    let _ = app.emit("widget-config", &cfg);
    emit_widgets(&app, &state);
    Ok(cfg)
}

#[tauri::command]
pub async fn update_widget(app: AppHandle, state: State<'_, AppState>, config: WidgetConfig) -> Result<WidgetConfig, String> {
    let id = config.id.clone();
    if state.widget(&id).is_none() {
        return Err("widget non trovato".into());
    }
    let saved = store::save_widget(&state.paths, &config)?;
    state.update_widget_in_memory(saved.clone());
    if !saved.click_through {
        crate::hud_menu::menu_closed(&app, &state, &id);
    }
    if saved.closed {
        // La finestra resta viva ma nascosta; il contenuto si aggiorna al prossimo show.
        if let Some(win) = app.get_webview_window(&windows::widget_label(&id)) {
            let _ = win.hide();
        }
    } else {
        windows::create_or_show_widget(&app, &state, &saved);
    }
    crate::hud_menu::sync_widgets(&app, &state);
    let _ = app.emit("widget-config", &saved);
    emit_widgets(&app, &state);
    Ok(saved)
}

#[tauri::command]
pub fn close_widget(app: AppHandle, state: State<'_, AppState>, id: String) -> Result<(), String> {
    let mut cfg = state.widget(&id).ok_or_else(|| "widget non trovato".to_string())?;
    cfg.closed = true;
    let saved = store::save_widget(&state.paths, &cfg)?;
    state.update_widget_in_memory(saved.clone());
    if let Some(win) = app.get_webview_window(&windows::widget_label(&id)) {
        let _ = win.hide();
    }
    crate::hud_menu::menu_closed(&app, &state, &id);
    let _ = app.emit("widget-config", &saved);
    emit_widgets(&app, &state);
    Ok(())
}

#[tauri::command]
pub async fn reopen_widget(app: AppHandle, state: State<'_, AppState>, id: String) -> Result<WidgetConfig, String> {
    let mut cfg = state.widget(&id).ok_or_else(|| "widget non trovato".to_string())?;
    cfg.closed = false;
    let saved = store::save_widget(&state.paths, &cfg)?;
    state.update_widget_in_memory(saved.clone());
    windows::create_or_show_widget(&app, &state, &saved);
    crate::hud_menu::sync_widgets(&app, &state);
    let _ = app.emit("widget-config", &saved);
    emit_widgets(&app, &state);
    Ok(saved)
}

#[tauri::command]
pub async fn delete_widget(app: AppHandle, state: State<'_, AppState>, id: String) -> Result<(), String> {
    windows::destroy_widget_window(&app, &id);
    crate::hud_menu::menu_closed(&app, &state, &id);
    crate::hud_menu::sync_widgets(&app, &state);
    store::delete_widget(&state.paths, &id)?;
    if let Ok(mut list) = state.widgets.lock() {
        list.retain(|w| w.id != id);
    }
    if let Ok(mut map) = state.backdrop_applied.lock() {
        map.remove(&id);
    }
    emit_widgets(&app, &state);
    Ok(())
}

#[tauri::command]
pub async fn bring_widget_front(app: AppHandle, state: State<'_, AppState>, id: String) -> Result<WidgetConfig, String> {
    let mut cfg = state.widget(&id).ok_or_else(|| "widget non trovato".to_string())?;
    if cfg.closed {
        cfg.closed = false;
        let saved = store::save_widget(&state.paths, &cfg)?;
        state.update_widget_in_memory(saved.clone());
        cfg = saved;
        emit_widgets(&app, &state);
    }
    windows::create_or_show_widget(&app, &state, &cfg);
    if let Some(win) = app.get_webview_window(&windows::widget_label(&id)) {
        let _ = win.show();
        let _ = win.set_focus();
    }
    let _ = app.emit("widget-config", &cfg);
    Ok(cfg)
}

#[tauri::command]
pub fn fit_widget(app: AppHandle, state: State<'_, AppState>, id: String) -> Result<(), String> {
    if state.widget(&id).is_none() {
        return Err("widget non trovato".into());
    }
    let _ = app.emit_to(
        EventTarget::webview_window(windows::widget_label(&id)),
        "fit-request",
        (),
    );
    Ok(())
}

#[tauri::command]
pub fn resize_widget(
    app: AppHandle,
    state: State<'_, AppState>,
    id: String,
    width: f64,
    height: f64,
    x: Option<f64>,
    y: Option<f64>,
) -> Result<WidgetConfig, String> {
    let mut cfg = state.widget(&id).ok_or_else(|| "widget non trovato".to_string())?;
    cfg.width = width;
    cfg.height = height;
    let saved = store::save_widget(&state.paths, &cfg)?;
    state.update_widget_in_memory(saved.clone());
    if let Some(win) = app.get_webview_window(&windows::widget_label(&id)) {
        // Ridimensionamento dai bordi sinistro/superiore: sposta anche la finestra,
        // così il bordo opposto resta fermo (come StartResize della classica).
        // Accetta anche un solo asse: l'altro resta alla posizione corrente.
        if x.is_some() || y.is_some() {
            let scale = win.scale_factor().unwrap_or(1.0);
            let cur = win
                .outer_position()
                .map(|p| (p.x as f64 / scale, p.y as f64 / scale))
                .unwrap_or((0.0, 0.0));
            let nx = x.unwrap_or(cur.0);
            let ny = y.unwrap_or(cur.1);
            if nx.is_finite() && ny.is_finite() {
                let _ = win.set_position(tauri::LogicalPosition::new(nx, ny));
            }
        }
        let _ = win.set_size(tauri::LogicalSize::new(saved.width, saved.height));
    }
    let _ = app.emit("widget-config", &saved);
    emit_widgets(&app, &state);
    Ok(saved)
}

#[tauri::command]
pub fn reset_widget_position(
    app: AppHandle,
    state: State<'_, AppState>,
    id: String,
) -> Result<WidgetConfig, String> {
    windows::reset_widget_position(&app, &state, &id)
}

#[tauri::command]
pub fn open_hub(app: AppHandle) {
    windows::show_hub(&app);
}

#[tauri::command]
pub fn hide_hub(app: AppHandle) {
    windows::hide_hub(&app);
}

#[tauri::command]
pub fn minimize_hub(app: AppHandle) {
    windows::minimize_hub(&app);
}

#[tauri::command]
pub fn quit_app(app: AppHandle) {
    app.exit(0);
}

#[tauri::command]
pub fn set_preferences(
    app: AppHandle,
    state: State<'_, AppState>,
    prefs: Preferences,
) -> Result<Preferences, String> {
    let old = state.prefs_snapshot();
    let clean = prefs.sanitized();
    if clean.autostart != old.autostart {
        autostart::set_enabled(clean.autostart)?;
    }
        let saved = store::save_preferences(&state.paths, &clean)?;
        if let Ok(mut slot) = state.prefs.lock() {
            *slot = saved.clone();
        }
        let _ = app.emit("preferences-changed", &saved);
        if saved.widget_corner_radius != old.widget_corner_radius {
            // I widget aggiornano il CSS con `preferences-changed`; qui si allinea la
            // preferenza DWM (ROUND / ROUNDSMALL / squadrato) di ciascuna finestra.
            crate::windows::reapply_widget_corners(&app, &state);
        }
        if saved.language != old.language {
        // I widget rileggono la lingua al prossimo evento; nessuna ricostruzione forzata.
        if let Ok(list) = state.widgets.lock() {
            for cfg in list.iter() {
                let _ = app.emit("widget-config", cfg);
            }
        }
    }
    Ok(saved)
}

#[tauri::command]
pub fn save_secrets(
    app: AppHandle,
    state: State<'_, AppState>,
    input: SecretInput,
) -> Result<SecretsStatus, String> {
    let current = secrets::load_secrets(&state.paths).unwrap_or_default();
    let merged = current.apply_update(&input);
    // Rifiuta valori non validi invece di scartarli silenziosamente.
    let checks = [
        ("DeepSeek API key", &input.deepseek_api_key, &merged.deepseek_api_key, false),
        ("token di utilizzo DeepSeek", &input.deepseek_usage_token, &merged.deepseek_usage_token, true),
        ("OpenAI admin key", &input.openai_admin_key, &merged.openai_admin_key, false),
        ("Anthropic admin key", &input.anthropic_admin_key, &merged.anthropic_admin_key, false),
    ];
    for (label, raw, normalized, is_token) in checks {
        if raw.trim().is_empty() {
            continue;
        }
        let candidate = if is_token {
            secrets::normalize_token(raw)
        } else {
            secrets::normalize_secret(raw)
        };
        if normalized != &candidate || candidate.is_empty() {
            return Err(format!("{label}: contiene caratteri non ammessi"));
        }
    }
    secrets::save_secrets(&state.paths, &merged)?;
    let (status, _) = secrets::status(&state.paths);
    let _ = app.emit("secrets-changed", &status);
    if merged.has_any() {
        ai_task::refresh(&app, &state);
    }
    Ok(status)
}

#[tauri::command]
pub async fn verify_deepseek(api_key: String, usage_token: String) -> Result<DeepSeekVerification, String> {
    tauri::async_runtime::spawn_blocking(move || crate::ai::verify_deepseek(&api_key, &usage_token))
        .await
        .map_err(|e| format!("verifica non riuscita: {e}"))
}

/// La WebView ha chiuso il menu contestuale aperto in HUD: ripristina il clic attraverso.
#[tauri::command]
pub fn hud_menu_closed(app: AppHandle, state: State<'_, AppState>, id: String) {
    crate::hud_menu::menu_closed(&app, &state, &id);
}

/// Importa su richiesta le chiavi dalla HWWidget classica (`keys.dat`), senza mai
/// sovrascrivere una chiave DeepSeek `sk-` già valida nel nuovo profilo.
#[tauri::command]
pub fn import_legacy_secrets(app: AppHandle, state: State<'_, AppState>) -> Result<SecretsStatus, String> {
    let legacy = secrets::load_legacy_keys()
        .ok_or_else(|| "nessuna chiave leggibile nella versione classica".to_string())?;
    let current = secrets::load_secrets(&state.paths).unwrap_or_default();
    let merged = secrets::merge_legacy(&current, &legacy);
    if merged != current {
        secrets::save_secrets(&state.paths, &merged)?;
    }
    let (status, _) = secrets::status(&state.paths);
    let _ = app.emit("secrets-changed", &status);
    if merged.has_any() {
        ai_task::refresh(&app, &state);
    }
    Ok(status)
}

#[tauri::command]
pub fn clear_secrets(app: AppHandle, state: State<'_, AppState>) -> Result<SecretsStatus, String> {
    secrets::clear_secrets(&state.paths)?;
    let (status, _) = secrets::status(&state.paths);
    let _ = app.emit("secrets-changed", &status);
    let empty = AiSnapshot {
        fetched_utc: Utc::now().to_rfc3339_opts(SecondsFormat::Millis, true),
        ..Default::default()
    };
    if let Ok(mut slot) = state.ai.lock() {
        *slot = empty.clone();
    }
    if let Ok(mut slot) = state.last_ai_fetch.lock() {
        *slot = None;
    }
    state.ai_fail_streak.store(0, std::sync::atomic::Ordering::SeqCst);
    let _ = app.emit("ai-updated", &empty);
    Ok(status)
}

#[tauri::command]
pub fn refresh_ai(app: AppHandle, state: State<'_, AppState>) {
    ai_task::refresh(&app, &state);
}

#[tauri::command]
pub fn toggle_hud(app: AppHandle, state: State<'_, AppState>) -> bool {
    hud::toggle(&app, &state)
}

#[tauri::command]
pub fn set_hud(app: AppHandle, state: State<'_, AppState>, enabled: bool) -> bool {
    hud::set_hud(&app, &state, enabled)
}

fn shell_open(target: &str) -> Result<(), String> {
    #[cfg(windows)]
    {
        use std::ffi::c_void;
        use std::os::windows::ffi::OsStrExt;
        #[link(name = "shell32")]
        extern "system" {
            fn ShellExecuteW(
                hwnd: *mut c_void,
                operation: *const u16,
                file: *const u16,
                parameters: *const u16,
                directory: *const u16,
                show: i32,
            ) -> *mut c_void;
        }
        let wide = |s: &str| -> Vec<u16> { std::ffi::OsStr::new(s).encode_wide().chain(Some(0)).collect() };
        let op = wide("open");
        let file = wide(target);
        let rc = unsafe {
            ShellExecuteW(
                std::ptr::null_mut(),
                op.as_ptr(),
                file.as_ptr(),
                std::ptr::null(),
                std::ptr::null(),
                1,
            )
        };
        if rc as isize <= 32 {
            return Err("apertura non riuscita".into());
        }
        Ok(())
    }
    #[cfg(not(windows))]
    {
        let _ = target;
        Err("apertura non supportata".into())
    }
}

#[tauri::command]
pub fn open_external(url: String) -> Result<(), String> {
    // URL fisso: nessun link arbitrario dal frontend.
    if !matches!(url.as_str(), "https://platform.deepseek.com/" | "https://platform.deepseek.com") {
        return Err("URL non consentito".into());
    }
    shell_open("https://platform.deepseek.com/")
}

#[tauri::command]
pub fn copy_text(text: String) -> Result<(), String> {
    if text.len() > 256 * 1024 {
        return Err("testo troppo grande".into());
    }
    clipboard::copy_text(&text)
}

#[tauri::command]
pub fn open_data_dir(state: State<'_, AppState>) -> Result<(), String> {
    let dir = state.paths.data_dir.display().to_string();
    std::process::Command::new("explorer")
        .arg(&dir)
        .spawn()
        .map(|_| ())
        .map_err(|e| format!("cartella non apribile: {e}"))
}
