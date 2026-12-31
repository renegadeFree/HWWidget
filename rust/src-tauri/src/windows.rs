//! Gestione finestre Tauri: Hub, widget trasparenti, sfondi DWM e HUD.

use crate::model::{AppTheme, BackdropKind, WidgetConfig};
use crate::native_win;
use crate::state::AppState;
use crate::store;
use crate::corners;
use tauri::{
    AppHandle, Emitter, EventTarget, LogicalSize, Manager, PhysicalPosition, WebviewUrl,
    WebviewWindow, WebviewWindowBuilder,
};

pub fn widget_label(id: &str) -> String {
    format!("widget-{id}")
}

/// Ripristina lo stile classico del widget (TOOLWINDOW + NOACTIVATE, niente bordo
/// accento di Windows). Tauri/tao riscrive l'exstyle con i propri flag a ogni cambio
/// (click-through, topmost, ridimensionabile): la riapplicazione viene messa in coda
/// sul thread del ciclo eventi, quindi avviene dopo le modifiche di tao.
pub fn reapply_widget_styles(app: &AppHandle, id: &str) {
    let Some(win) = app.get_webview_window(&widget_label(id)) else {
        return;
    };
    let Ok(hwnd) = win.hwnd() else {
        return;
    };
    let raw = hwnd.0 as isize;
    let _ = app.run_on_main_thread(move || {
        native_win::set_widget_styles(raw as *mut std::ffi::c_void);
    });
}

/// Imposta il click-through del widget e ripristina subito dopo lo stile classico.
pub fn set_widget_click_through(app: &AppHandle, id: &str, click_through: bool) {
    if let Some(win) = app.get_webview_window(&widget_label(id)) {
        let _ = win.set_ignore_cursor_events(click_through);
    }
    reapply_widget_styles(app, id);
}

pub fn ensure_hub(app: &AppHandle) -> Result<WebviewWindow, String> {
    if let Some(win) = app.get_webview_window("hub") {
        return Ok(win);
    }
    let win = WebviewWindowBuilder::new(app, "hub", WebviewUrl::App("hub.html".into()))
        .title("Hub di controllo — HW Widget")
        .inner_size(1120.0, 760.0)
        .min_inner_size(900.0, 620.0)
        .resizable(true)
        .decorations(false)
        .transparent(false)
        .shadow(true)
        .center()
        .visible(false)
        .build()
        .map_err(|e| format!("Hub non creato: {e}"))?;
    if let Ok(hwnd) = win.hwnd() {
        native_win::set_dwm_chrome(hwnd.0, true);
    }
    Ok(win)
}

pub fn show_hub(app: &AppHandle) {
    match ensure_hub(app) {
        Ok(win) => {
            let _ = win.unminimize();
            let _ = win.show();
            let _ = win.set_focus();
        }
        Err(e) => eprintln!("HW Widget: {e}"),
    }
}

pub fn hide_hub(app: &AppHandle) {
    if let Some(win) = app.get_webview_window("hub") {
        let _ = win.hide();
    }
}

pub fn minimize_hub(app: &AppHandle) {
    if let Some(win) = app.get_webview_window("hub") {
        let _ = win.minimize();
    }
}

fn backdrop_dark(cfg: &WidgetConfig) -> bool {
    matches!(cfg.theme, AppTheme::Dark | AppTheme::System)
}

fn apply_backdrop(win: &WebviewWindow, state: &AppState, cfg: &WidgetConfig) -> bool {
    let dark = backdrop_dark(cfg);
    let kind = match cfg.backdrop {
        BackdropKind::Blur => "blur",
        BackdropKind::Mica => "mica",
        BackdropKind::MicaAlt => "micaalt",
        BackdropKind::Acrylic => "acrylic",
        BackdropKind::None => "none",
    };
    let applied = match win.hwnd() {
        Ok(hwnd) => native_win::apply_material(hwnd.0, kind, dark, cfg.panel_opacity),
        Err(_) => false,
    };
    apply_corner(win, state, cfg);
    let _ = win.emit_to(
        EventTarget::webview_window(win.label()),
        "backdrop-applied",
        serde_json::json!({ "id": cfg.id, "applied": applied }),
    );
    if let Ok(mut map) = state.backdrop_applied.lock() {
        map.insert(cfg.id.clone(), applied);
    }
    applied
}

/// Preferenza DWM per il widget: il raggio effettivo (override → globale → rilevato)
/// viene tradotto in ROUND / ROUNDSMALL / squadrato; il CSS del pannello usa lo stesso
/// valore (calcolato lato frontend con la stessa regola).
pub fn corner_preference(state: &AppState, cfg: &WidgetConfig) -> i32 {
    let profile = state.corner_profile_snapshot();
    let prefs = state.prefs_snapshot();
    let radius = corners::effective_radius(Some(cfg), &prefs, &profile);
    corners::preference_for(radius, &profile)
}

fn apply_corner(win: &WebviewWindow, state: &AppState, cfg: &WidgetConfig) {
    let Ok(hwnd) = win.hwnd() else {
        return;
    };
    native_win::set_corner_preference(hwnd.0, corner_preference(state, cfg));
}

/// Riapplica la preferenza angoli a un widget (es. quando cambia il raggio globale).
pub fn apply_widget_corner(app: &AppHandle, state: &AppState, cfg: &WidgetConfig) {
    let Some(win) = app.get_webview_window(&widget_label(&cfg.id)) else {
        return;
    };
    apply_corner(&win, state, cfg);
}

/// Riapplica la preferenza angoli a tutti i widget aperti (cambio del raggio rilevato o
/// del raggio globale). Il CSS arriva ai widget con `preferences-changed` /
/// `corner-profile-changed`.
pub fn reapply_widget_corners(app: &AppHandle, state: &AppState) {
    let list = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
    for cfg in &list {
        if !cfg.closed {
            apply_widget_corner(app, state, cfg);
        }
    }
}

pub fn create_or_show_widget(app: &AppHandle, state: &AppState, cfg: &WidgetConfig) {
    let label = widget_label(&cfg.id);
    if let Some(win) = app.get_webview_window(&label) {
        if cfg.closed {
            let _ = win.hide();
            return;
        }
        apply_widget_window(app, state, cfg);
        let _ = win.show();
        return;
    }
    if cfg.closed {
        return;
    }
    let url = format!("widget.html?id={}", cfg.id);
    let built = WebviewWindowBuilder::new(app, &label, WebviewUrl::App(url.into()))
        .title(cfg.display_name())
        .inner_size(cfg.width, cfg.height)
        .min_inner_size(140.0, 70.0)
        // Sempre non ridimensionabile a livello di sistema: la cornice nativa Tauri
        // (`TAURI_DRAG_RESIZE_BORDERS`) verrebbe disegnata con i bit di frame che Windows
        // usa per il bordo accento. Il resize dei widget sbloccati lo fa il bordo JS
        // (0–10 px) e la maniglia, via `resize_widget`.
        .resizable(false)
        .decorations(false)
        .transparent(true)
        .shadow(false)
        .skip_taskbar(true)
        .always_on_top(cfg.topmost)
        .visible(false)
        .build();
    let win = match built {
        Ok(w) => w,
        Err(e) => {
            eprintln!("HW Widget: finestra {} non creata: {e}", cfg.id);
            return;
        }
    };
    // Stile classico: nessuna attivazione/focus (niente bordo accento Windows).
    reapply_widget_styles(app, &cfg.id);

    let scale = win.scale_factor().unwrap_or(1.0);
    let w_px = (cfg.width * scale).round() as i32;
    let h_px = (cfg.height * scale).round() as i32;
    if cfg.has_position {
        let (x, y, area) = native_win::resolve_position(
            cfg.monitor.as_deref(),
            cfg.offset_x,
            cfg.offset_y,
            w_px,
            h_px,
        );
        let _ = win.set_position(PhysicalPosition::new(x, y));
        // Config più vecchie (o import parziali) con coordinate assolute: normalizza
        // in formato classico monitor + offset relativo all'area di lavoro.
        if cfg.monitor.is_none() {
            if let Some(area) = area {
                if let Some(mut saved) = state.widget(&cfg.id) {
                    saved.has_position = true;
                    saved.monitor = Some(area.device.clone());
                    saved.offset_x = (x - area.left) as f64;
                    saved.offset_y = (y - area.top) as f64;
                    if let Ok(clean) = store::save_widget(&state.paths, &saved) {
                        state.update_widget_in_memory(clean);
                    }
                }
            }
        }
    } else {
        // Posizionamento iniziale a cascata nell'angolo alto-destro del monitor primario.
        let index = state
            .widgets
            .lock()
            .map(|list| {
                list.iter()
                    .filter(|w| !w.closed && w.id != cfg.id)
                    .count()
            })
            .unwrap_or(0);
        let area = native_win::primary_area();
        if let Some(area) = area {
            let step = index as i32 * 30;
            let max_x = area.right.saturating_sub(w_px).max(area.left);
            let max_y = area.bottom.saturating_sub(h_px).max(area.top);
            let x = (area.right - w_px - (24.0 * scale) as i32 - step).clamp(area.left, max_x);
            let y = (area.top + (24.0 * scale) as i32 + step).clamp(area.top, max_y);
            let _ = win.set_position(PhysicalPosition::new(x, y));
            if let Some(mut saved) = state.widget(&cfg.id) {
                saved.has_position = true;
                saved.monitor = Some(area.device.clone());
                saved.offset_x = (x - area.left) as f64;
                saved.offset_y = (y - area.top) as f64;
                if let Ok(clean) = store::save_widget(&state.paths, &saved) {
                    state.update_widget_in_memory(clean);
                }
            }
        }
    }

    set_widget_click_through(app, &cfg.id, cfg.click_through);
    apply_backdrop(&win, state, cfg);
    let _ = win.show();
    reapply_widget_styles(app, &cfg.id);
    if let Ok(hwnd) = win.hwnd() {
        native_win::set_desktop_owner(hwnd.0, cfg.keep_on_desktop);
        let corner_pref = corner_preference(state, cfg);
        // WebView2/tao possono ripristinare lo stile durante l'inizializzazione iniziale:
        // si riapplica poco dopo, come garanzia (come lo stile impostato in WPF).
        let raw = hwnd.0 as isize;
        let keep = cfg.keep_on_desktop;
        std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_millis(500));
            let h = raw as *mut std::ffi::c_void;
            native_win::set_widget_styles(h);
            native_win::set_desktop_owner(h, keep);
            native_win::set_corner_preference(h, corner_pref);
        });
    }
}

pub fn apply_widget_window(app: &AppHandle, state: &AppState, cfg: &WidgetConfig) {
    let label = widget_label(&cfg.id);
    let Some(win) = app.get_webview_window(&label) else {
        return;
    };
    if cfg.closed {
        let _ = win.hide();
        return;
    }
    let _ = win.set_title(&cfg.display_name());
    let _ = win.set_always_on_top(cfg.topmost);
    let _ = win.set_resizable(false);
    set_widget_click_through(app, &cfg.id, cfg.click_through);
    if let (Ok(size), Ok(scale)) = (win.inner_size(), win.scale_factor()) {
        let target_w = (cfg.width * scale).round() as u32;
        let target_h = (cfg.height * scale).round() as u32;
        if size.width.abs_diff(target_w) > 2 || size.height.abs_diff(target_h) > 2 {
            let _ = win.set_size(LogicalSize::new(cfg.width, cfg.height));
        }
    }
    apply_backdrop(&win, state, cfg);
    let _ = win.show();
    reapply_widget_styles(app, &cfg.id);
    if let Ok(hwnd) = win.hwnd() {
        native_win::set_desktop_owner(hwnd.0, cfg.keep_on_desktop);
    }
}

/// «Reimposta posizione» del menu contestuale: come la classica (`HasPos = false` +
/// `RestorePosition`), riporta il widget nella posizione a cascata in alto a destra
/// del monitor primario e salva monitor + offset.
pub fn reset_widget_position(
    app: &AppHandle,
    state: &AppState,
    id: &str,
) -> Result<WidgetConfig, String> {
    let mut cfg = state.widget(id).ok_or_else(|| "widget non trovato".to_string())?;
    let Some(win) = app.get_webview_window(&widget_label(id)) else {
        return Err("finestra widget non trovata".into());
    };
    let scale = win.scale_factor().unwrap_or(1.0);
    let w_px = (cfg.width * scale).round() as i32;
    let h_px = (cfg.height * scale).round() as i32;
    let index = state
        .widgets
        .lock()
        .map(|list| list.iter().filter(|w| !w.closed && w.id != cfg.id).count())
        .unwrap_or(0);
    let area = native_win::primary_area().ok_or_else(|| "monitor primario non disponibile".to_string())?;
    let step = index as i32 * 30;
    let max_x = area.right.saturating_sub(w_px).max(area.left);
    let max_y = area.bottom.saturating_sub(h_px).max(area.top);
    let x = (area.right - w_px - (24.0 * scale) as i32 - step).clamp(area.left, max_x);
    let y = (area.top + (24.0 * scale) as i32 + step).clamp(area.top, max_y);
    let _ = win.set_position(PhysicalPosition::new(x, y));
    cfg.has_position = true;
    cfg.monitor = Some(area.device.clone());
    cfg.offset_x = (x - area.left) as f64;
    cfg.offset_y = (y - area.top) as f64;
    let saved = store::save_widget(&state.paths, &cfg)?;
    state.update_widget_in_memory(saved.clone());
    let _ = app.emit("widget-config", &saved);
    if let Ok(list) = state.widgets.lock() {
        let _ = app.emit("widgets-changed", &*list);
    }
    Ok(saved)
}

pub fn destroy_widget_window(app: &AppHandle, id: &str) {
    if let Some(win) = app.get_webview_window(&widget_label(id)) {
        let _ = win.destroy();
    }
}

pub fn toggle_widgets_visibility(app: &AppHandle, state: &AppState) {
    let hide = !state.widgets_hidden.load(std::sync::atomic::Ordering::SeqCst);
    let list = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
    for cfg in &list {
        if cfg.closed {
            continue;
        }
        if let Some(win) = app.get_webview_window(&widget_label(&cfg.id)) {
            if hide {
                let _ = win.hide();
            } else {
                let _ = win.show();
            }
        }
    }
    state.set_widgets_hidden(hide);
}

pub fn show_all_widgets(app: &AppHandle, state: &AppState) {
    let list = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
    for cfg in &list {
        if !cfg.closed {
            create_or_show_widget(app, state, cfg);
        }
    }
}
