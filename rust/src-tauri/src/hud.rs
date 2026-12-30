//! HUD (clic attraverso), come la versione classica: lo stato vive in
//! `WidgetConfig.click_through` di ogni widget. La hotkey globale inverte tutti i widget
//! aperti (ToggleHudAll); tray e `set_hud` impostano tutti allo stesso valore.
//! `state.hud_active` è solo un riepilogo (almeno un widget in HUD) per l'interfaccia.

use crate::state::AppState;
use crate::store;
use std::sync::atomic::Ordering;
use tauri::{AppHandle, Emitter};

fn emit_all(app: &AppHandle, state: &AppState) {
    if let Ok(list) = state.widgets.lock() {
        let _ = app.emit("widgets-changed", &*list);
    }
}

fn apply_click_through(app: &AppHandle, cfg: &crate::model::WidgetConfig) {
    crate::windows::set_widget_click_through(app, &cfg.id, cfg.click_through);
    let _ = app.emit("widget-config", cfg);
}

fn any_hud(state: &AppState) -> bool {
    state
        .widgets
        .lock()
        .map(|list| list.iter().any(|w| !w.closed && w.click_through))
        .unwrap_or(false)
}

pub fn set_hud(app: &AppHandle, state: &AppState, enabled: bool) -> bool {
    // Un menu HUD aperto va chiuso e il clic attraverso ripristinato prima di cambiare stato.
    crate::hud_menu::close_menu(app, state);
    let list = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
    for mut cfg in list {
        if cfg.closed || cfg.click_through == enabled {
            continue;
        }
        cfg.click_through = enabled;
        if let Ok(saved) = store::save_widget(&state.paths, &cfg) {
            state.update_widget_in_memory(saved.clone());
            apply_click_through(app, &saved);
        }
    }
    let any = any_hud(state);
    state.hud_active.store(any, Ordering::SeqCst);
    let _ = app.emit("hud-changed", any);
    emit_all(app, state);
    crate::hud_menu::sync_widgets(app, state);
    any
}

/// ToggleHudAll classico: inverte il clic attraverso di ogni widget aperto.
pub fn toggle(app: &AppHandle, state: &AppState) -> bool {
    crate::hud_menu::close_menu(app, state);
    let list = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
    for mut cfg in list {
        if cfg.closed {
            continue;
        }
        cfg.click_through = !cfg.click_through;
        if let Ok(saved) = store::save_widget(&state.paths, &cfg) {
            state.update_widget_in_memory(saved.clone());
            apply_click_through(app, &saved);
        }
    }
    let any = any_hud(state);
    state.hud_active.store(any, Ordering::SeqCst);
    let _ = app.emit("hud-changed", any);
    emit_all(app, state);
    crate::hud_menu::sync_widgets(app, state);
    any
}
