//! Hotkey globale HUD: Ctrl+Alt+H con fallback Ctrl+Shift+H.
//! RegisterHotKey(NULL, ...) consegna WM_HOTKEY alla coda del thread che lo registra;
//! un thread dedicato con message loop evita dipendenze esterne e non tocca il thread UI.

use crate::hud;
use crate::state::AppState;
use std::ffi::c_void;
use std::ptr;
use tauri::AppHandle;

const WM_HOTKEY: u32 = 0x0312;
const MOD_ALT: u32 = 0x0001;
const MOD_CONTROL: u32 = 0x0002;
const MOD_SHIFT: u32 = 0x0004;
const MOD_NOREPEAT: u32 = 0x4000;
const VK_H: u32 = 0x48;
const HOTKEY_ID: i32 = 0x4857;

#[repr(C)]
struct Point {
    x: i32,
    y: i32,
}

#[repr(C)]
struct Msg {
    hwnd: *mut c_void,
    message: u32,
    wparam: usize,
    lparam: isize,
    time: u32,
    pt: Point,
    lprivate: u32,
}

#[link(name = "user32")]
extern "system" {
    fn RegisterHotKey(hwnd: *mut c_void, id: i32, modifiers: u32, vk: u32) -> i32;
    fn UnregisterHotKey(hwnd: *mut c_void, id: i32) -> i32;
    fn GetMessageW(msg: *mut Msg, hwnd: *mut c_void, min: u32, max: u32) -> i32;
    fn TranslateMessage(msg: *const Msg) -> i32;
    fn DispatchMessageW(msg: *const Msg) -> isize;
}

/// Registra la hotkey e avvia il message loop. Non blocca il chiamante.
pub fn spawn(app: AppHandle, state: AppState) {
    std::thread::Builder::new()
        .name("hwwidget-hotkey".into())
        .spawn(move || unsafe {
            let mut modifiers = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
            let mut ok = RegisterHotKey(ptr::null_mut(), HOTKEY_ID, modifiers, VK_H);
            if ok == 0 {
                modifiers = MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT;
                ok = RegisterHotKey(ptr::null_mut(), HOTKEY_ID, modifiers, VK_H);
            }
            if ok == 0 {
                return;
            }
            let mut msg: Msg = std::mem::zeroed();
            while GetMessageW(&mut msg, ptr::null_mut(), 0, 0) > 0 {
                if msg.message == WM_HOTKEY && msg.wparam as i32 == HOTKEY_ID {
                    hud::toggle(&app, &state);
                } else {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
            UnregisterHotKey(ptr::null_mut(), HOTKEY_ID);
        })
        .ok();
}
