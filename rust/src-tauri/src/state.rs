//! Stato condiviso dell'app: configurazioni, preferenze, sensori e AI.
//! Un solo punto di composizione; i comandi e i thread condividono questi Arc.

use crate::ai::AiSnapshot;
use crate::autostart;
use crate::corners::CornerProfile;
use crate::model::WidgetConfig;
use crate::paths::AppPaths;
use crate::secrets;
use crate::sensors::{SensorEngine, SensorSnapshot};
use crate::store::{self, Preferences};
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Instant, SystemTime};

#[derive(Clone)]
pub struct AppState {
    pub paths: Arc<AppPaths>,
    pub widgets: Arc<Mutex<Vec<WidgetConfig>>>,
    pub prefs: Arc<Mutex<Preferences>>,
    pub warnings: Arc<Mutex<Vec<String>>>,
    pub engine: Arc<Mutex<SensorEngine>>,
    pub snapshot: Arc<Mutex<SensorSnapshot>>,
    pub ai: Arc<Mutex<AiSnapshot>>,
    pub ai_refreshing: Arc<AtomicBool>,
    pub last_ai_fetch: Arc<Mutex<Option<SystemTime>>>,
    pub ai_fetch_started: Arc<Mutex<Option<Instant>>>,
    /// Tentativi AI consecutivi con problemi (per il retry rapido con backoff).
    pub ai_fail_streak: Arc<AtomicU32>,
    pub hud_active: Arc<AtomicBool>,
    pub widgets_hidden: Arc<AtomicBool>,
    pub save_throttle: Arc<Mutex<HashMap<String, Instant>>>,
    pub backdrop_applied: Arc<Mutex<HashMap<String, bool>>>,
    /// Widget con un salvataggio differito in attesa (throttle di `Moved`/`Resized`).
    pub save_pending: Arc<Mutex<HashSet<String>>>,
    /// Widget il cui menu contestuale HUD è aperto (clic attraverso sospeso).
    pub hud_menu: Arc<Mutex<Option<String>>>,
    pub update: Arc<Mutex<crate::update::UpdateStatus>>,
    pub update_busy: Arc<AtomicBool>,
    /// Raggi rilevati dalle impostazioni di sistema (Windhawk/Windows), aggiornati dal watcher.
    pub corner_profile: Arc<Mutex<CornerProfile>>,
}

impl AppState {
    pub fn new(paths: AppPaths) -> Self {
        let paths = Arc::new(paths);
        let mut warnings = Vec::new();
        // Profilo nuovo: prima di creare directory/file, così l'auto-import dei widget
        // classici avviene solo al primo avvio e non resuscita widget cancellati dopo.
        let fresh_profile =
            !paths.preferences_file.exists() && !paths.widgets_dir.exists();
        if let Err(e) = paths.ensure_dirs() {
            warnings.push(format!("cartella dati non accessibile: {e}"));
        }
        let (mut widgets, widget_warnings) = store::load_widgets(&paths);
        warnings.extend(widget_warnings);

        let (mut prefs, pref_warning) = store::load_preferences(&paths);
        if let Some(w) = pref_warning {
            warnings.push(w);
        }
        // Sincronizza l'avvio con Windows con lo stato reale del registro.
        prefs.autostart = autostart::is_enabled();

        // Migrazioni una-tantum della 2.3.0.
        // (1) I widget importati dalla classica nascevano con `locked=true`: l'utente non
        //     poteva ridimensionarli. Al primo avvio della 2.3.0 li sblocchiamo; il menu
        //     contestuale «Blocca posizione e dimensioni» resta disponibile.
        if !prefs.locked_cleared {
            for w in widgets.iter_mut() {
                if w.locked {
                    w.locked = false;
                    if let Err(e) = store::save_widget(&paths, w) {
                        warnings.push(format!("sblocco widget {} non salvato: {e}", w.id));
                    }
                }
            }
            prefs.locked_cleared = true;
            if let Err(e) = store::save_preferences(&paths, &prefs) {
                warnings.push(format!("preferenze di migrazione non salvate: {e}"));
            }
        }
        // (2) Se il nuovo profilo non ha una chiave DeepSeek valida, importa quella della
        //     versione classica (se valida). Una sola volta: cancellare poi i segreti
        //     dall'Hub non li fa risuscitare; l'import manuale resta nel Hub → AI.
        if !prefs.legacy_keys_imported {
            match secrets::migrate_legacy_keys(&paths) {
                Ok(_) => {
                    prefs.legacy_keys_imported = true;
                    if let Err(e) = store::save_preferences(&paths, &prefs) {
                        warnings.push(format!("preferenze di migrazione non salvate: {e}"));
                    }
                }
                Err(e) => warnings.push(format!("import chiavi dalla versione classica non riuscito: {e}")),
            }
        }

        // Primo avvio: eredita i soli widget della HWWidget classica (%APPDATA%\HWWidget),
        // come la versione precedente installata. Le chiavi classiche sono gestite sopra.
        if widgets.is_empty() && fresh_profile {
            if let Ok(report) = store::import_legacy(&paths, None, false) {
                if report.imported > 0 {
                    let (imported, more) = store::load_widgets(&paths);
                    warnings.extend(more);
                    widgets = imported;
                }
            }
        }
        if widgets.is_empty() {
            let cfg = WidgetConfig::default().sanitized();
            match store::save_widget(&paths, &cfg) {
                Ok(saved) => widgets.push(saved),
                Err(e) => warnings.push(format!("widget iniziale non creato: {e}")),
            }
        }

        let mut engine = SensorEngine::new();
        let snapshot = engine.sample();
        let first_ai = AiSnapshot::default();
        let last_ai_fetch = None;
        let hud_any = widgets.iter().any(|w| !w.closed && w.click_through);

        Self {
            paths,
            widgets: Arc::new(Mutex::new(widgets)),
            prefs: Arc::new(Mutex::new(prefs)),
            warnings: Arc::new(Mutex::new(warnings)),
            engine: Arc::new(Mutex::new(engine)),
            snapshot: Arc::new(Mutex::new(snapshot)),
            ai: Arc::new(Mutex::new(first_ai)),
            ai_refreshing: Arc::new(AtomicBool::new(false)),
            last_ai_fetch: Arc::new(Mutex::new(last_ai_fetch)),
            ai_fetch_started: Arc::new(Mutex::new(None)),
            ai_fail_streak: Arc::new(AtomicU32::new(0)),
            hud_active: Arc::new(AtomicBool::new(hud_any)),
            widgets_hidden: Arc::new(AtomicBool::new(false)),
            save_throttle: Arc::new(Mutex::new(HashMap::new())),
            backdrop_applied: Arc::new(Mutex::new(HashMap::new())),
            save_pending: Arc::new(Mutex::new(HashSet::new())),
            hud_menu: Arc::new(Mutex::new(None)),
            update: Arc::new(Mutex::new(crate::update::UpdateStatus {
                current_version: crate::paths::APP_VERSION.into(),
                state: "idle".into(),
                ..Default::default()
            })),
            update_busy: Arc::new(AtomicBool::new(false)),
            corner_profile: Arc::new(Mutex::new(crate::corners::detect())),
        }
    }

    pub fn widget(&self, id: &str) -> Option<WidgetConfig> {
        self.widgets
            .lock()
            .ok()
            .and_then(|list| list.iter().find(|w| w.id == id).cloned())
    }

    pub fn update_widget_in_memory(&self, cfg: WidgetConfig) -> Option<WidgetConfig> {
        let mut list = self.widgets.lock().ok()?;
        let slot = list.iter_mut().find(|w| w.id == cfg.id)?;
        *slot = cfg.clone();
        Some(cfg)
    }

    pub fn warnings_snapshot(&self) -> Vec<String> {
        self.warnings.lock().map(|w| w.clone()).unwrap_or_default()
    }

    pub fn prefs_snapshot(&self) -> Preferences {
        self.prefs.lock().map(|p| p.clone()).unwrap_or_default()
    }

    pub fn corner_profile_snapshot(&self) -> CornerProfile {
        self.corner_profile.lock().map(|p| p.clone()).unwrap_or_default()
    }

    pub fn snapshot_snapshot(&self) -> SensorSnapshot {
        self.snapshot.lock().map(|s| s.clone()).unwrap_or_default()
    }

    pub fn ai_snapshot(&self) -> AiSnapshot {
        self.ai.lock().map(|a| a.clone()).unwrap_or_default()
    }

    pub fn hud_active(&self) -> bool {
        self.hud_active.load(Ordering::SeqCst)
    }

    pub fn set_widgets_hidden(&self, hidden: bool) {
        self.widgets_hidden.store(hidden, Ordering::SeqCst);
    }
}
