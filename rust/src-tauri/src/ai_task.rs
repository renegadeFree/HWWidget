//! Esecuzione in background delle letture AI: una alla volta (single-flight),
//! notifica l'interfaccia con `ai-updated` e `ai-refreshing`.

use crate::secrets;
use crate::state::AppState;
use chrono::{SecondsFormat, Utc};
use std::sync::atomic::Ordering;
use std::time::{Duration, SystemTime};
use tauri::{AppHandle, Emitter};

fn fetch_and_publish(app: &AppHandle, state: &AppState) {
    let snapshot = match secrets::load_secrets(&state.paths) {
        Ok(secret) => crate::ai::fetch_all(&secret),
        Err(e) => crate::ai::AiSnapshot {
            fetched_utc: Utc::now().to_rfc3339_opts(SecondsFormat::Millis, true),
            status: format!("segreti non leggibili: {e}"),
            ..Default::default()
        },
    };
    if let Ok(mut slot) = state.ai.lock() {
        *slot = snapshot.clone();
    }
    if let Ok(mut slot) = state.last_ai_fetch.lock() {
        *slot = Some(SystemTime::now());
    }
    let _ = app.emit("ai-updated", &snapshot);
    state.ai_refreshing.store(false, Ordering::SeqCst);
    let _ = app.emit("ai-refreshing", false);
}

/// Avvia una lettura se non ce n'è già una in corso.
pub fn refresh(app: &AppHandle, state: &AppState) {
    if state.ai_refreshing.swap(true, Ordering::SeqCst) {
        return;
    }
    let _ = app.emit("ai-refreshing", true);
    if let Ok(mut slot) = state.ai_fetch_started.lock() {
        *slot = Some(std::time::Instant::now());
    }
    let app = app.clone();
    let state = state.clone();
    let _ = std::thread::Builder::new()
        .name("hwwidget-ai".into())
        .spawn(move || fetch_and_publish(&app, &state));
}

/// Lettura iniziale (se ci sono segreti) e periodica secondo `prefs.aiRefreshMinutes`.
pub fn spawn_scheduler(app: AppHandle, state: AppState) {
    let has_any = secrets::status(&state.paths).1.has_any();
    if has_any {
        refresh(&app, &state);
    }
    let _ = std::thread::Builder::new()
        .name("hwwidget-ai-scheduler".into())
        .spawn(move || loop {
            std::thread::sleep(Duration::from_secs(10));
            let minutes = state.prefs_snapshot().ai_refresh_minutes.max(1) as u64;
            let due = {
                let last = state.last_ai_fetch.lock().ok().and_then(|v| *v);
                match last {
                    None => secrets::status(&state.paths).1.has_any(),
                    Some(t) => SystemTime::now()
                        .duration_since(t)
                        .map(|d| d.as_secs() >= minutes * 60)
                        .unwrap_or(true),
                }
            };
            if due && !state.ai_refreshing.load(Ordering::SeqCst) {
                refresh(&app, &state);
            }
        });
}
