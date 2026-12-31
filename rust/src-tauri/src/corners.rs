//! Angoli arrotondati dei widget.
//!
//! Il raggio vero della finestra lo decide DWM: Windows 11 usa 8 px per le finestre con
//! preferenza `ROUND`, 4 px per `ROUNDSMALL`, 0 per `DONOTROUND`. Il mod Windhawk
//! `custom-corner-radius` (hook su dwm.exe) sostituisce quei valori con `radius` e
//! `smallRadius` configurati dall'utente (qui: 20 e 4). Il pannello CSS del widget deve
//! disegnare lo stesso raggio, altrimenti si vedono due archi (bordo del pannello dentro
//! il vetro DWM).
//!
//! Qui si rileva il profilo attivo (Windhawk se in esecuzione, mod abilitato e programma
//! non escluso; altrimenti i default di Windows), si calcola il raggio effettivo di ogni
//! widget (override del widget → impostazione globale manuale → rilevato) e si tiene
//! aggiornato tutto quando l'utente cambia la stondatura in Windhawk.

use crate::model::WidgetConfig;
use crate::store::Preferences;
use crate::state::AppState;
use serde::{Deserialize, Serialize};
use tauri::{AppHandle, Emitter};

/// Valore speciale di preferenza/override: segui il rilevamento.
pub const AUTO: f64 = -1.0;
/// Raggio massimo accettato (px).
pub const MAX_RADIUS: f64 = 40.0;
/// `DWMWA_WINDOW_CORNER_PREFERENCE` (stessi valori di `native_win`).
pub const PREF_DONOTROUND: i32 = 1;
pub const PREF_ROUND: i32 = 2;
pub const PREF_ROUNDSMALL: i32 = 3;

const WINDHAWK_MOD_ID: &str = "custom-corner-radius";
const MOD_SETTINGS_KEY: &str = "SOFTWARE\\Windhawk\\Engine\\Mods\\custom-corner-radius\\Settings";

/// Raggi che Windows/Windhawk applicano alle finestre di questo PC.
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CornerProfile {
    /// Raggio per la preferenza `ROUND` (Windhawk `radius`; default Windows 8).
    pub radius: f64,
    /// Raggio per la preferenza `ROUNDSMALL` (Windhawk `smallRadius`; default Windows 4).
    pub small_radius: f64,
    /// `"windhawk"` oppure `"windows"`.
    pub source: String,
}

impl Default for CornerProfile {
    fn default() -> Self {
        Self {
            radius: 8.0,
            small_radius: 4.0,
            source: "windows".into(),
        }
    }
}

/// Preferenza DWM da impostare sulla finestra per ottenere (o avvicinare) `radius`.
pub fn preference_for(radius: f64, profile: &CornerProfile) -> i32 {
    if radius <= 0.5 {
        return PREF_DONOTROUND;
    }
    if (radius - profile.small_radius).abs() < (radius - profile.radius).abs() {
        PREF_ROUNDSMALL
    } else {
        PREF_ROUND
    }
}

/// Raggio effettivo del widget: override del widget → impostazione globale manuale →
/// raggio rilevato.
pub fn effective_radius(
    cfg: Option<&WidgetConfig>,
    prefs: &Preferences,
    profile: &CornerProfile,
) -> f64 {
    if let Some(r) = cfg.and_then(|c| c.corner_radius) {
        if r.is_finite() {
            return r.round().clamp(0.0, MAX_RADIUS);
        }
    }
    if prefs.widget_corner_radius.is_finite() && prefs.widget_corner_radius >= 0.0 {
        return prefs.widget_corner_radius.round().clamp(0.0, MAX_RADIUS);
    }
    profile.radius.round().clamp(0.0, MAX_RADIUS)
}

/// Profilo attivo: Windhawk se sta arrotondando le nostre finestre, altrimenti Windows.
pub fn detect() -> CornerProfile {
    #[cfg(windows)]
    {
        if let Some(profile) = detect_windhawk() {
            return profile;
        }
    }
    CornerProfile::default()
}

/// `perCornerRadius` di Windhawk: quattro interi separati da virgola, in ordine
/// orario da sinistra in alto; i negativi ereditano il raggio base. Il mod usa il
/// massimo come raggio della finestra.
fn parse_per_corner(text: &str) -> Option<[i32; 4]> {
    let parts: Vec<&str> = text.split(',').map(|s| s.trim()).collect();
    if parts.len() != 4 {
        return None;
    }
    let mut out = [0i32; 4];
    for (i, p) in parts.iter().enumerate() {
        out[i] = p.parse::<i32>().ok()?;
    }
    Some(out)
}

#[cfg(windows)]
fn windhawk_profile_path() -> std::path::PathBuf {
    match std::env::var("ProgramData") {
        Ok(dir) if !dir.trim().is_empty() => {
            std::path::PathBuf::from(dir).join("Windhawk").join("userprofile.json")
        }
        _ => std::path::PathBuf::from("C:\\ProgramData\\Windhawk\\userprofile.json"),
    }
}

/// Mod abilitato nel profilo Windhawk? (assente = abilitato; unica eccezione `disabled: true`).
#[cfg(windows)]
fn mod_enabled() -> bool {
    let Ok(bytes) = std::fs::read(windhawk_profile_path()) else {
        return false;
    };
    if bytes.len() > 2 * 1024 * 1024 {
        return false;
    }
    let Ok(value) = serde_json::from_slice::<serde_json::Value>(&bytes) else {
        return false;
    };
    let Some(entry) = value
        .get("mods")
        .and_then(|m| m.get(WINDHAWK_MOD_ID))
    else {
        return false;
    };
    !entry.get("disabled").and_then(|d| d.as_bool()).unwrap_or(false)
}

/// Impostazioni del mod dal registro (HKLM, scritte da Windhawk quando il mod è attivo).
/// Ritorna (radius, smallRadius, perCornerRadius, programmi esclusi).
#[cfg(windows)]
fn mod_settings() -> Option<(i32, i32, Option<[i32; 4]>, Vec<String>)> {
    use winreg::enums::{HKEY_LOCAL_MACHINE, KEY_READ};
    use winreg::RegKey;
    let hklm = RegKey::predef(HKEY_LOCAL_MACHINE);
    let key = hklm.open_subkey_with_flags(MOD_SETTINGS_KEY, KEY_READ).ok()?;
    let radius = key.get_value::<u32, _>("radius").ok()? as i32;
    let small = key
        .get_value::<u32, _>("smallRadius")
        .map(|v| v as i32)
        .unwrap_or(4);
    let per = key
        .get_value::<String, _>("perCornerRadius")
        .unwrap_or_default();
    let excluded = key
        .enum_values()
        .filter_map(|v| v.ok())
        .filter(|(name, _)| name.starts_with("excludedPrograms["))
        .map(|(_, val)| val.to_string())
        .collect::<Vec<_>>();
    Some((radius, small, parse_per_corner(&per), excluded))
}

/// L'eseguibile corrente è tra i programmi esclusi dal mod? (in tal caso Windhawk
/// lascia i widget al raggio originale di Windows).
#[cfg(windows)]
fn exe_excluded(entries: &[String]) -> bool {
    let exe = std::env::current_exe().ok();
    let full = exe
        .as_ref()
        .map(|p| p.display().to_string().replace('/', "\\").to_ascii_uppercase())
        .unwrap_or_default();
    let name = exe
        .as_ref()
        .and_then(|p| p.file_name())
        .map(|n| n.to_string_lossy().to_ascii_uppercase())
        .unwrap_or_else(|| "HWWIDGETRS.EXE".into());
    entries.iter().any(|raw| {
        let e = raw.trim().trim_matches('"').replace('/', "\\").to_ascii_uppercase();
        !e.is_empty() && (e == name || (!full.is_empty() && e == full))
    })
}

/// Windhawk in esecuzione? (snapshot dei processi: veloce, niente refresh completo).
#[cfg(windows)]
fn windhawk_running() -> bool {
    use std::ffi::c_void;
    #[repr(C)]
    struct ProcessEntry32W {
        dw_size: u32,
        cnt_usage: u32,
        th32_process_id: u32,
        th32_default_heap_id: usize,
        th32_module_id: u32,
        cnt_threads: u32,
        th32_parent_process_id: u32,
        pc_pri_class_base: i32,
        dw_flags: u32,
        sz_exe_file: [u16; 260],
    }
    #[link(name = "kernel32")]
    extern "system" {
        fn CreateToolhelp32Snapshot(flags: u32, pid: u32) -> *mut c_void;
        fn Process32FirstW(snapshot: *mut c_void, entry: *mut ProcessEntry32W) -> i32;
        fn Process32NextW(snapshot: *mut c_void, entry: *mut ProcessEntry32W) -> i32;
        fn CloseHandle(handle: *mut c_void) -> i32;
    }
    unsafe {
        let snap = CreateToolhelp32Snapshot(0x0000_0002, 0);
        if snap.is_null() || snap as isize == -1 {
            return false;
        }
        let mut entry: ProcessEntry32W = std::mem::zeroed();
        entry.dw_size = std::mem::size_of::<ProcessEntry32W>() as u32;
        let mut running = false;
        let mut ok = Process32FirstW(snap, &mut entry) != 0;
        while ok {
            let end = entry
                .sz_exe_file
                .iter()
                .position(|&c| c == 0)
                .unwrap_or(entry.sz_exe_file.len());
            if let Ok(name) = String::from_utf16(&entry.sz_exe_file[..end]) {
                if name.eq_ignore_ascii_case("windhawk.exe") {
                    running = true;
                    break;
                }
            }
            ok = Process32NextW(snap, &mut entry) != 0;
        }
        CloseHandle(snap);
        running
    }
}

#[cfg(windows)]
fn detect_windhawk() -> Option<CornerProfile> {
    if !windhawk_running() || !mod_enabled() {
        return None;
    }
    let (radius_raw, small_raw, per_corner, excluded) = mod_settings()?;
    if exe_excluded(&excluded) {
        return None;
    }
    // Come il mod: `radius` -1 lascia il raggio originale (Windows 8); con
    // perCornerRadius il raggio della finestra è il massimo dei quattro angoli.
    let base = if radius_raw >= 0 { radius_raw } else { 8 };
    let radius = match per_corner {
        Some(corners) => corners
            .iter()
            .map(|&c| if c >= 0 { c } else { base })
            .max()
            .unwrap_or(base),
        None => base,
    };
    let small = if small_raw >= 0 { small_raw } else { 4 };
    let norm = |v: i32| v.clamp(0, 100) as f64;
    Some(CornerProfile {
        radius: norm(radius),
        small_radius: norm(small),
        source: "windhawk".into(),
    })
}

/// Ricontrolla il profilo ogni 2 s: se cambia (Windhawk modificato, avviato o chiuso)
/// aggiorna lo stato, avvisa Hub e widget e riapplica la preferenza DWM.
pub fn spawn_watcher(app: AppHandle, state: AppState) {
    let _ = std::thread::Builder::new()
        .name("hwwidget-corners".into())
        .spawn(move || loop {
            std::thread::sleep(std::time::Duration::from_millis(2000));
            let next = detect();
            let changed = state
                .corner_profile
                .lock()
                .map(|cur| *cur != next)
                .unwrap_or(true);
            if !changed {
                continue;
            }
            if let Ok(mut slot) = state.corner_profile.lock() {
                *slot = next.clone();
            }
            let _ = app.emit("corner-profile-changed", &next);
            crate::windows::reapply_widget_corners(&app, &state);
            crate::submenu::reapply_corner(&app, &state);
        });
}

#[cfg(test)]
mod tests {
    use super::*;

    fn profile(radius: f64, small: f64) -> CornerProfile {
        CornerProfile {
            radius,
            small_radius: small,
            source: "windhawk".into(),
        }
    }

    #[test]
    fn preference_matches_windhawk_radii() {
        let p = profile(20.0, 4.0);
        assert_eq!(preference_for(0.0, &p), PREF_DONOTROUND);
        assert_eq!(preference_for(4.0, &p), PREF_ROUNDSMALL);
        assert_eq!(preference_for(20.0, &p), PREF_ROUND);
        // Valori non disponibili: si sceglie il raggio DWM più vicino al pannello.
        assert_eq!(preference_for(2.0, &p), PREF_ROUNDSMALL);
        assert_eq!(preference_for(14.0, &p), PREF_ROUND);
        // Windows default 8/4.
        let w = CornerProfile::default();
        assert_eq!(preference_for(8.0, &w), PREF_ROUND);
        assert_eq!(preference_for(4.0, &w), PREF_ROUNDSMALL);
        assert_eq!(preference_for(0.0, &w), PREF_DONOTROUND);
    }

    #[test]
    fn effective_radius_priority_and_clamp() {
        let p = profile(20.0, 4.0);
        let mut prefs = Preferences::default();
        assert_eq!(prefs.widget_corner_radius, AUTO);
        // Auto: segue il profilo (Windhawk 20).
        assert_eq!(effective_radius(None, &prefs, &p), 20.0);
        // Globale manuale: vince sul profilo.
        prefs.widget_corner_radius = 12.0;
        assert_eq!(effective_radius(None, &prefs, &p), 12.0);
        // Override del widget: vince su tutto.
        let mut cfg = WidgetConfig::default();
        assert_eq!(cfg.corner_radius, None);
        cfg.corner_radius = Some(0.0);
        assert_eq!(effective_radius(Some(&cfg), &prefs, &p), 0.0);
        cfg.corner_radius = Some(4.0);
        assert_eq!(effective_radius(Some(&cfg), &prefs, &p), 4.0);
        // Clamp dei valori fuori scala.
        cfg.corner_radius = Some(999.0);
        assert_eq!(effective_radius(Some(&cfg), &prefs, &p), MAX_RADIUS);
        prefs.widget_corner_radius = 500.0;
        cfg.corner_radius = None;
        assert_eq!(effective_radius(None, &prefs, &p), MAX_RADIUS);
        // AUTO = -1 → raggio rilevato.
        prefs.widget_corner_radius = AUTO;
        assert_eq!(effective_radius(None, &prefs, &p), 20.0);
    }

    #[test]
    fn per_corner_radius_uses_the_largest_corner_like_the_mod() {
        assert_eq!(parse_per_corner("8,8,0,0"), Some([8, 8, 0, 0]));
        assert_eq!(parse_per_corner(" 5, 10 ,5,5 "), Some([5, 10, 5, 5]));
        assert_eq!(parse_per_corner(""), None);
        assert_eq!(parse_per_corner("8,8,0"), None);
        assert_eq!(parse_per_corner("8,8,0,0,1"), None);
        assert_eq!(parse_per_corner("a,b,c,d"), None);
        // Stessa logica di LoadSettings del mod: negativi → raggio base (8 se radius=-1).
        let base = 8;
        let corners = parse_per_corner("8,8,-1,0").unwrap();
        let max = corners
            .iter()
            .map(|&c| if c >= 0 { c } else { base })
            .max()
            .unwrap();
        assert_eq!(max, 8);
        let corners = parse_per_corner("0,0,12,4").unwrap();
        let max = corners
            .iter()
            .map(|&c| if c >= 0 { c } else { base })
            .max()
            .unwrap();
        assert_eq!(max, 12);
    }

    #[test]
    fn excluded_programs_match_exe_name_or_path() {
        let name = std::env::current_exe()
            .ok()
            .and_then(|p| p.file_name().map(|n| n.to_string_lossy().to_ascii_uppercase()))
            .unwrap_or_else(|| "HWWIDGETRS.EXE".into());
        let path = std::env::current_exe()
            .map(|p| p.display().to_string().replace('/', "\\").to_ascii_uppercase())
            .unwrap_or_default();
        assert!(exe_excluded(&[name.to_lowercase()]));
        assert!(exe_excluded(&[format!("\"{}\"", path)]));
        assert!(!exe_excluded(&[]));
        assert!(!exe_excluded(&["notepad.exe".into()]));
    }

    #[test]
    fn profile_serializes_camel_case() {
        let p = profile(20.0, 4.0);
        let text = serde_json::to_string(&p).unwrap();
        assert!(text.contains("\"smallRadius\":4.0"));
        assert!(text.contains("\"radius\":20.0"));
        assert!(text.contains("\"source\":\"windhawk\""));
        let back: CornerProfile = serde_json::from_str(&text).unwrap();
        assert_eq!(back, p);
    }
}
