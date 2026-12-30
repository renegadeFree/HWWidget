//! Percorsi dati isolati e parsing degli argomenti CLI.

use std::path::{Path, PathBuf};

pub const APP_NAME: &str = "HW Widget Rs";
pub const APP_VERSION: &str = env!("CARGO_PKG_VERSION");
pub const DATA_DIR_NAME: &str = "HWWidgetRs";

#[derive(Clone, Debug)]
pub struct AppPaths {
    pub data_dir: PathBuf,
    pub widgets_dir: PathBuf,
    pub preferences_file: PathBuf,
    pub secrets_file: PathBuf,
    pub report_dir: PathBuf,
}

impl AppPaths {
    pub fn resolve(data_dir: Option<&Path>) -> Self {
        let data_dir = match data_dir {
            Some(p) => p.to_path_buf(),
            None => default_data_dir(),
        };
        Self::from_data_dir(data_dir)
    }

    pub fn from_data_dir(data_dir: PathBuf) -> Self {
        let widgets_dir = data_dir.join("widgets");
        Self {
            preferences_file: data_dir.join("preferences.json"),
            secrets_file: data_dir.join("secrets.dat"),
            report_dir: data_dir.join("reports"),
            widgets_dir,
            data_dir,
        }
    }

    pub fn widget_file(&self, id: &str) -> PathBuf {
        if id == "main" {
            self.widgets_dir.join("settings.json")
        } else {
            self.widgets_dir.join(format!("settings-{id}.json"))
        }
    }

    pub fn ensure_dirs(&self) -> std::io::Result<()> {
        std::fs::create_dir_all(&self.widgets_dir)?;
        std::fs::create_dir_all(&self.report_dir)?;
        Ok(())
    }
}

pub fn default_data_dir() -> PathBuf {
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        if !local.trim().is_empty() {
            return PathBuf::from(local).join(DATA_DIR_NAME);
        }
    }
    if let Ok(home) = std::env::var("USERPROFILE") {
        if !home.trim().is_empty() {
            return PathBuf::from(home).join("AppData").join("Local").join(DATA_DIR_NAME);
        }
    }
    std::env::temp_dir().join(DATA_DIR_NAME)
}

#[derive(Debug, Default)]
pub struct CliOptions {
    pub show_hub: bool,
    pub version: bool,
    pub help: bool,
    pub selftest: bool,
    pub import_legacy: bool,
    pub legacy_dir: Option<PathBuf>,
    pub force: bool,
    pub data_dir: Option<PathBuf>,
}

impl CliOptions {
    pub fn parse<I: IntoIterator<Item = String>>(args: I) -> Result<Self, String> {
        let mut opts = CliOptions::default();
        let mut it = args.into_iter().peekable();
        while let Some(arg) = it.next() {
            match arg.as_str() {
                "--hub" => opts.show_hub = true,
                "--version" | "-V" => opts.version = true,
                "--help" | "-h" => opts.help = true,
                "--selftest" => opts.selftest = true,
                "--import-legacy" => opts.import_legacy = true,
                "--force" => opts.force = true,
                "--data-dir" => {
                    let value = it
                        .next()
                        .ok_or_else(|| "--data-dir richiede una cartella".to_string())?;
                    if value.trim().is_empty() {
                        return Err("--data-dir richiede una cartella".into());
                    }
                    opts.data_dir = Some(PathBuf::from(value));
                }
                "--legacy-dir" => {
                    let value = it
                        .next()
                        .ok_or_else(|| "--legacy-dir richiede una cartella".to_string())?;
                    if value.trim().is_empty() {
                        return Err("--legacy-dir richiede una cartella".into());
                    }
                    opts.legacy_dir = Some(PathBuf::from(value));
                }
                other => return Err(format!("argomento non riconosciuto: {other}")),
            }
        }
        Ok(opts)
    }
}

pub fn help_text() -> String {
    format!(
        "{APP_NAME} {APP_VERSION} — widget di monitoraggio per Windows 11\n\n\
Uso:\n  HWWidgetRs.exe [--hub] [--data-dir <cartella>]\n  HWWidgetRs.exe --import-legacy [--legacy-dir <cartella>] [--force] [--data-dir <cartella>]\n  HWWidgetRs.exe --version\n  HWWidgetRs.exe --selftest      diagnostica offline, senza rete/chiavi\n\n\
Note:\n  - dati e segreti: %LOCALAPPDATA%\\{DATA_DIR_NAME} (isolati dalla vecchia app)\n  - --import-legacy copia i widget da %APPDATA%\\HWWidget (sbloccati); le chiavi classiche\n    vengono importate una sola volta all'avvio se il nuovo profilo non ha una chiave valida\n  - istanza singola per cartella dati; --hub apre l'Hub nell'istanza attiva\n  - aggiornamenti automatici firmati attivi (Hub → Impostazioni → Aggiornamenti)\n"
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cli_parses_flags_and_rejects_unknown() {
        let o = CliOptions::parse([
            "--hub".to_string(),
            "--data-dir".to_string(),
            "C:/tmp/hw".to_string(),
            "--force".to_string(),
        ])
        .unwrap();
        assert!(o.show_hub && o.force);
        assert_eq!(o.data_dir, Some(PathBuf::from("C:/tmp/hw")));
        assert!(CliOptions::parse(["--boh".to_string()]).is_err());
        assert!(CliOptions::parse(["--data-dir".to_string()]).is_err());
    }

    #[test]
    fn widget_paths_stay_inside_widgets_dir() {
        let p = AppPaths::from_data_dir(PathBuf::from("C:/data"));
        assert!(p.widget_file("main").ends_with("widgets\\settings.json") || p.widget_file("main").ends_with("widgets/settings.json"));
        assert!(p.widget_file("cpu-1").ends_with("settings-cpu-1.json"));
    }
}
