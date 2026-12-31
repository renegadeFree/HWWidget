#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod ai;
mod ai_task;
mod autostart;
mod clipboard;
mod commands;
mod corners;
mod hotkey;
mod hud;
mod hud_menu;
mod model;
mod native_win;
mod paths;
mod secrets;
mod selftest;
mod sensors;
mod state;
mod store;
mod submenu;
mod update;
mod windows;

use crate::paths::{help_text, AppPaths, CliOptions, APP_VERSION};
use crate::state::AppState;
use std::time::{Duration, Instant};
use tauri::menu::{Menu, MenuItem, PredefinedMenuItem};
use tauri::tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent};
use tauri::{AppHandle, Emitter, Manager, WindowEvent};

#[cfg(windows)]
fn attach_parent_console() {
    #[link(name = "kernel32")]
    extern "system" {
        fn AttachConsole(process_id: u32) -> i32;
    }
    unsafe {
        AttachConsole(0xFFFF_FFFF);
    }
}

#[cfg(not(windows))]
fn attach_parent_console() {}

fn build_tray(app: &AppHandle) -> tauri::Result<()> {
    let hub = MenuItem::with_id(app, "hub", "Apri Hub di controllo", true, None::<&str>)?;
    let toggle = MenuItem::with_id(app, "toggle", "Mostra / nascondi widget", true, None::<&str>)?;
    let hud_item = MenuItem::with_id(app, "hud", "HUD — clic attraverso", true, None::<&str>)?;
    let separator = PredefinedMenuItem::separator(app)?;
    let quit = MenuItem::with_id(app, "quit", "Esci da HW Widget", true, None::<&str>)?;
    let menu = Menu::with_items(app, &[&hub, &toggle, &hud_item, &separator, &quit])?;
    let icon = tauri::image::Image::from_bytes(include_bytes!("../icons/icon.png"))?;

    TrayIconBuilder::with_id("main")
        .icon(icon)
        .tooltip("HW Widget — monitor di sistema")
        .menu(&menu)
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id().as_ref() {
            "hub" => windows::show_hub(app),
            "toggle" => {
                let state = app.state::<AppState>();
                windows::toggle_widgets_visibility(app, &state);
            }
            "hud" => {
                let state = app.state::<AppState>();
                hud::toggle(app, &state);
            }
            "quit" => app.exit(0),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            let app = tray.app_handle();
            match event {
                TrayIconEvent::Click {
                    button: MouseButton::Left,
                    button_state: MouseButtonState::Up,
                    ..
                } => {
                    let state = app.state::<AppState>();
                    windows::toggle_widgets_visibility(app, &state);
                }
                TrayIconEvent::DoubleClick {
                    button: MouseButton::Left,
                    ..
                } => windows::show_hub(app),
                _ => {}
            }
        })
        .build(app)?;
    Ok(())
}

fn spawn_sensor_thread(app: AppHandle, state: AppState) {
    let _ = std::thread::Builder::new()
        .name("hwwidget-sensors".into())
        .spawn(move || loop {
            let interval = {
                let mut secs = 1.0_f64;
                if let Ok(list) = state.widgets.lock() {
                    for cfg in list.iter().filter(|w| !w.closed) {
                        if cfg.interval_seconds.is_finite() {
                            secs = secs.min(cfg.interval_seconds);
                        }
                    }
                }
                secs.clamp(0.5, 2.0)
            };
            std::thread::sleep(Duration::from_secs_f64(interval));
            let snap = match state.engine.lock() {
                Ok(mut engine) => engine.sample(),
                Err(_) => continue,
            };
            if let Ok(mut slot) = state.snapshot.lock() {
                *slot = snap.clone();
            }
            let _ = app.emit("metrics", &snap);
        });
}

fn persist_widget(app: &AppHandle, state: &AppState, id: &str) {
    let Some(cfg) = state.widget(id) else { return };
    if let Ok(saved) = store::save_widget(&state.paths, &cfg) {
        state.update_widget_in_memory(saved.clone());
        let _ = app.emit("widget-config", &saved);
        if let Ok(list) = state.widgets.lock() {
            let _ = app.emit("widgets-changed", &*list);
        }
    }
}

fn save_throttled(app: &AppHandle, state: &AppState, cfg: &WidgetConfig) {
    let now = Instant::now();
    let due = {
        let Ok(mut map) = state.save_throttle.lock() else {
            return;
        };
        let due = map
            .get(&cfg.id)
            .map(|t| now.duration_since(*t) >= Duration::from_millis(350))
            .unwrap_or(true);
        if due {
            map.insert(cfg.id.clone(), now);
        }
        due
    };
    if due {
        persist_widget(app, state, &cfg.id);
        return;
    }
    // Evento dentro la finestra di throttle (es. resize nativo in più passi): pianifica
    // un salvataggio differito dell'ultimo stato in memoria, così la misura finale
    // scelta dall'utente non va persa.
    let scheduled = state
        .save_pending
        .lock()
        .map(|mut pending| pending.insert(cfg.id.clone()))
        .unwrap_or(false);
    if !scheduled {
        return;
    }
    let app = app.clone();
    let state = state.clone();
    let id = cfg.id.clone();
    let _ = std::thread::Builder::new()
        .name("hwwidget-save".into())
        .spawn(move || {
            std::thread::sleep(Duration::from_millis(380));
            if let Ok(mut pending) = state.save_pending.lock() {
                pending.remove(&id);
            }
            persist_widget(&app, &state, &id);
        });
}

fn handle_window_event(window: &tauri::Window, event: &WindowEvent) {
    let label = window.label().to_string();
    let app = window.app_handle().clone();
    match event {
        WindowEvent::CloseRequested { api, .. } => {
            if label == "hub" {
                api.prevent_close();
                let _ = window.hide();
            } else if let Some(id) = label.strip_prefix("widget-") {
                api.prevent_close();
                let state = app.state::<AppState>();
                let id = id.to_string();
                if let Some(mut cfg) = state.widget(&id) {
                    cfg.closed = true;
                    if let Ok(saved) = store::save_widget(&state.paths, &cfg) {
                        state.update_widget_in_memory(saved.clone());
                        let _ = app.emit("widget-config", &saved);
                        if let Ok(list) = state.widgets.lock() {
                            let _ = app.emit("widgets-changed", &*list);
                        }
                    }
                }
                let _ = window.hide();
                crate::hud_menu::menu_closed(&app, &state, &id);
            }
        }
        WindowEvent::Moved(pos) => {
            if let Some(id) = label.strip_prefix("widget-") {
                let state = app.state::<AppState>();
                if let Some(mut cfg) = state.widget(id) {
                    // Posizione salvata come nella versione classica: monitor + offset
                    // relativo all'area di lavoro, così multi-monitor e DPI restano stabili.
                    let hwnd = window
                        .hwnd()
                        .map(|h| h.0)
                        .unwrap_or(std::ptr::null_mut());
                    let area = crate::native_win::area_for_window(hwnd);
                    let (monitor, off_x, off_y) = match area {
                        Some(a) => (
                            Some(a.device.clone()),
                            (pos.x - a.left) as f64,
                            (pos.y - a.top) as f64,
                        ),
                        None => (None, pos.x as f64, pos.y as f64),
                    };
                    let changed = !cfg.has_position
                        || cfg.monitor != monitor
                        || (cfg.offset_x - off_x).abs() > 0.5
                        || (cfg.offset_y - off_y).abs() > 0.5;
                    if changed {
                        cfg.has_position = true;
                        cfg.monitor = monitor;
                        cfg.offset_x = off_x;
                        cfg.offset_y = off_y;
                        state.update_widget_in_memory(cfg.clone());
                        save_throttled(&app, &state, &cfg);
                    }
                }
            }
        }
        WindowEvent::Resized(size) => {
            if let Some(id) = label.strip_prefix("widget-") {
                let state = app.state::<AppState>();
                let scale = window.scale_factor().unwrap_or(1.0);
                let w = size.width as f64 / scale;
                let h = size.height as f64 / scale;
                if let Some(mut cfg) = state.widget(id) {
                    if (cfg.width - w).abs() > 1.5 || (cfg.height - h).abs() > 1.5 {
                        cfg.width = w;
                        cfg.height = h;
                        state.update_widget_in_memory(cfg.clone());
                        save_throttled(&app, &state, &cfg);
                    }
                }
            }
        }
        _ => {}
    }
}

use crate::model::WidgetConfig;

fn main() {
    update::wait_for_previous_process();
    update::cleanup_old_exe();
    let args: Vec<String> = std::env::args().skip(1).collect();
    let cli_like = args.iter().any(|a| {
        matches!(
            a.as_str(),
            "--version" | "-V" | "--help" | "-h" | "--selftest" | "--import-legacy"
        )
    });
    if cli_like {
        attach_parent_console();
    }
    let cli = match CliOptions::parse(args) {
        Ok(c) => c,
        Err(e) => {
            eprintln!("HW Widget: {e}");
            std::process::exit(2);
        }
    };
    if cli.help {
        print!("{}", help_text());
        return;
    }
    if cli.version {
        println!("HW Widget Rs {APP_VERSION} (Rust + Tauri 2)");
        return;
    }
    if cli.selftest {
        std::process::exit(selftest::run());
    }
    if cli.import_legacy {
        let paths = AppPaths::resolve(cli.data_dir.as_deref());
        match store::import_legacy(&paths, cli.legacy_dir.as_deref(), cli.force) {
            Ok(report) => {
                for m in &report.messages {
                    println!("{m}");
                }
                println!(
                    "Importazione completata: {} widget, {} saltati. Dati in {}",
                    report.imported,
                    report.skipped,
                    paths.data_dir.display()
                );
                std::process::exit(if report.imported > 0 || report.skipped == 0 { 0 } else { 1 });
            }
            Err(e) => {
                eprintln!("Importazione non riuscita: {e}");
                std::process::exit(2);
            }
        }
    }

    let paths = AppPaths::resolve(cli.data_dir.as_deref());
    let show_hub = cli.show_hub;
    let state = AppState::new(paths);
    let state_for_setup = state.clone();

    let result = tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|app, _argv, _cwd| {
            windows::show_hub(app);
        }))
        .setup(move |app| {
            let handle = app.handle().clone();
            app.manage(state_for_setup.clone());
            if let Err(e) = windows::ensure_hub(&handle) {
                eprintln!("HW Widget: {e}");
            }
                windows::show_all_widgets(&handle, &state_for_setup);
                hud_menu::spawn(handle.clone(), state_for_setup.clone());
                corners::spawn_watcher(handle.clone(), state_for_setup.clone());
                build_tray(&handle)?;
            spawn_sensor_thread(handle.clone(), state_for_setup.clone());
            ai_task::spawn_scheduler(handle.clone(), state_for_setup.clone());
            update::spawn_scheduler(handle.clone(), state_for_setup.clone());
            hotkey::spawn(handle.clone(), state_for_setup.clone());
            let any_visible = state_for_setup
                .widgets
                .lock()
                .map(|list| list.iter().any(|w| !w.closed))
                .unwrap_or(false);
            if show_hub || !any_visible {
                windows::show_hub(&handle);
            }
            Ok(())
        })
        .on_window_event(|window, event| handle_window_event(window, event))
        .invoke_handler(tauri::generate_handler![
            commands::bootstrap,
            commands::get_widget,
            commands::get_snapshot,
            commands::get_history,
            commands::get_ai,
            commands::create_widget,
            commands::update_widget,
            commands::close_widget,
            commands::reopen_widget,
            commands::delete_widget,
            commands::bring_widget_front,
            commands::fit_widget,
            commands::resize_widget,
            commands::reset_widget_position,
            commands::check_update,
            commands::install_update,
            commands::open_hub,
            commands::hide_hub,
            commands::minimize_hub,
            commands::quit_app,
            commands::set_preferences,
            commands::save_secrets,
            commands::import_legacy_secrets,
            commands::hud_menu_closed,
            commands::verify_deepseek,
            commands::clear_secrets,
            commands::refresh_ai,
            commands::toggle_hud,
            commands::set_hud,
            commands::open_external,
            commands::copy_text,
            commands::open_data_dir,
            submenu::submenu_open,
            submenu::submenu_state,
            submenu::submenu_fit,
            submenu::submenu_pick,
            submenu::submenu_hover,
            submenu::submenu_focus,
            submenu::submenu_has_focus,
            submenu::submenu_dismiss,
            submenu::submenu_close,
        ])
        .run(tauri::generate_context!());

    if let Err(e) = result {
        eprintln!("HW Widget: errore fatale: {e}");
        std::process::exit(1);
    }
}
