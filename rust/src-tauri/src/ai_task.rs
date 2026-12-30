//! Esecuzione in background delle letture AI: una alla volta (single-flight),
//! notifica l'interfaccia con `ai-updated` e `ai-refreshing`.
//!
//! Robustezza (2.7.0):
//! - un tentativo fallito (timeout/rete/HTTP) non azzera i dati d'uso già letti: si
//!   conserva l'ultima lettura riuscita e la si marca `usageStale` (il widget continua a
//!   mostrare modelli, giorni, oggi/mese con l'avviso «dati non aggiornati»);
//! - dopo un tentativo con problemi il successivo non aspetta l'intero intervallo:
//!   retry con backoff (20 s, 40 s, 80 s… fino all'intervallo configurato).

use crate::ai::AiSnapshot;
use crate::secrets;
use crate::state::AppState;
use chrono::{SecondsFormat, Utc};
use std::sync::atomic::Ordering;
use std::time::{Duration, SystemTime};
use tauri::{AppHandle, Emitter};

/// Se l'ultimo tentativo non ha letto l'uso ma esiste una lettura riuscita precedente,
/// conserva i dati d'uso precedenti (modelli, giorni, oggi/mese) e li marca come non
/// aggiornati (`usage_stale`); saldo e messaggio del tentativo restano quelli nuovi.
/// Senza una lettura precedente (o se il nuovo tentativo è riuscito) lo snapshot è
/// quello nuovo così com'è.
pub(crate) fn merge_stale_usage(previous: &AiSnapshot, fresh: AiSnapshot) -> AiSnapshot {
    if fresh.deep.usage_ok || !previous.deep.usage_ok {
        return fresh;
    }
    // Conserva solo se questo tentativo riguardava davvero il DeepSeek (lettura saldo,
    // problema DeepSeek o errore generale): senza segreti DeepSeek e senza errori (es.
    // profilo con soli altri provider) non si mostra un uso vecchio.
    let attempted = !fresh.deep.status.is_empty()
        || !fresh.deepseek_balance.is_empty()
        || !fresh.status.is_empty();
    if !attempted {
        return fresh;
    }
    let prev = &previous.deep;
    if prev.models.is_empty() && prev.days.is_empty() {
        return fresh;
    }
    let mut out = fresh;
    out.deep.today_cost = prev.today_cost.clone();
    out.deep.month_cost = prev.month_cost.clone();
    out.deep.today_value = prev.today_value;
    out.deep.month_value = prev.month_value;
    out.deep.models = prev.models.clone();
    out.deep.days = prev.days.clone();
    // I dati d'uso ci sono e sono validi (dell'ultima lettura riuscita): la UI li mostra;
    // `usage_stale` + `status` dicono che l'aggiornamento è fallito.
    out.deep.usage_ok = true;
    out.deep.usage_stale = true;
    out.deep.usage_fetched_utc = if prev.usage_fetched_utc.is_empty() {
        prev.fetched_utc.clone()
    } else {
        prev.usage_fetched_utc.clone()
    };
    out
}

/// Attesa prima del prossimo tentativo dopo `streak` tentativi consecutivi con problemi:
/// 20 s, 40 s, 80 s, 160 s, 320 s, 640 s, poi al massimo l'intervallo configurato
/// (minimo 10 s). Con `streak == 0` si aspetta il normale intervallo.
pub(crate) fn retry_delay_secs(streak: u32, interval_secs: u64) -> u64 {
    let interval = interval_secs.max(10);
    if streak == 0 {
        return interval;
    }
    let shift = streak.saturating_sub(1).min(6);
    let base = 20u64.saturating_mul(1u64 << shift);
    base.min(interval).max(10)
}

/// Problema di credenziali/configurazione che un retry rapido non risolve (token scaduto
/// o non valido, API key non valida): conviene aspettare il normale intervallo e
/// lasciare che l'utente corregga il token nell'Hub (che poi forza subito un refresh).
pub(crate) fn is_auth_failure_status(status: &str) -> bool {
    let s = status.to_lowercase();
    [
        "token di utilizzo non valido o scaduto",
        "token di utilizzo troppo corto",
        "token di utilizzo mancante",
        "coincide con la api key",
        "api key deepseek non valida",
        "deve iniziare con «sk-»",
    ]
    .iter()
    .any(|needle| s.contains(needle))
}

fn fetch_and_publish(app: &AppHandle, state: &AppState) {
    let fresh = match secrets::load_secrets(&state.paths) {
        Ok(secret) => crate::ai::fetch_all(&secret),
        Err(e) => crate::ai::AiSnapshot {
            fetched_utc: Utc::now().to_rfc3339_opts(SecondsFormat::Millis, true),
            status: format!("segreti non leggibili: {e}"),
            ..Default::default()
        },
    };
    // Un tentativo è "fallito" se ha prodotto almeno un problema: con segreti DeepSeek
    // presenti ogni errore di uso/saldo finisce in `fresh.status`; senza segreti e senza
    // errori (nessun provider configurato) lo stato è vuoto e non c'è nulla da ritentare.
    let failed = !fresh.status.is_empty();
    let auth_failure = is_auth_failure_status(&fresh.status);
    // Non perdere l'uso già letto se solo l'ultimo tentativo è fallito (es. timeout).
    let snapshot = merge_stale_usage(&state.ai_snapshot(), fresh);
    if !failed {
        state.ai_fail_streak.store(0, Ordering::SeqCst);
    } else if auth_failure {
        // Credenziali da correggere: il retry rapido non aiuterebbe.
        state.ai_fail_streak.store(8, Ordering::SeqCst);
    } else {
        state.ai_fail_streak.fetch_add(1, Ordering::SeqCst);
    }
    if let Ok(mut slot) = state.ai.lock() {
        *slot = snapshot.clone();
    }
    if let Ok(mut slot) = state.last_ai_fetch.lock() {
        *slot = Some(SystemTime::now());
    }
    let _ = app.emit("ai-updated", &snapshot);
    state.ai_refreshing.store(false, Ordering::SeqCst);
    let _ = app.emit("ai-refreshing", false);
}

/// Avvia una lettura se non ce n'è già una in corso.
pub fn refresh(app: &AppHandle, state: &AppState) {
    if state.ai_refreshing.swap(true, Ordering::SeqCst) {
        return;
    }
    let _ = app.emit("ai-refreshing", true);
    if let Ok(mut slot) = state.ai_fetch_started.lock() {
        *slot = Some(std::time::Instant::now());
    }
    let app = app.clone();
    let state = state.clone();
    let _ = std::thread::Builder::new()
        .name("hwwidget-ai".into())
        .spawn(move || fetch_and_publish(&app, &state));
}

/// Lettura iniziale (se ci sono segreti) e periodica secondo `prefs.aiRefreshMinutes`.
/// Dopo un tentativo con problemi riprova prima (backoff), non all'intervallo pieno.
pub fn spawn_scheduler(app: AppHandle, state: AppState) {
    let has_any = secrets::status(&state.paths).1.has_any();
    if has_any {
        refresh(&app, &state);
    }
    let _ = std::thread::Builder::new()
        .name("hwwidget-ai-scheduler".into())
        .spawn(move || loop {
            std::thread::sleep(Duration::from_secs(10));
            let minutes = state.prefs_snapshot().ai_refresh_minutes.max(1) as u64;
            let interval = minutes.saturating_mul(60);
            let streak = state.ai_fail_streak.load(Ordering::SeqCst);
            let delay = retry_delay_secs(streak, interval);
            let due = {
                let last = state.last_ai_fetch.lock().ok().and_then(|v| *v);
                match last {
                    None => secrets::status(&state.paths).1.has_any(),
                    Some(t) => SystemTime::now()
                        .duration_since(t)
                        .map(|d| d.as_secs() >= delay)
                        .unwrap_or(true),
                }
            };
            if due && !state.ai_refreshing.load(Ordering::SeqCst) {
                refresh(&app, &state);
            }
        });
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ai::{DeepSeekDay, DeepSeekModel, DeepSeekUsage};

    fn good_usage() -> AiSnapshot {
        let usage = DeepSeekUsage {
            balance: "$13,87".into(),
            currency: "USD".into(),
            balance_value: 13.87,
            available: true,
            today_cost: "$6,00".into(),
            month_cost: "$17,83".into(),
            today_value: 6.0,
            month_value: 17.83,
            models: vec![DeepSeekModel {
                key: "deepseek-flash".into(),
                name: "deepseek-flash".into(),
                tokens: 100.0,
                ..Default::default()
            }],
            days: vec![DeepSeekDay {
                date: "2026-12-30".into(),
                tokens: 100.0,
                cost: 6.0,
                label: "30/12".into(),
            }],
            status: String::new(),
            fetched_utc: "2026-12-30T21:02:25.000Z".into(),
            usage_ok: true,
            usage_stale: false,
            usage_fetched_utc: "2026-12-30T21:02:25.000Z".into(),
            ..Default::default()
        };
        AiSnapshot {
            fetched_utc: "2026-12-30T21:02:25.000Z".into(),
            status: String::new(),
            deepseek_balance: usage.balance.clone(),
            deepseek_value: usage.balance_value,
            deepseek_spent: usage.spent.clone(),
            deep: usage,
            ..Default::default()
        }
    }

    fn failed_usage_balance_only() -> AiSnapshot {
        let status = "DeepSeek uso: timeout della richiesta (90 s)".to_string();
        let usage = DeepSeekUsage {
            balance: "$13,80".into(),
            currency: "USD".into(),
            balance_value: 13.80,
            available: true,
            status: status.clone(),
            fetched_utc: "2026-12-30T21:12:40.000Z".into(),
            usage_ok: false,
            ..Default::default()
        };
        AiSnapshot {
            fetched_utc: "2026-12-30T21:12:40.000Z".into(),
            status: status.clone(),
            deepseek_balance: usage.balance.clone(),
            deepseek_value: usage.balance_value,
            deep: usage,
            ..Default::default()
        }
    }

    #[test]
    fn failed_usage_keeps_last_good_usage_and_marks_it_stale() {
        let merged = merge_stale_usage(&good_usage(), failed_usage_balance_only());
        // Saldo e messaggio del tentativo sono quelli nuovi.
        assert_eq!(merged.deep.balance, "$13,80");
        assert_eq!(merged.deepseek_balance, "$13,80");
        assert!(merged.status.contains("timeout"), "status: {}", merged.status);
        assert!(merged.deep.status.contains("timeout"));
        // I dati d'uso restano quelli dell'ultima lettura riuscita, marcati come stale.
        assert!(merged.deep.usage_ok);
        assert!(merged.deep.usage_stale);
        assert_eq!(merged.deep.today_cost, "$6,00");
        assert_eq!(merged.deep.month_cost, "$17,83");
        assert_eq!(merged.deep.models.len(), 1);
        assert_eq!(merged.deep.days.len(), 1);
        assert_eq!(merged.deep.usage_fetched_utc, "2026-12-30T21:02:25.000Z");
        // `fetched_utc` dello snapshot è l'ora del tentativo (per l'Hub e i log).
        assert_eq!(merged.fetched_utc, "2026-12-30T21:12:40.000Z");
    }

    #[test]
    fn stale_usage_stays_stale_on_repeated_failures_with_original_time() {
        let first = merge_stale_usage(&good_usage(), failed_usage_balance_only());
        let mut second_fail = failed_usage_balance_only();
        second_fail.fetched_utc = "2026-12-30T21:14:00.000Z".into();
        second_fail.deep.fetched_utc = "2026-12-30T21:14:00.000Z".into();
        second_fail.deep.balance = "$13,75".into();
        second_fail.deepseek_balance = "$13,75".into();
        let second = merge_stale_usage(&first, second_fail);
        assert!(second.deep.usage_ok && second.deep.usage_stale);
        assert_eq!(second.deep.usage_fetched_utc, "2026-12-30T21:02:25.000Z");
        assert_eq!(second.deep.models.len(), 1);
        assert_eq!(second.deep.balance, "$13,75");
    }

    #[test]
    fn fresh_success_replaces_stale_usage() {
        let merged = merge_stale_usage(&good_usage(), failed_usage_balance_only());
        assert!(merged.deep.usage_stale);
        let mut fresh = good_usage();
        fresh.deep.month_cost = "$18,01".into();
        fresh.deep.usage_fetched_utc = "2026-12-30T21:17:00.000Z".into();
        fresh.fetched_utc = "2026-12-30T21:17:00.000Z".into();
        let next = merge_stale_usage(&merged, fresh);
        assert!(next.deep.usage_ok && !next.deep.usage_stale);
        assert_eq!(next.deep.month_cost, "$18,01");
        assert_eq!(next.deep.usage_fetched_utc, "2026-12-30T21:17:00.000Z");
        assert_eq!(next.status, "");
    }

    #[test]
    fn failure_without_previous_usage_stays_without_usage() {
        let empty = AiSnapshot::default();
        let merged = merge_stale_usage(&empty, failed_usage_balance_only());
        assert!(!merged.deep.usage_ok);
        assert!(!merged.deep.usage_stale);
        assert!(merged.deep.models.is_empty());
        assert!(merged.deep.days.is_empty());
        assert_eq!(merged.deep.balance, "$13,80");
    }

    #[test]
    fn no_deepseek_secrets_and_no_error_does_not_retain_old_usage() {
        // Tentativo senza segreti DeepSeek e senza problemi (es. profilo con altri
        // provider): lo stato è vuoto e non si deve mostrare l'uso vecchio.
        let fresh = AiSnapshot {
            fetched_utc: "2026-12-30T21:20:34.000Z".into(),
            ..Default::default()
        };
        let merged = merge_stale_usage(&good_usage(), fresh);
        assert!(!merged.deep.usage_ok);
        assert!(!merged.deep.usage_stale);
        assert!(merged.deep.models.is_empty());
        assert!(merged.deep.days.is_empty());
    }

    #[test]
    fn retry_delay_backs_off_and_caps_at_interval() {
        // Intervallo normale 5 min: dopo i problemi si riprova prima (20, 40, 80, 160 s)
        // e al massimo dopo l'intervallo configurato.
        assert_eq!(retry_delay_secs(0, 300), 300);
        assert_eq!(retry_delay_secs(1, 300), 20);
        assert_eq!(retry_delay_secs(2, 300), 40);
        assert_eq!(retry_delay_secs(3, 300), 80);
        assert_eq!(retry_delay_secs(4, 300), 160);
        assert_eq!(retry_delay_secs(5, 300), 300);
        assert_eq!(retry_delay_secs(99, 300), 300);
        // Intervallo 1 min: il backoff non supera mai l'intervallo.
        assert_eq!(retry_delay_secs(1, 60), 20);
        assert_eq!(retry_delay_secs(2, 60), 40);
        assert_eq!(retry_delay_secs(3, 60), 60);
        // Intervallo 15 min: il backoff cresce fino a 640 s e poi aspetta l'intervallo.
        assert_eq!(retry_delay_secs(6, 900), 640);
        assert_eq!(retry_delay_secs(7, 900), 900);
        // Minimo di sicurezza.
        assert_eq!(retry_delay_secs(0, 1), 10);
        assert_eq!(retry_delay_secs(1, 1), 10);
    }

    #[test]
    fn auth_failures_do_not_trigger_fast_retry() {
        assert!(is_auth_failure_status(
            "DeepSeek uso: token di utilizzo non valido o scaduto: riprendilo da platform.deepseek.com."
        ));
        assert!(is_auth_failure_status(
            "DeepSeek uso: la API key DeepSeek non valida"
        ));
        assert!(!is_auth_failure_status(
            "DeepSeek uso: timeout della richiesta (90 s)"
        ));
        assert!(!is_auth_failure_status("DeepSeek uso: HTTP 502"));
        assert!(!is_auth_failure_status(
            "DeepSeek uso: troppe richieste (HTTP 429)"
        ));
        // Con streak 8 il backoff è già all'intervallo configurato (nessun retry rapido).
        assert_eq!(retry_delay_secs(8, 300), 300);
        assert_eq!(retry_delay_secs(8, 60), 60);
        assert_eq!(retry_delay_secs(8, 900), 900);
    }
}
