//! Menu contestuale dei widget in HUD (clic attraverso).
//!
//! Con `clickThrough` attivo il widget ignora il mouse (`WS_EX_TRANSPARENT`) e il tasto
//! destro non arriverebbe alla WebView. Un hook globale `WH_MOUSE_LL` rileva il tasto
//! destro sopra un widget in clic attraverso: sopprime il clic per la finestra sotto,
//! sospende temporaneamente il clic attraverso del solo widget, chiede alla WebView di
//! aprire il menu contestuale e ripristina tutto alla chiusura (o a un clic fuori).

use crate::state::AppState;
use crate::windows;
use tauri::{AppHandle, Emitter, EventTarget};

/// Chiude il menu HUD aperto (se c'è), ripristina il clic attraverso e avvisa la WebView.
pub fn close_menu(app: &AppHandle, state: &AppState) {
    // Anche il sottomenu (finestra popup separata) va nascosto con il menu.
    crate::submenu::hide(app);
    let id = state.hud_menu.lock().ok().and_then(|mut m| m.take());
    if let Some(id) = id {
        restore(app, state, &id);
        // Solo la WebView del widget che ha il menu: `emit` di Tauri invia a tutti i target.
        let _ = app.emit_to(
            EventTarget::webview_window(windows::widget_label(&id)),
            "hud-menu-close",
            (),
        );
    }
}

/// Chiusura richiesta dalla WebView (azione scelta, clic fuori dal menu): ripristina il
/// clic attraverso solo se il menu aperto è quello di `id`.
pub fn menu_closed(app: &AppHandle, state: &AppState, id: &str) {
    let matched = state
        .hud_menu
        .lock()
        .map(|mut m| {
            if m.as_deref() == Some(id) {
                *m = None;
                true
            } else {
                false
            }
        })
        .unwrap_or(false);
    if matched {
        restore(app, state, id);
    }
}

fn restore(app: &AppHandle, state: &AppState, id: &str) {
    #[cfg(windows)]
    hook::clear_open_hwnd();
    if let Some(cfg) = state.widget(id) {
        if !cfg.closed && cfg.click_through {
            windows::set_widget_click_through(app, id, true);
        }
    }
}

pub fn spawn(app: AppHandle, state: AppState) {
    #[cfg(windows)]
    hook::spawn(app, state);
    #[cfg(not(windows))]
    {
        let _ = (app, state);
    }
}

/// Aggiorna l'elenco delle finestre dei widget in clic attraverso (per l'hook).
pub fn sync_widgets(app: &AppHandle, state: &AppState) {
    #[cfg(windows)]
    hook::sync_widgets(app, state);
    #[cfg(not(windows))]
    {
        let _ = (app, state);
    }
}

#[cfg(windows)]
mod hook {
    use super::AppState;
    use crate::windows;
    use std::ffi::c_void;
    use std::ptr;
    use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
    use std::sync::mpsc::{self, Sender};
    use std::sync::{Mutex, OnceLock};
    use tauri::{AppHandle, Emitter, EventTarget, Manager};

    type Hwnd = *mut c_void;
    type Hook = *mut c_void;

    const WM_LBUTTONDOWN: u32 = 0x0201;
    const WM_RBUTTONDOWN: u32 = 0x0204;
    const WM_RBUTTONUP: u32 = 0x0205;
    const WH_MOUSE_LL: i32 = 14;

    #[repr(C)]
    #[derive(Clone, Copy, Default)]
    struct Point {
        x: i32,
        y: i32,
    }

    #[repr(C)]
    #[derive(Clone, Copy, Default)]
    struct Rect {
        left: i32,
        top: i32,
        right: i32,
        bottom: i32,
    }

    #[repr(C)]
    struct MsllHookStruct {
        pt: Point,
        mouse_data: u32,
        flags: u32,
        time: u32,
        extra_info: usize,
    }

    #[repr(C)]
    struct Msg {
        hwnd: Hwnd,
        message: u32,
        wparam: usize,
        lparam: isize,
        time: u32,
        pt: Point,
        lprivate: u32,
    }

    #[link(name = "user32")]
    extern "system" {
        fn SetWindowsHookExW(
            id_hook: i32,
            lpfn: Option<unsafe extern "system" fn(i32, usize, isize) -> isize>,
            hmod: *mut c_void,
            thread_id: u32,
        ) -> Hook;
        fn CallNextHookEx(hhook: Hook, ncode: i32, wparam: usize, lparam: isize) -> isize;
        fn GetMessageW(msg: *mut Msg, hwnd: Hwnd, min: u32, max: u32) -> i32;
        fn TranslateMessage(msg: *const Msg) -> i32;
        fn DispatchMessageW(msg: *const Msg) -> isize;
        fn GetWindowRect(hwnd: Hwnd, rect: *mut Rect) -> i32;
        fn IsWindowVisible(hwnd: Hwnd) -> i32;
        fn ScreenToClient(hwnd: Hwnd, pt: *mut Point) -> i32;
        fn GetDpiForWindow(hwnd: Hwnd) -> u32;
        fn GetModuleHandleW(name: *const u16) -> *mut c_void;
        fn WindowFromPoint(point: Point) -> Hwnd;
        fn GetAncestor(hwnd: Hwnd, flags: u32) -> Hwnd;
        fn EnumWindows(lpfn: Option<unsafe extern "system" fn(Hwnd, isize) -> i32>, lparam: isize) -> i32;
    }

    #[derive(Clone, Copy)]
    struct MouseEvt {
        right: bool,
        x: i32,
        y: i32,
    }

    static TX: OnceLock<Sender<MouseEvt>> = OnceLock::new();
    static HWNDS: OnceLock<Mutex<Vec<isize>>> = OnceLock::new();
    static OPEN_HWND: AtomicIsize = AtomicIsize::new(0);
    static SWALLOW_UP: AtomicBool = AtomicBool::new(false);

    fn hwnds() -> &'static Mutex<Vec<isize>> {
        HWNDS.get_or_init(|| Mutex::new(Vec::new()))
    }

    pub(super) fn clear_open_hwnd() {
        OPEN_HWND.store(0, Ordering::SeqCst);
    }

    pub fn spawn(app: AppHandle, state: AppState) {
        sync_widgets(&app, &state);
        let (tx, rx) = mpsc::channel::<MouseEvt>();
        if TX.set(tx).is_err() {
            return;
        }
        // Worker: esegue le azioni (apre/chiude il menu) fuori dall'hook.
        let worker_app = app.clone();
        let worker_state = state.clone();
        let _ = std::thread::Builder::new()
            .name("hwwidget-hud-menu".into())
            .spawn(move || {
                while let Ok(evt) = rx.recv() {
                    handle(&worker_app, &worker_state, evt);
                }
            });
        // Thread dell'hook: installa WH_MOUSE_LL e pompa i messaggi.
        let _ = std::thread::Builder::new()
            .name("hwwidget-mouse-hook".into())
            .spawn(|| unsafe {
                let hmod = GetModuleHandleW(ptr::null());
                let hook = SetWindowsHookExW(WH_MOUSE_LL, Some(mouse_proc), hmod, 0);
                if hook.is_null() {
                    eprintln!("HW Widget: hook del mouse non installato");
                    return;
                }
                let mut msg: Msg = std::mem::zeroed();
                while GetMessageW(&mut msg, ptr::null_mut(), 0, 0) > 0 {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            });
    }

    pub fn sync_widgets(app: &AppHandle, state: &AppState) {
        let list = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
        let mut out = Vec::new();
        for cfg in list.iter().filter(|w| w.click_through) {
            if let Some(win) = app.get_webview_window(&windows::widget_label(&cfg.id)) {
                if let Ok(h) = win.hwnd() {
                    out.push(h.0 as isize);
                }
            }
        }
        if let Ok(mut g) = hwnds().lock() {
            *g = out;
        }
    }

    /// Il widget è visibile in quel punto (non coperto da un'altra finestra)?
    /// Con il clic attraverso `WindowFromPoint` restituisce la finestra SOTTO il widget:
    /// si confronta l'ordine z (EnumWindows è dall'alto in basso) tra il widget e quella.
    fn above_point(hwnd: Hwnd, x: i32, y: i32) -> bool {
        struct ZCtx {
            widget: isize,
            below: isize,
            idx: i32,
            wi: i32,
            bi: i32,
        }
        unsafe extern "system" fn visit(h: Hwnd, lparam: isize) -> i32 {
            let ctx = &mut *(lparam as *mut ZCtx);
            if h as isize == ctx.widget {
                ctx.wi = ctx.idx;
            }
            if h as isize == ctx.below {
                ctx.bi = ctx.idx;
            }
            ctx.idx += 1;
            if ctx.wi >= 0 && ctx.bi >= 0 {
                0
            } else {
                1
            }
        }
        unsafe {
            let under = WindowFromPoint(Point { x, y });
            if under.is_null() {
                return true;
            }
            let root = GetAncestor(under, 2); // GA_ROOT
            let root = if root.is_null() { under } else { root };
            if root == hwnd {
                return true;
            }
            let mut ctx = ZCtx {
                widget: hwnd as isize,
                below: root as isize,
                idx: 0,
                wi: -1,
                bi: -1,
            };
            EnumWindows(Some(visit), &mut ctx as *mut _ as isize);
            if ctx.wi >= 0 && ctx.bi >= 0 {
                ctx.wi < ctx.bi
            } else {
                true
            }
        }
    }

    unsafe extern "system" fn mouse_proc(code: i32, wparam: usize, lparam: isize) -> isize {
        if code >= 0 {
            let msg = wparam as u32;
            if msg == WM_RBUTTONDOWN {
                let info = &*(lparam as *const MsllHookStruct);
                let (x, y) = (info.pt.x, info.pt.y);
                let mut over = 0isize;
                if let Ok(list) = hwnds().lock() {
                    for &h in list.iter() {
                        let hwnd = h as Hwnd;
                        if IsWindowVisible(hwnd) == 0 {
                            continue;
                        }
                        let mut r = Rect::default();
                        if GetWindowRect(hwnd, &mut r) != 0
                            && x >= r.left
                            && x < r.right
                            && y >= r.top
                            && y < r.bottom
                            && above_point(hwnd, x, y)
                        {
                            over = h;
                            break;
                        }
                    }
                }
                let open = OPEN_HWND.load(Ordering::SeqCst);
                if over != 0 {
                    if let Some(tx) = TX.get() {
                        let _ = tx.send(MouseEvt { right: true, x, y });
                    }
                    // Sopprime il tasto destro per la finestra sotto, tranne quando il
                    // menu è già aperto su questo widget (riposizionamento lato WebView).
                    if open != over {
                        SWALLOW_UP.store(true, Ordering::SeqCst);
                        return 1;
                    }
                    return CallNextHookEx(ptr::null_mut(), code, wparam, lparam);
                } else if open != 0 {
                    // Tasto destro altrove con un menu HUD aperto: chiudilo.
                    if let Some(tx) = TX.get() {
                        let _ = tx.send(MouseEvt { right: true, x, y });
                    }
                }
            } else if msg == WM_RBUTTONUP {
                if SWALLOW_UP.swap(false, Ordering::SeqCst) {
                    return 1;
                }
            } else if msg == WM_LBUTTONDOWN && OPEN_HWND.load(Ordering::SeqCst) != 0 {
                // Il tasto sinistro non viene mai soppresso: serve solo a chiudere il menu
                // quando il clic cade fuori dal widget che lo ha aperto.
                let info = &*(lparam as *const MsllHookStruct);
                if let Some(tx) = TX.get() {
                    let _ = tx.send(MouseEvt {
                        right: false,
                        x: info.pt.x,
                        y: info.pt.y,
                    });
                }
            }
        }
        CallNextHookEx(ptr::null_mut(), code, wparam, lparam)
    }

    fn rect_of(app: &AppHandle, id: &str) -> Option<(Hwnd, Rect)> {
        let win = app.get_webview_window(&windows::widget_label(id))?;
        let hwnd = win.hwnd().ok()?.0;
        if unsafe { IsWindowVisible(hwnd) } == 0 {
            return None;
        }
        let mut r = Rect::default();
        if unsafe { GetWindowRect(hwnd, &mut r) } == 0 {
            return None;
        }
        Some((hwnd, r))
    }

    fn contains(r: &Rect, x: i32, y: i32) -> bool {
        x >= r.left && x < r.right && y >= r.top && y < r.bottom
    }

    /// Il punto è dentro il popup del sottomenu (finestra separata, fuori dal widget)?
    fn submenu_contains(app: &AppHandle, x: i32, y: i32) -> bool {
        let Some(win) = app.get_webview_window(crate::submenu::LABEL) else {
            return false;
        };
        let Ok(hwnd) = win.hwnd() else {
            return false;
        };
        let h = hwnd.0;
        if unsafe { IsWindowVisible(h) } == 0 {
            return false;
        }
        let mut r = Rect::default();
        if unsafe { GetWindowRect(h, &mut r) } == 0 {
            return false;
        }
        contains(&r, x, y)
    }

    fn hit(app: &AppHandle, state: &AppState, x: i32, y: i32) -> Option<(String, Hwnd, Point)> {
        let list = state.widgets.lock().map(|w| w.clone()).unwrap_or_default();
        let mut cands: Vec<_> = list
            .into_iter()
            .filter(|w| !w.closed && w.click_through)
            .collect();
        // Prima i widget sempre in primo piano, poi l'ordine di creazione.
        cands.sort_by_key(|w| !w.topmost);
        for cfg in cands {
            let Some((hwnd, r)) = rect_of(app, &cfg.id) else {
                continue;
            };
            if !contains(&r, x, y) {
                continue;
            }
            let mut pt = Point { x, y };
            unsafe { ScreenToClient(hwnd, &mut pt) };
            let dpi = unsafe { GetDpiForWindow(hwnd) }.max(96) as f64;
            let scale = dpi / 96.0;
            let pt = Point {
                x: (pt.x as f64 / scale).round() as i32,
                y: (pt.y as f64 / scale).round() as i32,
            };
            return Some((cfg.id, hwnd, pt));
        }
        None
    }

    fn handle(app: &AppHandle, state: &AppState, evt: MouseEvt) {
        let open = state.hud_menu.lock().ok().and_then(|m| m.clone());
        if let Some(id) = open {
            let inside = rect_of(app, &id)
                .map(|(_, r)| contains(&r, evt.x, evt.y))
                .unwrap_or(false);
            // Un clic sul popup del sottomenu non è "fuori dal menu": lo gestisce il popup.
            if inside || submenu_contains(app, evt.x, evt.y) {
                // Il clic dentro il widget (voce di menu o chiusura) lo gestisce la WebView.
                return;
            }
            // Clic fuori dal widget con menu aperto: chiude e ripristina il clic attraverso.
            super::close_menu(app, state);
            if !evt.right {
                return;
            }
            // Tasto destro su un altro widget in clic attraverso: apre il suo menu.
        } else if !evt.right {
            return;
        }
        let Some((id, hwnd, pt)) = hit(app, state, evt.x, evt.y) else {
            return;
        };
        if let Ok(mut m) = state.hud_menu.lock() {
            *m = Some(id.clone());
        }
        OPEN_HWND.store(hwnd as isize, Ordering::SeqCst);
        windows::set_widget_click_through(app, &id, false);
        if app.get_webview_window(&windows::widget_label(&id)).is_some() {
            // Invio mirato al solo widget cliccato: gli altri non devono aprire il menu.
            let _ = app.emit_to(
                EventTarget::webview_window(windows::widget_label(&id)),
                "hud-menu-open",
                serde_json::json!({ "x": pt.x, "y": pt.y }),
            );
        } else {
            super::close_menu(app, state);
        }
    }
}
