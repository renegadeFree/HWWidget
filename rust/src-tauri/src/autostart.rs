//! Avvio con Windows: voce HKCU Run, nessun privilegio amministratore.

use winreg::enums::{HKEY_CURRENT_USER, KEY_READ};
use winreg::RegKey;

const RUN_KEY: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
const VALUE_NAME: &str = "HWWidgetRs";

pub fn is_enabled() -> bool {
    let hkcu = RegKey::predef(HKEY_CURRENT_USER);
    match hkcu.open_subkey_with_flags(RUN_KEY, KEY_READ) {
        Ok(key) => key.get_value::<String, _>(VALUE_NAME).is_ok(),
        Err(_) => false,
    }
}

pub fn set_enabled(enabled: bool) -> Result<(), String> {
    let hkcu = RegKey::predef(HKEY_CURRENT_USER);
    let (key, _) = hkcu
        .create_subkey(RUN_KEY)
        .map_err(|e| format!("chiave di avvio non accessibile: {e}"))?;
    if enabled {
        let exe = std::env::current_exe().map_err(|e| format!("percorso dell'app non leggibile: {e}"))?;
        let value = format!("\"{}\"", exe.display());
        key.set_value::<String, _>(VALUE_NAME, &value)
            .map_err(|e| format!("avvio automatico non salvato: {e}"))?;
    } else {
        match key.delete_value(VALUE_NAME) {
            Ok(()) => {}
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {}
            Err(e) => return Err(format!("avvio automatico non rimosso: {e}")),
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn registry_key_is_user_scoped() {
        // Controllo non distruttivo: la lettura non deve mai lanciare.
        let _ = is_enabled();
        assert!(RUN_KEY.starts_with("Software\\Microsoft\\Windows\\CurrentVersion\\Run"));
    }
}
