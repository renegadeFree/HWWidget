//! Interop Win32 per ciò che Tauri non espone direttamente:
//! - angoli arrotondati DWM e bordo trasparente (come Backdrop.cs classico);
//! - materiali finestra: blur/Acrylic legacy con tint (SetWindowCompositionAttribute),
//!   Mica / Mica Alt / Acrylic DWM (DWMWA_SYSTEMBACKDROP_TYPE);
//! - aree di lavoro dei monitor per posizioni relative al monitor (formato classico).

use std::ffi::c_void;

pub type Hwnd = *mut c_void;

#[cfg(windows)]
mod imp {
    #![allow(dead_code)]
    use super::*;
    use std::mem::size_of;
    use std::ptr;

    #[repr(C)]
    #[derive(Clone, Copy, Default)]
    struct Rect {
        left: i32,
        top: i32,
        right: i32,
        bottom: i32,
    }

    #[repr(C)]
    struct MonitorInfoEx {
        cb_size: u32,
        rc_monitor: Rect,
        rc_work: Rect,
        dw_flags: u32,
        sz_device: [u16; 32],
    }

    #[repr(C)]
    struct Point {
        x: i32,
        y: i32,
    }

    #[repr(C)]
    struct AccentPolicy {
        accent_state: i32,
        accent_flags: i32,
        gradient_color: u32,
        animation_id: i32,
    }

    #[repr(C)]
    struct WindowCompositionAttributeData {
        attribute: i32,
        data: *mut c_void,
        size_of_data: i32,
    }

    type Hmonitor = *mut c_void;
    type Hdc = *mut c_void;
    type MonitorEnumProc = unsafe extern "system" fn(Hmonitor, Hdc, *mut Rect, isize) -> i32;

    #[link(name = "dwmapi")]
    extern "system" {
        fn DwmSetWindowAttribute(hwnd: Hwnd, attr: u32, value: *const c_void, size: u32) -> i32;
    }

    #[link(name = "user32")]
    extern "system" {
        fn EnumDisplayMonitors(hdc: Hdc, clip: *const Rect, proc: MonitorEnumProc, lparam: isize) -> i32;
        fn GetMonitorInfoW(monitor: Hmonitor, info: *mut MonitorInfoEx) -> i32;
        fn MonitorFromWindow(hwnd: Hwnd, flags: u32) -> Hmonitor;
        fn MonitorFromPoint(point: Point, flags: u32) -> Hmonitor;
        fn GetWindowLongPtrW(hwnd: Hwnd, index: i32) -> isize;
        fn SetWindowLongPtrW(hwnd: Hwnd, index: i32, value: isize) -> isize;
        fn FindWindowW(class: *const u16, title: *const u16) -> Hwnd;
        fn FindWindowExW(parent: Hwnd, after: Hwnd, class: *const u16, title: *const u16) -> Hwnd;
    }

    #[link(name = "kernel32")]
    extern "system" {
        fn GetModuleHandleW(name: *const u16) -> *mut c_void;
        fn GetProcAddress(module: *mut c_void, name: *const u8) -> *mut c_void;
    }

    const DWMWA_USE_IMMERSIVE_DARK_MODE: u32 = 20;
    const DWMWA_WINDOW_CORNER_PREFERENCE: u32 = 33;
    const DWMWA_BORDER_COLOR: u32 = 34;
    const DWMWA_SYSTEMBACKDROP_TYPE: u32 = 38;
    const DWMWCP_DONOTROUND: i32 = 1;
    const DWMWCP_ROUND: i32 = 2;
    const DWMWCP_ROUNDSMALL: i32 = 3;
    const DWMWA_COLOR_NONE: u32 = 0xFFFF_FFFE;
    const DWMSBT_NONE: i32 = 1;
    const DWMSBT_MAINWINDOW: i32 = 2;
    const DWMSBT_TRANSIENTWINDOW: i32 = 3;
    const DWMSBT_TABBEDWINDOW: i32 = 4;

    const WCA_ACCENT_POLICY: i32 = 19;
    const ACCENT_DISABLED: i32 = 0;
    const ACCENT_ENABLE_BLURBEHIND: i32 = 3;
    const ACCENT_ENABLE_ACRYLICBLURBEHIND: i32 = 4;

    const MONITOR_DEFAULTTONEAREST: u32 = 2;
    const MONITORINFOF_PRIMARY: u32 = 1;
    const GWL_EXSTYLE: i32 = -20;
    const GWL_STYLE: i32 = -16;
    const GWLP_HWNDPARENT: i32 = -8;
    const WS_EX_TOOLWINDOW: isize = 0x0000_0080;
    const WS_EX_NOACTIVATE: isize = 0x0800_0000;
    /// Bit di cornice (didascalia + ridimensionamento + menu di sistema): una finestra che
    /// li ha riceve da Windows il bordo accento (arancione su questo PC) quando il clic la
    /// rende attiva. Il widget è senza cornice: questi bit vanno tolti per non far
    /// comparire la barra attorno al widget.
    const WS_FRAME_BITS: isize =
        0x00C0_0000 | 0x0004_0000 | 0x0008_0000 | 0x0002_0000 | 0x0001_0000;
    fn dwm_set(hwnd: Hwnd, attr: u32, value: &i32) -> bool {
        unsafe {
            DwmSetWindowAttribute(
                hwnd,
                attr,
                value as *const i32 as *const c_void,
                size_of::<i32>() as u32,
            ) == 0
        }
    }

    fn set_accent(hwnd: Hwnd, state: i32, flags: i32, gradient: u32) -> bool {
        let mut policy = AccentPolicy {
            accent_state: state,
            accent_flags: flags,
            gradient_color: gradient,
            animation_id: 0,
        };
        let mut data = WindowCompositionAttributeData {
            attribute: WCA_ACCENT_POLICY,
            data: &mut policy as *mut AccentPolicy as *mut c_void,
            size_of_data: size_of::<AccentPolicy>() as i32,
        };
        // SetWindowCompositionAttribute è un export non documentato di user32.dll:
        // non esiste nella libreria di import, va risolto a runtime (come fa il C#).
        type SwcaFn = unsafe extern "system" fn(Hwnd, *mut WindowCompositionAttributeData) -> i32;
        let dll: Vec<u16> = "user32.dll".encode_utf16().chain(Some(0)).collect();
        let proc_name = b"SetWindowCompositionAttribute\0";
        unsafe {
            let module = GetModuleHandleW(dll.as_ptr());
            if module.is_null() {
                return false;
            }
            let proc = GetProcAddress(module, proc_name.as_ptr());
            if proc.is_null() {
                return false;
            }
            let f: SwcaFn = std::mem::transmute(proc);
            f(hwnd, &mut data) != 0
        }
    }

    fn abgr(a: u8, r: u8, g: u8, b: u8) -> u32 {
        ((a as u32) << 24) | ((b as u32) << 16) | ((g as u32) << 8) | (r as u32)
    }

    /// Angoli arrotondati + niente bordo quadrato DWM, come Backdrop.cs classico.
    pub fn set_dwm_chrome(hwnd: Hwnd, dark: bool) {
        if hwnd.is_null() {
            return;
        }
        let dark_i = if dark { 1 } else { 0 };
        let round = DWMWCP_ROUND;
        let no_border = DWMWA_COLOR_NONE as i32;
        let _ = dwm_set(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, &dark_i);
        let _ = dwm_set(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &round);
        let _ = dwm_set(hwnd, DWMWA_BORDER_COLOR, &no_border);
    }

    /// Preferenza angoli della finestra: 1 = squadrata, 2 = arrotondata (raggio
    /// configurato da Windows/Windhawk), 3 = raggio piccolo. Il raggio effettivo lo
    /// decide DWM; il CSS del pannello viene allineato allo stesso valore.
    pub fn set_corner_preference(hwnd: Hwnd, pref: i32) {
        if hwnd.is_null() {
            return;
        }
        let value = match pref {
            crate::corners::PREF_DONOTROUND => DWMWCP_DONOTROUND,
            crate::corners::PREF_ROUNDSMALL => DWMWCP_ROUNDSMALL,
            _ => DWMWCP_ROUND,
        };
        let _ = dwm_set(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &value);
    }

    /// Stile senza attivazione e senza cornice: il widget non compare nella barra delle
    /// applicazioni e, non avendo i bit di cornice (`WS_CAPTION`/`WS_THICKFRAME`…),
    /// Windows non disegna il bordo accento attorno quando viene cliccato.
    pub fn set_widget_styles(hwnd: Hwnd) {
        if hwnd.is_null() {
            return;
        }
        unsafe {
            let ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            let st = GetWindowLongPtrW(hwnd, GWL_STYLE);
            SetWindowLongPtrW(hwnd, GWL_STYLE, st & !WS_FRAME_BITS);
        }
    }

    /// Finestra che ospita le icone del desktop (Progman o il WorkerW che contiene
    /// SHELLDLL_DefView), come `MainWindow.DesktopShell()` della classica.
    fn desktop_shell() -> Hwnd {
        let progman: Vec<u16> = "Progman\0".encode_utf16().collect();
        let defview: Vec<u16> = "SHELLDLL_DefView\0".encode_utf16().collect();
        let worker_cls: Vec<u16> = "WorkerW\0".encode_utf16().collect();
        unsafe {
            let progman_hwnd = FindWindowW(progman.as_ptr(), ptr::null());
            if !progman_hwnd.is_null()
                && !FindWindowExW(progman_hwnd, ptr::null_mut(), defview.as_ptr(), ptr::null()).is_null()
            {
                return progman_hwnd;
            }
            let mut worker: Hwnd = ptr::null_mut();
            loop {
                worker = FindWindowExW(ptr::null_mut(), worker, worker_cls.as_ptr(), ptr::null());
                if worker.is_null() {
                    break;
                }
                if !FindWindowExW(worker, ptr::null_mut(), defview.as_ptr(), ptr::null()).is_null() {
                    return worker;
                }
            }
            progman_hwnd
        }
    }

    /// «Tieni sul desktop (Win+D)»: owner = shell del desktop, così Win+D non nasconde
    /// il widget (come `SetDesktopOwner` della classica). Idempotente: tocca l'owner
    /// solo se è cambiato.
    pub fn set_desktop_owner(hwnd: Hwnd, on: bool) {
        if hwnd.is_null() {
            return;
        }
        unsafe {
            let want: Hwnd = if on { desktop_shell() } else { ptr::null_mut() };
            let current = GetWindowLongPtrW(hwnd, GWLP_HWNDPARENT);
            if current != want as isize {
                SetWindowLongPtrW(hwnd, GWLP_HWNDPARENT, want as isize);
            }
        }
    }

    /// Applica il materiale come la versione classica:
    /// - blur: Acrylic legacy con tint derivato da opacità (o blur semplice se quasi trasparente);
    /// - mica/micaalt/acrylic: backdrop DWM;
    /// - none: pannello pieno (nessun materiale).
    /// Ritorna true se il materiale richiesto è stato applicato.
    pub fn apply_material(hwnd: Hwnd, kind: &str, dark: bool, panel_opacity: f64) -> bool {
        if hwnd.is_null() {
            return false;
        }
        set_dwm_chrome(hwnd, dark);
        match kind {
            "blur" => {
                let _ = dwm_set(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, &DWMSBT_NONE);
                let legacy = (0.01 + 0.89 * panel_opacity.clamp(0.0, 1.0)).clamp(0.0, 1.0);
                let tint_alpha = ((legacy * 0.55).clamp(0.0, 1.0) * 255.0).round() as u8;
                let (r, g, b) = if dark { (24u8, 24u8, 24u8) } else { (250u8, 250u8, 250u8) };
                if legacy <= 0.02 {
                    set_accent(hwnd, ACCENT_ENABLE_BLURBEHIND, 2, 0)
                } else {
                    set_accent(hwnd, ACCENT_ENABLE_ACRYLICBLURBEHIND, 2, abgr(tint_alpha, r, g, b))
                }
            }
            "mica" | "micaalt" | "acrylic" => {
                let _ = set_accent(hwnd, ACCENT_DISABLED, 0, 0);
                let kind_type = match kind {
                    "mica" => DWMSBT_MAINWINDOW,
                    "micaalt" => DWMSBT_TABBEDWINDOW,
                    _ => DWMSBT_TRANSIENTWINDOW,
                };
                dwm_set(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, &kind_type)
            }
            _ => {
                let _ = set_accent(hwnd, ACCENT_DISABLED, 0, 0);
                let _ = dwm_set(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, &DWMSBT_NONE);
                true
            }
        }
    }

    #[derive(Clone, Debug)]
    pub struct WorkArea {
        pub device: String,
        pub left: i32,
        pub top: i32,
        pub right: i32,
        pub bottom: i32,
        pub primary: bool,
    }

    impl WorkArea {
        pub fn width(&self) -> i32 {
            (self.right - self.left).max(1)
        }
        pub fn height(&self) -> i32 {
            (self.bottom - self.top).max(1)
        }
    }

    fn info_to_area(info: &MonitorInfoEx) -> WorkArea {
        let end = info
            .sz_device
            .iter()
            .position(|&c| c == 0)
            .unwrap_or(info.sz_device.len());
        let device = String::from_utf16_lossy(&info.sz_device[..end]);
        WorkArea {
            device,
            left: info.rc_work.left,
            top: info.rc_work.top,
            right: info.rc_work.right,
            bottom: info.rc_work.bottom,
            primary: info.dw_flags & MONITORINFOF_PRIMARY != 0,
        }
    }

    fn query(monitor: Hmonitor) -> Option<WorkArea> {
        if monitor.is_null() {
            return None;
        }
        let mut info = MonitorInfoEx {
            cb_size: size_of::<MonitorInfoEx>() as u32,
            rc_monitor: Rect::default(),
            rc_work: Rect::default(),
            dw_flags: 0,
            sz_device: [0u16; 32],
        };
        let ok = unsafe { GetMonitorInfoW(monitor, &mut info) };
        if ok == 0 {
            None
        } else {
            Some(info_to_area(&info))
        }
    }

    unsafe extern "system" fn enum_proc(
        monitor: Hmonitor,
        _hdc: Hdc,
        _clip: *mut Rect,
        lparam: isize,
    ) -> i32 {
        if let Some(area) = query(monitor) {
            let out = &mut *(lparam as *mut Vec<WorkArea>);
            out.push(area);
        }
        1
    }

    pub fn work_areas() -> Vec<WorkArea> {
        let mut out: Vec<WorkArea> = Vec::new();
        unsafe {
            EnumDisplayMonitors(
                ptr::null_mut(),
                ptr::null(),
                enum_proc,
                &mut out as *mut Vec<WorkArea> as isize,
            );
        }
        out
    }

    pub fn primary_area() -> Option<WorkArea> {
        let areas = work_areas();
        areas
            .iter()
            .find(|a| a.primary)
            .cloned()
            .or_else(|| areas.first().cloned())
    }

    /// Area di lavoro del monitor che contiene il punto (o il più vicino).
    pub fn area_for_point(x: i32, y: i32) -> Option<WorkArea> {
        let h = unsafe { MonitorFromPoint(Point { x, y }, MONITOR_DEFAULTTONEAREST) };
        query(h).or_else(primary_area)
    }

    /// Area di lavoro del monitor della finestra (per salvare la posizione relativa).
    pub fn area_for_window(hwnd: Hwnd) -> Option<WorkArea> {
        if hwnd.is_null() {
            return primary_area();
        }
        let h = unsafe { MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) };
        query(h).or_else(primary_area)
    }

    pub fn area_for_device(device: &str) -> Option<WorkArea> {
        let areas = work_areas();
        areas
            .iter()
            .find(|a| a.device.eq_ignore_ascii_case(device))
            .cloned()
            .or_else(|| areas.iter().find(|a| a.primary).cloned())
            .or_else(|| areas.first().cloned())
    }
}

#[cfg(not(windows))]
mod imp {
    use super::*;

    #[derive(Clone, Debug)]
    pub struct WorkArea {
        pub device: String,
        pub left: i32,
        pub top: i32,
        pub right: i32,
        pub bottom: i32,
        pub primary: bool,
    }
    impl WorkArea {
        pub fn width(&self) -> i32 {
            (self.right - self.left).max(1)
        }
        pub fn height(&self) -> i32 {
            (self.bottom - self.top).max(1)
        }
    }
    pub fn set_dwm_chrome(_hwnd: Hwnd, _dark: bool) {}
    pub fn set_corner_preference(_hwnd: Hwnd, _pref: i32) {}
    pub fn set_widget_styles(_hwnd: Hwnd) {}
    pub fn set_desktop_owner(_hwnd: Hwnd, _on: bool) {}
    pub fn apply_material(_hwnd: Hwnd, _kind: &str, _dark: bool, _panel_opacity: f64) -> bool {
        false
    }
    pub fn work_areas() -> Vec<WorkArea> {
        Vec::new()
    }
    pub fn primary_area() -> Option<WorkArea> {
        None
    }
    pub fn area_for_point(_x: i32, _y: i32) -> Option<WorkArea> {
        None
    }
    pub fn area_for_window(_hwnd: Hwnd) -> Option<WorkArea> {
        None
    }
    pub fn area_for_device(_device: &str) -> Option<WorkArea> {
        None
    }
}

pub use imp::WorkArea;
pub use imp::{
    apply_material, area_for_device, area_for_point, area_for_window, primary_area,
    set_corner_preference, set_desktop_owner, set_dwm_chrome, set_widget_styles,
};

/// Risolve una posizione (monitor + offset relativo all'area di lavoro) in coordinate
/// fisiche, con clamp dentro l'area di lavoro. Se `monitor` è vuoto/assente, l'offset
/// viene interpretato come posizione assoluta (compatibilità con config più vecchie).
pub fn resolve_position(
    monitor: Option<&str>,
    offset_x: f64,
    offset_y: f64,
    width_px: i32,
    height_px: i32,
) -> (i32, i32, Option<WorkArea>) {
    let rel = monitor.map(|m| !m.trim().is_empty()).unwrap_or(false);
    let area = if rel {
        area_for_device(monitor.unwrap_or("")).or_else(primary_area)
    } else {
        primary_area()
    };
    if rel {
        if let Some(area) = area {
            let max_x = area.right.saturating_sub(width_px).max(area.left);
            let max_y = area.bottom.saturating_sub(height_px).max(area.top);
            let x = (area.left + offset_x.round() as i32).clamp(area.left, max_x);
            let y = (area.top + offset_y.round() as i32).clamp(area.top, max_y);
            return (x, y, Some(area));
        }
    }
    (
        offset_x.round() as i32,
        offset_y.round() as i32,
        area,
    )
}
