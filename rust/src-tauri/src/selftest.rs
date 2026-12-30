//! `--selftest`: diagnostica offline (config, store, DPAPI, preset, preferenze)
//! in una cartella temporanea casuale rimossa al termine. Nessuna rete, nessun segreto reale.

use crate::model::{
    config_for_preset, find_preset, WidgetConfig, WidgetLayout, PRESETS,
};
use crate::paths::AppPaths;
use crate::secrets::{self, AiSecrets};
use crate::store::{self, Preferences};
use std::fs;
use std::time::{SystemTime, UNIX_EPOCH};

fn temp_dir() -> std::path::PathBuf {
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_nanos())
        .unwrap_or(0);
    std::env::temp_dir().join(format!("hwwidget-selftest-{}-{nanos:x}", std::process::id()))
}

pub fn run() -> i32 {
    let mut passed = 0u32;
    let mut failed = 0u32;
    let mut check = |name: &str, ok: bool, detail: &str| {
        if ok {
            passed += 1;
            println!("  ok   {name}");
        } else {
            failed += 1;
            println!("  FAIL {name}: {detail}");
        }
    };

    println!("HW Widget Rs {} — selftest offline", crate::paths::APP_VERSION);
    let dir = temp_dir();
    let paths = AppPaths::from_data_dir(dir.clone());
    if let Err(e) = paths.ensure_dirs() {
        println!("  FAIL cartella temporanea: {e}");
        return 1;
    }

    // Preset
    check("8 preset definiti", PRESETS.len() == 8, "conteggio errato");
    let tot = find_preset("tutto").map(|p| config_for_preset(p, "t"));
    check(
        "preset TUTTO: righe, 5 elementi",
        tot.as_ref()
            .map(|c| c.layout == WidgetLayout::Rows && c.elements().len() == 5)
            .unwrap_or(false),
        "preset non valido",
    );
    let ds = find_preset("ds").map(|p| config_for_preset(p, "d"));
    check(
        "preset DEEPSEEK: panelgraph con ds",
        ds.as_ref()
            .map(|c| c.layout == WidgetLayout::PanelGraph && c.elements() == vec!["ds"])
            .unwrap_or(false),
        "preset non valido",
    );

    // Sanitizzazione
    let dirty = WidgetConfig {
        id: "../x".into(),
        width: f64::NAN,
        panel_opacity: 99.0,
        graph_seconds: 7,
        show_network: false,
        show_cpu: false,
        show_gpu: false,
        show_ram: false,
        show_disk: false,
        ..Default::default()
    }
    .sanitized();
    check(
        "config: clamp e id normalizzati",
        dirty.id == "main" && dirty.width == 360.0 && dirty.panel_opacity == 1.0 && dirty.graph_seconds == 60,
        "clamp errato",
    );
    check(
        "config: almeno un elemento visibile",
        dirty.elements() == vec!["cpu"],
        "nessun elemento riparato",
    );

    // Store + backup
    let mut cfg = WidgetConfig::default();
    cfg.id = "main".into();
    cfg.name = "Test".into();
    let saved1 = store::save_widget(&paths, &cfg);
    let mut cfg2 = saved1.clone().unwrap_or_default();
    cfg2.width = 410.0;
    let saved2 = store::save_widget(&paths, &cfg2);
    check("store: salvataggio atomico", saved2.is_ok(), "salvataggio fallito");
    let (loaded, _) = store::load_widgets(&paths);
    check(
        "store: rilettura widget",
        loaded.len() == 1 && loaded[0].width == 410.0 && loaded[0].name == "Test",
        "rilettura errata",
    );
    let _ = fs::write(paths.widget_file("main"), b"{rotto");
    let (recovered, warnings) = store::load_widgets(&paths);
    check(
        "store: fallback .bak su file corrotto",
        recovered.len() == 1 && warnings.iter().any(|w| w.contains("backup")),
        "backup non usato",
    );
    // Lascia il file principale valido per i test successivi.
    let _ = store::save_widget(&paths, &recovered[0]);

    // Preferenze
    let prefs = Preferences {
        language: "xx".into(),
        ai_refresh_minutes: 7,
        autostart: false,
        check_updates_startup: true,
        ..Default::default()
    }
    .sanitized();
    check(
        "preferenze: lingua, intervallo, update spenti",
        prefs.language == "it" && prefs.ai_refresh_minutes == 15 && !prefs.check_updates_startup,
        "normalizzazione errata",
    );
    check(
        "preferenze: roundtrip su disco",
        store::save_preferences(&paths, &prefs).is_ok()
            && store::load_preferences(&paths).0.language == "it",
        "roundtrip fallito",
    );

    // DPAPI
    let secret = AiSecrets {
        deepseek_api_key: "sk-selftest-fittizio".into(),
        ..Default::default()
    };
    let saved_secret = secrets::save_secrets(&paths, &secret);
    let raw_ok = fs::read(&paths.secrets_file)
        .map(|b| !b.windows(10).any(|w| w == b"sk-selftest"))
        .unwrap_or(false);
    let loaded_secret = secrets::load_secrets(&paths);
    check(
        "segreti: DPAPI cifra e rilegge",
        saved_secret.is_ok()
            && raw_ok
            && loaded_secret
                .map(|s| s.deepseek_api_key == "sk-selftest-fittizio")
                .unwrap_or(false),
        "DPAPI non funzionante",
    );
    let _ = secrets::clear_secrets(&paths);
    check(
        "segreti: cancellazione senza backup",
        !paths.secrets_file.exists(),
        "file segreti ancora presente",
    );

    // Normalizzazione token
    let token = secrets::normalize_token(r#"{"value":"abc-123"}"#);
    check(
        "token: accetta JSON console",
        token == "abc-123",
        "normalizzazione errata",
    );

    let _ = fs::remove_dir_all(&dir);
    println!();
    println!("Risultato: {passed} ok, {failed} falliti");
    if failed == 0 { 0 } else { 1 }
}
