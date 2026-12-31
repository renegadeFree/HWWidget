//! Sottomenu del menu contestuale in una finestra popup separata.
//!
//! I widget sono finestre strette (316–326 px): il sottomenu non entra accanto al menu
//! principale dentro la finestra del widget. Invece di sovrapporsi al menu, viene
//! mostrato in una piccola finestra trasparente senza cornice, ancorata al bordo del
//! menu (a destra se c'è spazio, altrimenti a sinistra), sopra le altre finestre.
//! Il widget resta proprietario delle azioni: il popup invia l'indice scelto
//! (`submenu_pick`) e il widget esegue l'azione del proprio modello di menu.
//!
//! Ordine delle operazioni: apertura (comando asincrono, perché crea la finestra) e
//! chiusura (sincrono) possono incrociarsi. Il widget assegna a ogni operazione un
//! numero di sequenza crescente; il backend applica solo quelle più recenti.

use crate::native_win;
use crate::state::AppState;
use serde::{Deserialize, Serialize};
use std::sync::Mutex;
use tauri::{
    AppHandle, Emitter, EventTarget, LogicalSize, Manager, PhysicalPosition, WebviewUrl,
    WebviewWindow, WebviewWindowBuilder,
};

/// Label della finestra popup (una sola, riusata per tutti i widget).
pub const LABEL: &str = "widget-submenu";

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SubmenuItem {
    #[serde(default)]
    pub label: String,
    #[serde(default)]
    pub checked: bool,
    #[serde(default)]
    pub sep: bool,
}

/// Ancoraggio in pixel fisici dello schermo: bordi del menu principale e riga del gruppo.
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SubmenuAnchor {
    pub menu_left: i32,
    pub menu_right: i32,
    pub group_top: i32,
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SubmenuState {
    pub owner: String,
    pub theme: String,
    #[serde(default)]
    pub lang: Option<String>,
    pub items: Vec<SubmenuItem>,
    pub anchor: SubmenuAnchor,
    /// Raggio angoli del widget proprietario (px): il popup è una finestra a sé e
    /// deve seguire lo stesso raggio (preferenza DWM + CSS del pannello).
    #[serde(default = "default_corner_radius")]
    pub corner_radius: f64,
}

fn default_corner_radius() -> f64 {
    8.0
}

struct Shared {
    /// Ultima operazione (apertura/chiusura) richiesta dal widget.
    seq: u64,
    state: Option<SubmenuState>,
}

impl Shared {
    const fn new() -> Self {
        Self {
            seq: 0,
            state: None,
        }
    }
}

static SHARED: Mutex<Shared> = Mutex::new(Shared::new());
/// Serializza la creazione della finestra popup (due aperture ravvicinate non devono
/// provare a crearla entrambe).
static CREATE_LOCK: Mutex<()> = Mutex::new(());

fn widget_label(id: &str) -> String {
    format!("widget-{id}")
}

fn owner_of(app: &AppHandle) -> Option<String> {
    let _ = app;
    SHARED
        .lock()
        .ok()
        .and_then(|s| s.state.as_ref().map(|d| d.owner.clone()))
}

fn ensure_window(app: &AppHandle) -> Result<WebviewWindow, String> {
    let _guard = CREATE_LOCK.lock().map_err(|_| "sottomenu occupato".to_string())?;
    if let Some(win) = app.get_webview_window(LABEL) {
        return Ok(win);
    }
    let win = WebviewWindowBuilder::new(app, LABEL, WebviewUrl::App("submenu.html".into()))
        .title("HW Widget menu")
        .inner_size(210.0, 160.0)
        .resizable(false)
        .decorations(false)
        .transparent(true)
        .shadow(false)
        .skip_taskbar(true)
        .always_on_top(true)
        // `focused(false)` → tao mostra la finestra con SW_SHOWNOACTIVATE: il popup non
        // ruba l'attivazione al widget mentre lo si apre o lo si ridimensiona.
        .focused(false)
        .visible(false)
        .build()
        .map_err(|e| format!("sottomenu non creato: {e}"))?;
    if let Ok(hwnd) = win.hwnd() {
        // Stesso stile dei widget: niente cornice né bordo accento, niente taskbar.
        native_win::set_widget_styles(hwnd.0);
    }
    Ok(win)
}

/// Mostra il popup con le voci del gruppo (sostituisce quello eventualmente aperto).
/// La posizione viene calcolata quando il popup comunica la propria dimensione
/// (`submenu_fit`), così può aprire a destra o a sinistra del menu senza sovrapporlo.
///
/// `seq` è il numero di sequenza dell'operazione lato widget: se nel frattempo è stata
/// chiesta un'operazione più recente (altro gruppo, chiusura) questa viene ignorata.
#[tauri::command]
pub async fn submenu_open(
    app: AppHandle,
    id: String,
    theme: String,
    lang: Option<String>,
    items: Vec<SubmenuItem>,
    anchor: SubmenuAnchor,
    seq: u64,
    corner_radius: Option<f64>,
) -> Result<(), String> {
    // Deve essere `async`: la creazione della finestra (`WebviewWindowBuilder::build`)
    // attende che il thread principale processi la richiesta; un comando sincrono gira
    // sul thread principale e si bloccherebbe da solo (bloccando anche gli asset del
    // protocollo interno). In un task asincrono il thread principale resta libero.
    let is_stale = |sh: &Shared| seq < sh.seq;
    if SHARED.lock().map(|sh| is_stale(&sh)).unwrap_or(true) {
        return Ok(());
    }
    let corner_radius = corner_radius
        .filter(|v| v.is_finite())
        .map(|v| v.round().clamp(0.0, crate::corners::MAX_RADIUS))
        .unwrap_or(8.0);
    let win = ensure_window(&app)?;
    let data = SubmenuState {
        owner: id,
        theme,
        lang,
        items,
        anchor,
        corner_radius,
    };
    {
        let Ok(mut sh) = SHARED.lock() else {
            return Ok(());
        };
        if is_stale(&sh) {
            return Ok(());
        }
        sh.seq = seq;
        sh.state = Some(data.clone());
    }
    let _ = win.set_always_on_top(true);
    // Se la WebView è già caricata disegna subito; al primo avvio si presenterà con
    // `submenu_state` al caricamento (l'evento potrebbe arrivare prima del listener).
    let _ = app.emit_to(EventTarget::webview_window(LABEL), "submenu-set", &data);
    Ok(())
}

/// Stato corrente del sottomenu (letto dal popup al caricamento).
#[tauri::command]
pub fn submenu_state() -> Option<SubmenuState> {
    SHARED.lock().ok().and_then(|s| s.state.clone())
}

/// Posizione (fisica) del popup: a destra del menu se c'è spazio nell'area di lavoro,
/// altrimenti a sinistra, altrimenti dentro l'area; in verticale allineata alla riga del
/// gruppo con clamp ai bordi dell'area di lavoro.
pub(crate) fn place_submenu(
    anchor: &SubmenuAnchor,
    w_px: i32,
    h_px: i32,
    area: &native_win::WorkArea,
) -> (i32, i32) {
    let right = anchor.menu_right - 2;
    let left = anchor.menu_left - w_px + 2;
    let x = if right + w_px <= area.right - 4 {
        right
    } else if left >= area.left + 4 {
        left
    } else {
        right.min(area.right - w_px - 4).max(area.left + 4)
    };
    let max_y = (area.bottom - h_px - 4).max(area.top + 4);
    let y = anchor.group_top.clamp(area.top + 4, max_y);
    (x, y)
}

/// Dimensioni misurate del pannello → posiziona (a destra del menu o a sinistra, dentro
/// l'area di lavoro del monitor) e mostra il popup. Se il sottomenu è già stato chiuso
/// (stato assente) non fa nulla: è una misura in ritardo, non un errore.
#[tauri::command]
pub fn submenu_fit(
    app: AppHandle,
    state: tauri::State<'_, AppState>,
    width: f64,
    height: f64,
) -> Result<(), String> {
    let Some(data) = SHARED.lock().ok().and_then(|s| s.state.clone()) else {
        return Ok(());
    };
    let Some(win) = app.get_webview_window(LABEL) else {
        return Ok(());
    };
    let w = if width.is_finite() { width.clamp(120.0, 460.0) } else { 190.0 };
    let h = if height.is_finite() { height.clamp(36.0, 760.0) } else { 120.0 };
    let scale = win.scale_factor().unwrap_or(1.0);
    let w_px = (w * scale).round() as i32;
    let h_px = (h * scale).round() as i32;
    let (x, y) = if let Some(area) =
        native_win::area_for_point(data.anchor.menu_right, data.anchor.group_top)
            .or_else(native_win::primary_area)
    {
        // Il sottomenu è una finestra a sé e può uscire dal widget.
        place_submenu(&data.anchor, w_px, h_px, &area)
    } else {
        (data.anchor.menu_right - 2, data.anchor.group_top)
    };
    let _ = win.set_size(LogicalSize::new(w, h));
    let _ = win.set_position(PhysicalPosition::new(x, y));
    // Stesso raggio del widget proprietario: il popup è una finestra a sé e DWM la
    // arrotonderebbe col raggio globale, non con quello del widget.
    let profile = state.corner_profile_snapshot();
    let corner_pref = crate::corners::preference_for(data.corner_radius, &profile);
    if let Ok(hwnd) = win.hwnd() {
        native_win::set_corner_preference(hwnd.0, corner_pref);
    }
    let _ = win.show();
    // Il popup diventa la finestra attiva (senza cornice: nessun bordo accento): così
    // tasti come Esc arrivano al popup e non all'applicazione che era in primo piano.
    let _ = win.set_focus();
    // Il popup, mostrandosi, deve ricevere il focus della propria WebView in modo
    // deterministico: così il suo documento sa di averlo (evento `focus`) e il widget
    // distingue il focus passato al popup (menu aperto) da un clic fuori (chiusura).
    // `WM_SETFOCUS` sul parent viene inoltrato da wry al child WebView2; l'invio avviene
    // sul thread principale, dopo che `show()` è stato processato.
    if let Ok(h) = win.hwnd() {
        let raw = h.0 as isize;
        let _ = app.run_on_main_thread(move || {
            #[cfg(windows)]
            unsafe {
                #[link(name = "user32")]
                extern "system" {
                    fn SendMessageW(hwnd: *mut std::ffi::c_void, msg: u32, wparam: usize, lparam: isize) -> isize;
                }
                SendMessageW(raw as *mut std::ffi::c_void, 0x0007, 0, 0);
            }
            #[cfg(not(windows))]
            let _ = raw;
        });
    }
    if let Ok(hwnd) = win.hwnd() {
        native_win::set_widget_styles(hwnd.0);
        native_win::set_corner_preference(hwnd.0, corner_pref);
    }
    Ok(())
}

/// Riapplica la preferenza angoli al popup se è aperto (cambio del profilo rilevato).
pub fn reapply_corner(app: &AppHandle, state: &AppState) {
    let Some(win) = app.get_webview_window(LABEL) else {
        return;
    };
    if !win.is_visible().unwrap_or(false) {
        return;
    }
    let Some(corner) = SHARED
        .lock()
        .ok()
        .and_then(|s| s.state.as_ref().map(|d| d.corner_radius))
    else {
        return;
    };
    if let Ok(hwnd) = win.hwnd() {
        let profile = state.corner_profile_snapshot();
        native_win::set_corner_preference(hwnd.0, crate::corners::preference_for(corner, &profile));
    }
}

/// Il popup è visibile e ha il focus (foreground o focus di tastiera su un suo child)?
/// Rete di sicurezza lato sistema per il widget quando il blur potrebbe essere causato
/// dal popup stesso che si mostra.
#[tauri::command]
pub fn submenu_has_focus(app: AppHandle) -> bool {
    #[cfg(windows)]
    {
        use std::ffi::c_void;
        use std::mem::size_of;
        use std::ptr;
        #[repr(C)]
        struct GuiThreadInfo {
            cb_size: u32,
            flags: u32,
            hwnd_active: *mut c_void,
            hwnd_focus: *mut c_void,
            hwnd_capture: *mut c_void,
            hwnd_menu_owner: *mut c_void,
            hwnd_move_size: *mut c_void,
            hwnd_caret: *mut c_void,
            rc_caret: [i32; 4],
        }
        #[link(name = "user32")]
        extern "system" {
            fn IsWindowVisible(hwnd: *mut c_void) -> i32;
            fn GetForegroundWindow() -> *mut c_void;
            fn GetWindowThreadProcessId(hwnd: *mut c_void, pid: *mut u32) -> u32;
            fn GetGUIThreadInfo(tid: u32, info: *mut GuiThreadInfo) -> i32;
            fn IsChild(parent: *mut c_void, child: *mut c_void) -> i32;
            fn GetAncestor(hwnd: *mut c_void, flags: u32) -> *mut c_void;
        }
        let Some(win) = app.get_webview_window(LABEL) else {
            return false;
        };
        let Ok(h) = win.hwnd() else {
            return false;
        };
        let popup = h.0;
        unsafe {
            if IsWindowVisible(popup) == 0 {
                return false;
            }
            if GetForegroundWindow() == popup {
                return true;
            }
            let tid = GetWindowThreadProcessId(popup, ptr::null_mut());
            if tid == 0 {
                return false;
            }
            let mut gi = GuiThreadInfo {
                cb_size: size_of::<GuiThreadInfo>() as u32,
                flags: 0,
                hwnd_active: ptr::null_mut(),
                hwnd_focus: ptr::null_mut(),
                hwnd_capture: ptr::null_mut(),
                hwnd_menu_owner: ptr::null_mut(),
                hwnd_move_size: ptr::null_mut(),
                hwnd_caret: ptr::null_mut(),
                rc_caret: [0; 4],
            };
            if GetGUIThreadInfo(tid, &mut gi) == 0 || gi.hwnd_focus.is_null() {
                return false;
            }
            let f = gi.hwnd_focus;
            f == popup || IsChild(popup, f) != 0 || GetAncestor(f, 2) == popup
        }
    }
    #[cfg(not(windows))]
    {
        let _ = app;
        false
    }
}

/// Voce scelta nel popup: l'indice (tra le voci senza separatori) va al widget proprietario.
#[tauri::command]
pub fn submenu_pick(app: AppHandle, index: usize) {
    if let Some(owner) = owner_of(&app) {
        let _ = app.emit_to(
            EventTarget::webview_window(widget_label(&owner)),
            "submenu-pick",
            serde_json::json!({ "index": index }),
        );
    }
}

/// Il puntatore è entrato/uscito dal popup (per non chiuderlo mentre lo si raggiunge).
#[tauri::command]
pub fn submenu_hover(app: AppHandle, inside: bool) {
    if let Some(owner) = owner_of(&app) {
        let _ = app.emit_to(
            EventTarget::webview_window(widget_label(&owner)),
            "submenu-hover",
            serde_json::json!({ "inside": inside }),
        );
    }
}

/// Il popup ha preso o perso il focus: il widget distingue il focus passato al popup
/// (il menu resta aperto) dal focus andato altrove (clic fuori: si chiude).
#[tauri::command]
pub fn submenu_focus(app: AppHandle, focused: bool) {
    if let Some(owner) = owner_of(&app) {
        let _ = app.emit_to(
            EventTarget::webview_window(widget_label(&owner)),
            "submenu-focus",
            serde_json::json!({ "focused": focused }),
        );
    }
}

/// Il popup chiede la chiusura (Esc): il widget chiude menu e sottomenu.
#[tauri::command]
pub fn submenu_dismiss(app: AppHandle) {
    if let Some(owner) = owner_of(&app) {
        let _ = app.emit_to(
            EventTarget::webview_window(widget_label(&owner)),
            "submenu-dismiss",
            (),
        );
    }
}

/// Nasconde il popup e dimentica lo stato (chiamata dal widget alla chiusura del menu,
/// con il numero di sequenza dell'operazione, e dal backend quando chiude un menu HUD).
#[tauri::command]
pub fn submenu_close(app: AppHandle, seq: Option<u64>) {
    let seq = seq.unwrap_or(u64::MAX);
    let applied = {
        let Ok(mut sh) = SHARED.lock() else {
            return;
        };
        if seq < sh.seq {
            // È già arrivata un'operazione più recente (es. riapertura): non chiudere.
            false
        } else {
            sh.seq = seq;
            sh.state = None;
            true
        }
    };
    if applied {
        hide_window(&app);
    }
}

/// Versione interna di `submenu_close` (usata da `hud_menu` quando il menu si chiude):
/// nasconde la finestra e azzera lo stato.
pub fn hide(app: &AppHandle) {
    if let Ok(mut sh) = SHARED.lock() {
        sh.state = None;
    }
    hide_window(app);
}

fn hide_window(app: &AppHandle) {
    if let Some(win) = app.get_webview_window(LABEL) {
        let _ = win.hide();
        if let Ok(hwnd) = win.hwnd() {
            native_win::set_widget_styles(hwnd.0);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn area(left: i32, top: i32, right: i32, bottom: i32) -> native_win::WorkArea {
        native_win::WorkArea {
            device: String::new(),
            left,
            top,
            right,
            bottom,
            primary: true,
        }
    }

    fn anchor(menu_left: i32, menu_right: i32, group_top: i32) -> SubmenuAnchor {
        SubmenuAnchor {
            menu_left,
            menu_right,
            group_top,
        }
    }

    #[test]
    fn submenu_opens_to_the_right_when_there_is_room() {
        let a = anchor(100, 310, 240);
        // right = 308, 308+190 = 498 <= 1916: sta a destra del menu, allineato al gruppo.
        assert_eq!(place_submenu(&a, 190, 150, &area(0, 0, 1920, 1040)), (308, 240));
    }

    #[test]
    fn submenu_flips_to_the_left_when_right_is_outside() {
        // Menu a ridosso del bordo destro: right = 1898, 1898+190 > 1916; left = 1700-190+2 = 1512.
        let a = anchor(1700, 1900, 200);
        assert_eq!(place_submenu(&a, 190, 150, &area(0, 0, 1920, 1040)), (1512, 200));
    }

    #[test]
    fn submenu_flips_to_the_left_on_a_left_monitor() {
        // Monitor secondario a sinistra (area -1920..0): il menu è a -1559..-1249.
        // A destra: -1251+190 = -1061 <= -4 → sta a destra dentro l'area.
        let a = anchor(-1559, -1249, 464);
        assert_eq!(
            place_submenu(&a, 190, 150, &area(-1920, 0, 0, 1040)),
            (-1251, 464)
        );
        // Se il menu è a ridosso del bordo destro dell'area, apre a sinistra.
        let b = anchor(-300, -20, 100);
        assert_eq!(
            place_submenu(&b, 190, 150, &area(-1920, 0, 0, 1040)),
            (-300 - 190 + 2, 100)
        );
    }

    #[test]
    fn submenu_stays_inside_when_neither_side_has_room() {
        // Area stretta 0..400: a destra 298+200 > 396, a sinistra 150-200+2 < 4 → clamp.
        let a = anchor(150, 300, 50);
        let (x, _) = place_submenu(&a, 200, 100, &area(0, 0, 400, 800));
        assert_eq!(x, 196);
        assert!(x >= 4 && x + 200 <= 400 - 4);
    }

    #[test]
    fn submenu_y_is_clamped_to_the_work_area() {
        let a = anchor(100, 310, 1030);
        // 1040-150-4 = 886: il bordo inferiore del popup resta dentro l'area di lavoro.
        assert_eq!(place_submenu(&a, 190, 150, &area(0, 0, 1920, 1040)).1, 886);
        let b = anchor(100, 310, -50);
        assert_eq!(place_submenu(&b, 190, 150, &area(0, 0, 1920, 1040)).1, 4);
        // Popup più alto dell'area: si ancora in cima senza uscire.
        assert_eq!(place_submenu(&b, 190, 2000, &area(0, 0, 1920, 1040)).1, 4);
    }

    #[test]
    fn submenu_open_after_close_sequence_is_ordered() {
        // Simula l'ordine delle operazioni: una chiusura con seq più alta non viene
        // scavalcata da un'apertura con seq più bassa arrivata in ritardo.
        let mut sh = Shared::new();
        let open_stale = |sh: &mut Shared, seq: u64| -> bool {
            if seq < sh.seq {
                return false;
            }
            sh.seq = seq;
            true
        };
        // chiusura seq=10 applicata, poi apertura ritardata seq=9 → ignorata.
        sh.seq = 10;
        sh.state = None;
        assert!(!open_stale(&mut sh, 9));
        assert!(sh.state.is_none());
        // nuova apertura seq=11 → applicata.
        assert!(open_stale(&mut sh, 11));
        assert_eq!(sh.seq, 11);
        // chiusura vecchia seq=10 → ignorata (seq 11 più recente).
        assert!(10 < sh.seq);
    }
}
