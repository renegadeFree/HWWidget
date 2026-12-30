//! Servizi AI: DeepSeek (saldo ufficiale + uso/costi dalla piattaforma con token di
//! sessione manuale), costi OpenAI/Anthropic del mese UTC e degli ultimi 7 giorni, token
//! dai log locali Codex/Claude. Nessuna raccolta automatica di token, nessun log di
//! segreti o corpi. Gli errori di rete/parsing non lanciano: finiscono in `status`.
//!
//! I nomi JSON restano camelCase e compatibili con la versione C# (`AiModels.cs`).
//! Il budget (rimasto/consumato) resta al frontend: qui solo numeri e stringhe formattate.

#![allow(dead_code)]
#![allow(unused_imports)]

mod cli_tokens;
mod costs;
mod deepseek;
mod http;

use crate::secrets::AiSecrets;
use chrono::{DateTime, NaiveDate, NaiveDateTime, SecondsFormat, Utc};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::BTreeMap;
use std::panic::{catch_unwind, AssertUnwindSafe};

pub use cli_tokens::{LocalCliScanLimits, LocalCliTokenScanner};
pub use costs::{try_parse_cost_page, CostPage};
pub use deepseek::{
    parse_balance, parse_usage, precheck_usage_token, validate_amount_json, validate_cost_json,
    verify_deepseek,
};
pub use http::validate_http_endpoint;

// =====================================================================================
// Contratto pubblico (JSON camelCase, stessi campi della versione C#)
// =====================================================================================

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct DeepSeekModel {
    pub key: String,
    pub name: String,
    pub tokens: f64,
    pub requests: f64,
    pub hit: f64,
    pub miss: f64,
    pub out: f64,
    pub cost: f64,
    pub hit_pct: f64,
    pub miss_pct: f64,
    pub out_pct: f64,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct DeepSeekDay {
    /// Data ISO `YYYY-MM-DD`.
    pub date: String,
    pub tokens: f64,
    pub cost: f64,
    /// Etichetta breve `DD/MM`.
    pub label: String,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct DeepSeekUsage {
    pub balance: String,
    pub currency: String,
    pub spent: String,
    pub balance_value: f64,
    pub available: bool,
    pub today_cost: String,
    pub month_cost: String,
    pub today_value: f64,
    pub month_value: f64,
    pub models: Vec<DeepSeekModel>,
    pub days: Vec<DeepSeekDay>,
    pub status: String,
    /// RFC3339 UTC.
    pub fetched_utc: String,
    pub usage_ok: bool,
    /// I dati d'uso mostrati provengono dall'ultima lettura riuscita: l'ultimo tentativo
    /// è fallito (timeout/rete) e il backend ha conservato i valori precedenti.
    pub usage_stale: bool,
    /// RFC3339 UTC dell'ultima lettura d'uso riuscita (anche quando `usage_stale`).
    pub usage_fetched_utc: String,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct AiSnapshot {
    /// RFC3339 UTC.
    pub fetched_utc: String,
    pub status: String,
    pub deep: DeepSeekUsage,
    pub deepseek_balance: String,
    pub deepseek_value: f64,
    pub deepseek_spent: String,
    pub openai_week: String,
    pub openai_month: String,
    pub openai_week_value: f64,
    pub openai_month_value: f64,
    pub anthropic_week: String,
    pub anthropic_month: String,
    pub anthropic_week_value: f64,
    pub anthropic_month_value: f64,
    pub codex_tokens: String,
    pub claude_tokens: String,
    pub codex_tokens_value: f64,
    pub claude_tokens_value: f64,
    pub codex_week_tokens: f64,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct DeepSeekVerification {
    pub ok: bool,
    pub message: String,
    pub usage: DeepSeekUsage,
}

// =====================================================================================
// API pubblica
// =====================================================================================

/// Carica lo snapshot completo. Non lancia mai: gli errori finiscono in `status`.
/// Le chiamate di rete partono solo per i provider con segreti presenti; la scansione
/// dei log locali Codex/Claude avviene comunque.
pub fn fetch_all(secrets: &AiSecrets) -> AiSnapshot {
    fetch_with_secrets(secrets)
}

/// Come [`fetch_all`], ma usa i segreti passati senza leggerli né salvarli.
/// Nessun thread interno: il chiamante la invoca in background.
pub fn fetch_with_secrets(secrets: &AiSecrets) -> AiSnapshot {
    match catch_unwind(AssertUnwindSafe(|| fetch_core(secrets))) {
        Ok(snapshot) => snapshot,
        Err(_) => failure_snapshot(),
    }
}

// =====================================================================================
// Orchestrazione
// =====================================================================================

fn fetch_core(secrets: &AiSecrets) -> AiSnapshot {
    let now_utc = Utc::now();
    let fetched = rfc3339_utc(now_utc);
    let secrets = secrets.clone().normalize();

    let has_deep = !secrets.deepseek_api_key.is_empty() || !secrets.deepseek_usage_token.is_empty();
    let has_openai = !secrets.openai_admin_key.is_empty();
    let has_anthropic = !secrets.anthropic_admin_key.is_empty();

    let deep = if has_deep {
        safe_deep(&secrets, &fetched)
    } else {
        DeepSeekUsage {
            fetched_utc: fetched.clone(),
            ..Default::default()
        }
    };
    let open_ai = if has_openai {
        Some(safe_cost("OpenAI", || {
            costs::fetch_openai_cost(&secrets.openai_admin_key, now_utc)
        }))
    } else {
        None
    };
    let anthropic = if has_anthropic {
        Some(safe_cost("Anthropic", || {
            costs::fetch_anthropic_cost(&secrets.anthropic_admin_key, now_utc)
        }))
    } else {
        None
    };

    let mut snapshot = AiSnapshot {
        fetched_utc: fetched,
        ..Default::default()
    };
    snapshot.deepseek_balance = deep.balance.clone();
    snapshot.deepseek_value = deep.balance_value;
    snapshot.deepseek_spent = deep.spent.clone();
    snapshot.deep = deep;

    // Ordine Status: DeepSeek, OpenAI, Anthropic (la scansione log non produce problemi).
    let mut parts: Vec<String> = Vec::new();
    if !snapshot.deep.status.is_empty() {
        parts.push(snapshot.deep.status.clone());
    }
    if let Some(outcome) = &open_ai {
        if !outcome.status.is_empty() {
            parts.push(outcome.status.clone());
        }
    }
    if let Some(outcome) = &anthropic {
        if !outcome.status.is_empty() {
            parts.push(outcome.status.clone());
        }
    }
    snapshot.status = parts.join(" · ");

    if let Some(outcome) = open_ai {
        snapshot.openai_week = outcome.week_text;
        snapshot.openai_month = outcome.month_text;
        snapshot.openai_week_value = outcome.week_value;
        snapshot.openai_month_value = outcome.month_value;
    }
    if let Some(outcome) = anthropic {
        snapshot.anthropic_week = outcome.week_text;
        snapshot.anthropic_month = outcome.month_text;
        snapshot.anthropic_week_value = outcome.week_value;
        snapshot.anthropic_month_value = outcome.month_value;
    }

    // Scansione log locali sempre (senza chiavi è l'unica fonte token): nessun thread
    // interno, il chiamante ha già `fetch_all` in background.
    let (codex_total, codex_week, claude_total) = scan_local_tokens();
    if codex_total.is_finite() && codex_total > 0.0 {
        snapshot.codex_tokens_value = codex_total;
        snapshot.codex_tokens = format_tokens(codex_total);
        if codex_week.is_finite() && codex_week > 0.0 {
            snapshot.codex_week_tokens = codex_week;
        }
    }
    if claude_total.is_finite() && claude_total > 0.0 {
        snapshot.claude_tokens_value = claude_total;
        snapshot.claude_tokens = format_tokens(claude_total);
    }

    snapshot
}

fn safe_deep(secrets: &AiSecrets, fetched: &str) -> DeepSeekUsage {
    match catch_unwind(AssertUnwindSafe(|| {
        deepseek::fetch_deepseek(secrets, fetched)
    })) {
        Ok(usage) => usage,
        Err(_) => DeepSeekUsage {
            fetched_utc: fetched.to_string(),
            status: "DeepSeek: errore imprevisto durante la lettura".into(),
            ..Default::default()
        },
    }
}

fn safe_cost(
    provider: &str,
    fetch: impl FnOnce() -> costs::CostFetchOutcome,
) -> costs::CostFetchOutcome {
    match catch_unwind(AssertUnwindSafe(fetch)) {
        Ok(outcome) => outcome,
        Err(_) => {
            let mut outcome = costs::CostFetchOutcome::default();
            outcome.add_problem("errore imprevisto");
            outcome.status = format!("{provider}: errore imprevisto");
            outcome
        }
    }
}

fn scan_local_tokens() -> (f64, f64, f64) {
    match catch_unwind(|| {
        let scanner = LocalCliTokenScanner::new(None, None);
        scanner.scan()
    }) {
        Ok(values) => values,
        Err(_) => (0.0, 0.0, 0.0),
    }
}

fn failure_snapshot() -> AiSnapshot {
    let now = rfc3339_utc(Utc::now());
    AiSnapshot {
        fetched_utc: now.clone(),
        status: "errore imprevisto durante l'aggiornamento".into(),
        deep: DeepSeekUsage {
            fetched_utc: now,
            ..Default::default()
        },
        ..Default::default()
    }
}

// =====================================================================================
// Formattazione (stesse unità di Fx.cs / Formats; cultura it-IT: virgola decimale)
// =====================================================================================

pub(crate) fn rfc3339_utc(dt: DateTime<Utc>) -> String {
    dt.to_rfc3339_opts(SecondsFormat::AutoSi, true)
}

/// Numero con `decimals` cifre decimali e virgola come separatore (cultura it-IT,
/// niente separatore delle migliaia come il formato C# `"0.00"`).
fn fixed(value: f64, decimals: usize) -> String {
    let mut v = if value.is_finite() { value } else { 0.0 };
    if v == 0.0 {
        v = 0.0; // normalizza -0.0
    }
    format!("{:.*}", decimals, v).replace('.', ",")
}

/// Equivalente di `Formats.CurrencyMoney`: CNY `¥`, USD `$`, EUR `€`, altre valute
/// `CODICE ` (o `$` se vuota), importo con due decimali.
pub fn format_currency_money(value: f64, currency: &str) -> String {
    let symbol = match currency {
        "CNY" => "¥".to_string(),
        "USD" => "$".to_string(),
        "EUR" => "€".to_string(),
        _ if !currency.is_empty() => format!("{currency} "),
        _ => "$".to_string(),
    };
    format!("{symbol}{}", fixed(value, 2))
}

/// Equivalente di `Formats.Money`: importo a due decimali seguito da ` $`.
pub fn format_money(value: f64) -> String {
    format!("{} $", fixed(value, 2))
}

/// Equivalente di `Formats.Tokens`: G/M/K con decimali it-IT, altrimenti intero.
pub fn format_tokens(value: f64) -> String {
    let v = if value.is_finite() { value } else { 0.0 };
    if v >= 1e9 {
        format!("{} G", fixed(v / 1e9, 2))
    } else if v >= 1e6 {
        format!("{} M", fixed(v / 1e6, 1))
    } else if v >= 1e3 {
        format!("{} K", fixed(v / 1e3, 1))
    } else {
        fixed(v, 0)
    }
}

// =====================================================================================
// Letture JSON difensive condivise (tipi espliciti, numeri finiti, date UTC)
// =====================================================================================

pub(crate) fn json_str<'a>(obj: &'a Value, name: &str) -> &'a str {
    obj.get(name).and_then(Value::as_str).unwrap_or("")
}

/// Numero JSON o stringa numerica (cultura invariante); rifiuta NaN/Infinity.
pub(crate) fn json_number(value: &Value) -> Option<f64> {
    match value {
        Value::Number(n) => n.as_f64().filter(|v| v.is_finite()),
        Value::String(s) => s.trim().parse::<f64>().ok().filter(|v| v.is_finite()),
        _ => None,
    }
}

pub(crate) fn json_number_field(obj: &Value, name: &str) -> Option<f64> {
    obj.get(name).and_then(json_number)
}

pub(crate) fn json_bool_field(obj: &Value, name: &str) -> Option<bool> {
    match obj.get(name) {
        Some(Value::Bool(b)) => Some(*b),
        _ => None,
    }
}

/// Timestamp Unix in secondi (numero o stringa numerica) -> data UTC.
pub(crate) fn unix_seconds_date(value: &Value) -> Option<NaiveDate> {
    let seconds = json_number(value)?;
    if !(-62_135_596_800.0..=253_402_300_799.0).contains(&seconds) {
        return None;
    }
    let whole = seconds.floor() as i64;
    DateTime::from_timestamp(whole, 0).map(|dt| dt.date_naive())
}

/// Data RFC3339/ISO (con o senza orario) -> data UTC; accetta anche `YYYY-MM-DD`.
pub(crate) fn date_text(value: &Value) -> Option<NaiveDate> {
    let s = value.as_str()?.trim();
    if s.is_empty() {
        return None;
    }
    if let Ok(date) = NaiveDate::parse_from_str(s, "%Y-%m-%d") {
        return Some(date);
    }
    if let Ok(dt) = DateTime::parse_from_rfc3339(s) {
        return Some(dt.with_timezone(&Utc).date_naive());
    }
    for fmt in ["%Y-%m-%dT%H:%M:%S%.f", "%Y-%m-%d %H:%M:%S%.f"] {
        if let Ok(dt) = NaiveDateTime::parse_from_str(s, fmt) {
            return Some(dt.date());
        }
    }
    None
}

/// Somma i bucket giornalieri nel mese UTC (`month_start..=today`) e negli ultimi
/// 7 giorni UTC (`week_start..=today`, oggi incluso). `None` se non ci sono bucket.
pub fn summarize_daily(
    daily: &BTreeMap<NaiveDate, f64>,
    month_start: NaiveDate,
    week_start: NaiveDate,
    today: NaiveDate,
) -> Option<(f64, f64)> {
    if daily.is_empty() {
        return None;
    }
    let mut month = 0.0;
    let mut week = 0.0;
    for (date, value) in daily {
        if *date >= month_start && *date <= today {
            month += *value;
        }
        if *date >= week_start && *date <= today {
            week += *value;
        }
    }
    if !month.is_finite() {
        month = 0.0;
    }
    if !week.is_finite() {
        week = 0.0;
    }
    Some((month, week))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn currency_money_matches_csharp_formats() {
        assert_eq!(format_currency_money(12.34, "USD"), "$12,34");
        assert_eq!(format_currency_money(877.70, "CNY"), "¥877,70");
        assert_eq!(format_currency_money(122.30, "CNY"), "¥122,30");
        assert_eq!(format_currency_money(0.0, "CNY"), "¥0,00");
        assert_eq!(format_currency_money(5.0, "EUR"), "€5,00");
        assert_eq!(format_currency_money(1.5, "JPY"), "JPY 1,50");
        assert_eq!(format_currency_money(1.5, ""), "$1,50");
        assert_eq!(format_currency_money(f64::NAN, "USD"), "$0,00");
    }

    #[test]
    fn money_and_tokens_formatting() {
        assert_eq!(format_money(5.5), "5,50 $");
        assert_eq!(format_money(0.0), "0,00 $");
        assert_eq!(format_money(2.5), "2,50 $");
        assert_eq!(format_tokens(300.0), "300");
        assert_eq!(format_tokens(1500.0), "1,5 K");
        assert_eq!(format_tokens(1_234_567.0), "1,2 M");
        assert_eq!(format_tokens(2_500_000_000.0), "2,50 G");
        assert_eq!(format_tokens(f64::INFINITY), "0");
    }

    #[test]
    fn snapshot_serializes_camel_case_with_out_field() {
        let usage = DeepSeekUsage {
            balance: "¥1,00".into(),
            currency: "CNY".into(),
            balance_value: 1.0,
            available: true,
            fetched_utc: "2026-09-18T12:00:00Z".into(),
            usage_ok: true,
            models: vec![DeepSeekModel {
                key: "deepseek-chat".into(),
                name: "Chat".into(),
                tokens: 100.0,
                out: 7.0,
                hit_pct: 50.0,
                ..Default::default()
            }],
            days: vec![DeepSeekDay {
                date: "2026-09-18".into(),
                tokens: 100.0,
                cost: 0.25,
                label: "18/9".into(),
            }],
            ..Default::default()
        };
        let snapshot = AiSnapshot {
            fetched_utc: "2026-09-18T12:00:00Z".into(),
            deep: usage,
            deepseek_balance: "¥1,00".into(),
            openai_month_value: 1.0,
            codex_week_tokens: 5.0,
            ..Default::default()
        };
        let v = serde_json::to_value(&snapshot).unwrap();
        assert_eq!(v["fetchedUtc"], "2026-09-18T12:00:00Z");
        assert_eq!(v["deep"]["balanceValue"], 1.0);
        assert_eq!(v["deep"]["todayCost"], "");
        assert_eq!(v["deep"]["usageOk"], true);
        assert_eq!(v["deep"]["models"][0]["out"], 7.0);
        assert_eq!(v["deep"]["models"][0]["hitPct"], 50.0);
        assert_eq!(v["deep"]["days"][0]["date"], "2026-09-18");
        assert_eq!(v["deep"]["days"][0]["label"], "18/9");
        assert_eq!(v["deepseekBalance"], "¥1,00");
        assert_eq!(v["openaiMonthValue"], 1.0);
        assert_eq!(v["codexWeekTokens"], 5.0);
        assert!(v.get("openai_month").is_none());
    }

    #[test]
    fn json_helpers_reject_non_finite_and_accept_numeric_strings() {
        assert_eq!(json_number(&Value::String("12.5".into())), Some(12.5));
        assert_eq!(json_number(&Value::String("NaN".into())), None);
        assert_eq!(json_number(&Value::String("inf".into())), None);
        assert_eq!(json_number(&Value::String("abc".into())), None);
        assert_eq!(json_number(&serde_json::json!(3)), Some(3.0));
        assert!(unix_seconds_date(&serde_json::json!(0)).is_some());
        assert_eq!(
            unix_seconds_date(&serde_json::json!(1_788_220_800i64))
                .unwrap()
                .to_string(),
            "2026-09-01"
        );
        assert!(unix_seconds_date(&serde_json::json!("boh")).is_none());
        assert!(date_text(&serde_json::json!("2026-09-18")).is_some());
        assert!(date_text(&serde_json::json!("2026-09-18T00:00:00Z")).is_some());
        assert!(date_text(&serde_json::json!("non-una-data")).is_none());
    }

    #[test]
    fn daily_summary_month_and_week_boundaries() {
        let mut daily = BTreeMap::new();
        daily.insert(NaiveDate::from_ymd_opt(2026, 9, 1).unwrap(), 1.0);
        daily.insert(NaiveDate::from_ymd_opt(2026, 9, 11).unwrap(), 2.0);
        daily.insert(NaiveDate::from_ymd_opt(2026, 9, 12).unwrap(), 0.5);
        daily.insert(NaiveDate::from_ymd_opt(2026, 9, 17).unwrap(), 0.25);
        daily.insert(NaiveDate::from_ymd_opt(2026, 9, 18).unwrap(), 0.75);
        daily.insert(NaiveDate::from_ymd_opt(2026, 9, 19).unwrap(), 100.0);
        daily.insert(NaiveDate::from_ymd_opt(2026, 8, 31).unwrap(), 50.0);
        let today = NaiveDate::from_ymd_opt(2026, 9, 18).unwrap();
        let month_start = NaiveDate::from_ymd_opt(2026, 9, 1).unwrap();
        let week_start = NaiveDate::from_ymd_opt(2026, 9, 12).unwrap();
        let (month, week) = summarize_daily(&daily, month_start, week_start, today).unwrap();
        assert!((month - 4.5).abs() < 1e-9, "mese {month}");
        assert!((week - 1.5).abs() < 1e-9, "settimana {week}");
        assert!(summarize_daily(&BTreeMap::new(), month_start, week_start, today).is_none());
    }
}
