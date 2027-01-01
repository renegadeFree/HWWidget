//! DeepSeek: saldo dall'API ufficiale (API key) e uso/costi del mese dalle API della
//! piattaforma (token di sessione inserito a mano). Endpoint fissi HTTPS, nessun redirect,
//! risposte limitate a 4 MB, nessun corpo/segreti in messaggi o log.
//! Fail-closed: l'uso è valido solo se entrambe le risposte hanno HTTP 2xx, JSON valido con
//! `code` numerico == 0 e `data.biz_data` con dati non vuoti nella struttura attesa.

use super::http;
use super::{
    format_currency_money, json_bool_field, json_number, json_number_field, json_str, rfc3339_utc,
    DeepSeekDay, DeepSeekModel, DeepSeekUsage, DeepSeekVerification,
};
use crate::secrets::{normalize_secret, normalize_token, AiSecrets};
use chrono::{DateTime, Datelike, Days, Local, NaiveDate, Utc};
use serde_json::Value;
use std::collections::BTreeMap;

pub const BALANCE_HOST: &str = "api.deepseek.com";
pub const PLATFORM_HOST: &str = "platform.deepseek.com";
pub const BALANCE_ENDPOINT: &str = "https://api.deepseek.com/user/balance";
pub const AMOUNT_ENDPOINT: &str = "https://platform.deepseek.com/api/v0/usage/amount";
pub const COST_ENDPOINT: &str = "https://platform.deepseek.com/api/v0/usage/cost";
pub const PLATFORM_APP_VERSION: &str = "1.0.0";
pub const MIN_USAGE_TOKEN_LENGTH: usize = 40;
pub const TYPICAL_USAGE_TOKEN_LENGTH: usize = 80;
/// Giorni mostrati nel grafico «Consumo»: ultimi 7 giorni locali, oggi incluso. La
/// finestra può attraversare il mese/anno precedente (es. il 1° gennaio: 26/12–1/1).
const USAGE_WINDOW_DAYS: i64 = 7;

pub const INVALID_USAGE_TOKEN_MESSAGE: &str =
    "token di utilizzo non valido o scaduto: riprendilo da platform.deepseek.com.";
pub const USAGE_TOKEN_EQUALS_API_KEY_MESSAGE: &str =
    "il token di utilizzo coincide con la API key: serve il token di sessione di platform.deepseek.com, non la API key.";

const BALANCE_UNAUTHORIZED_MESSAGE: &str = "API key DeepSeek non valida o non autorizzata";
/// Messaggio specifico quando il valore salvato non ha nemmeno il formato di una API key
/// (es. un UUID copiato per errore): evita il generico «non autorizzata».
const BALANCE_KEY_FORMAT_MESSAGE: &str =
    "API key DeepSeek non valida: deve iniziare con «sk-» (creala in platform.deepseek.com → API keys). Il valore salvato non sembra una API key";
const AMOUNT_LABEL: &str = "di uso";
const COST_LABEL: &str = "dei costi";

pub fn normalize_currency(currency: &str) -> String {
    let c = currency.trim();
    let count = c.chars().count();
    if count == 3 && c.chars().all(|ch| ch.is_alphabetic()) {
        c.to_uppercase()
    } else {
        c.to_string()
    }
}

pub fn short_name(model: &str) -> String {
    match model.trim() {
        "deepseek-chat" => "Chat".into(),
        "deepseek-reasoner" => "Reasoner".into(),
        "deepseek-v4-flash" => "V4 Flash".into(),
        "deepseek-v4-pro" => "V4 Pro".into(),
        other => other.to_string(),
    }
}

// =====================================================================================
// Saldo
// =====================================================================================

/// Valida il saldo ufficiale e riempie Balance/BalanceValue/Spent/Currency/Available.
/// In caso di errore non modifica `usage` e restituisce un messaggio utente senza corpo.
pub fn parse_balance(json: &str, usage: &mut DeepSeekUsage) -> Result<(), String> {
    const GENERIC: &str = "saldo non leggibile";
    let root: Value = serde_json::from_str(json).map_err(|_| GENERIC.to_string())?;
    if !root.is_object() {
        return Err(GENERIC.into());
    }
    let infos = root
        .get("balance_infos")
        .and_then(Value::as_array)
        .ok_or_else(|| GENERIC.to_string())?;
    let first = infos.first().ok_or_else(|| GENERIC.to_string())?;
    if !first.is_object() {
        return Err(GENERIC.into());
    }
    let total = json_number_field(first, "total_balance").ok_or_else(|| GENERIC.to_string())?;
    let currency = normalize_currency(json_str(first, "currency"));
    if currency.is_empty() {
        return Err("saldo non leggibile (valuta mancante)".into());
    }
    let topped = json_number_field(first, "topped_up_balance");
    let available = json_bool_field(&root, "is_available")
        .or_else(|| json_bool_field(first, "is_available"))
        .unwrap_or(false);

    usage.balance_value = total;
    usage.currency = currency.clone();
    usage.available = available;
    usage.balance = format_currency_money(total, &currency);
    usage.spent = match topped {
        Some(topped) => format_currency_money((topped - total).max(0.0), &currency),
        None => String::new(),
    };
    Ok(())
}

// =====================================================================================
// Parser fail-closed amount + cost
// =====================================================================================

/// Valida e applica amount+cost a `usage`; `Ok(())` solo se tutto è valido.
/// In caso di errore `usage` resta senza modelli/giorni/costi (fail-closed).
pub fn parse_usage(
    amount_json: &str,
    cost_json: &str,
    usage: &mut DeepSeekUsage,
    local_today: NaiveDate,
) -> Result<(), String> {
    parse_usage_full(amount_json, cost_json, None, None, usage, local_today)
}

/// Come `parse_usage`, con i giorni (best-effort) del mese precedente per completare la
/// finestra di 7 giorni quando attraversa il confine di mese/anno. I dati del mese
/// precedente servono solo al grafico: non entrano in modelli, «Oggi», «Mese» né saldo.
fn parse_usage_full(
    amount_json: &str,
    cost_json: &str,
    previous_amount_json: Option<&str>,
    previous_cost_json: Option<&str>,
    usage: &mut DeepSeekUsage,
    local_today: NaiveDate,
) -> Result<(), String> {
    usage.usage_ok = false;
    if let Err(error) = validate_amount_json(amount_json) {
        clear_usage_data(usage);
        return Err(error);
    }
    let preferred = normalize_currency(&usage.currency);
    if let Err(error) = validate_cost_json(cost_json, &preferred) {
        clear_usage_data(usage);
        return Err(error);
    }
    let previous_days = parse_previous_days(previous_amount_json, previous_cost_json, &preferred);
    if let Err(error) = build_usage(
        amount_json,
        cost_json,
        &previous_days,
        usage,
        &preferred,
        local_today,
    ) {
        clear_usage_data(usage);
        return Err(error);
    }
    Ok(())
}

pub fn validate_amount_json(json: &str) -> Result<(), String> {
    let root = parse_json(json, AMOUNT_LABEL)?;
    let biz = open_envelope(&root, AMOUNT_LABEL, false)?;
    validate_amount_block(biz)
}

/// Valida la risposta costi; in caso di successo restituisce la valuta del blocco scelto.
pub fn validate_cost_json(json: &str, preferred_currency: &str) -> Result<String, String> {
    let root = parse_json(json, COST_LABEL)?;
    let biz = open_envelope(&root, COST_LABEL, true)?;
    let (block, block_currency) = pick_cost_block(biz, preferred_currency)
        .ok_or_else(|| invalid(COST_LABEL, "blocco valuta non valido"))?;
    validate_cost_block(block)?;
    Ok(block_currency)
}

fn clear_usage_data(usage: &mut DeepSeekUsage) {
    usage.usage_ok = false;
    usage.models.clear();
    usage.days.clear();
    usage.today_cost.clear();
    usage.month_cost.clear();
    usage.today_value = 0.0;
    usage.month_value = 0.0;
}

fn invalid(article: &str, detail: &str) -> String {
    format!("risposta {article} non valida ({detail})")
}

fn parse_json(json: &str, article: &str) -> Result<Value, String> {
    if json.is_empty() {
        return Err(invalid(article, "risposta vuota"));
    }
    serde_json::from_str::<Value>(json).map_err(|_| invalid(article, "JSON non valido"))
}

/// Verifica l'envelope `{code: 0, data: {biz_data: ...}}` e restituisce `biz_data`.
fn open_envelope<'a>(root: &'a Value, article: &str, cost: bool) -> Result<&'a Value, String> {
    let obj = root
        .as_object()
        .ok_or_else(|| invalid(article, "radice non valida"))?;
    let code_el = obj
        .get("code")
        .ok_or_else(|| invalid(article, "codice di esito mancante"))?;
    let code = code_el
        .as_f64()
        .filter(|c| c.is_finite())
        .ok_or_else(|| invalid(article, "codice di esito non numerico"))?;
    if code != 0.0 {
        let mut msg = json_str(root, "msg").to_string();
        if msg.is_empty() {
            if let Some(err) = obj.get("error") {
                msg = json_str(err, "message").to_string();
            }
        }
        return Err(if looks_like_auth_failure(&msg) {
            INVALID_USAGE_TOKEN_MESSAGE.to_string()
        } else {
            format!(
                "errore della piattaforma DeepSeek (codice {})",
                format_code(code)
            )
        });
    }
    let data = obj
        .get("data")
        .and_then(Value::as_object)
        .ok_or_else(|| invalid(article, "dati mancanti"))?;
    let biz = data
        .get("biz_data")
        .ok_or_else(|| invalid(article, "biz_data mancante"))?;
    if cost {
        if !biz.as_array().map(|a| !a.is_empty()).unwrap_or(false) {
            return Err(invalid(article, "biz_data mancante o vuoto"));
        }
    } else if !biz.is_object() {
        return Err(invalid(article, "biz_data non valido"));
    }
    Ok(biz)
}

fn validate_amount_block(biz: &Value) -> Result<(), String> {
    let has_total = biz.get("total");
    let has_days = biz.get("days");
    if has_total.is_none() && has_days.is_none() {
        return Err(invalid(AMOUNT_LABEL, "dati di utilizzo mancanti"));
    }
    if let Some(total) = has_total {
        if !total.is_array() {
            return Err(invalid(AMOUNT_LABEL, "total non valido"));
        }
    }
    if let Some(days) = has_days {
        if !days.is_array() {
            return Err(invalid(AMOUNT_LABEL, "days non valido"));
        }
    }
    let mut any_usage = false;
    if let Some(Value::Array(entries)) = has_total {
        for m in entries {
            let entry = read_model_entry(m, false)
                .ok_or_else(|| invalid(AMOUNT_LABEL, "voce di modello non valida"))?;
            any_usage |= entry.any_usage;
        }
    }
    if let Some(Value::Array(entries)) = has_days {
        for d in entries {
            let day = read_day(d, false)
                .ok_or_else(|| invalid(AMOUNT_LABEL, "giorno di utilizzo non valido"))?;
            any_usage |= day.any_usage;
        }
    }
    if !any_usage {
        return Err(invalid(AMOUNT_LABEL, "dati di utilizzo vuoti"));
    }
    Ok(())
}

fn validate_cost_block(block: &Value) -> Result<(), String> {
    if !block.is_object() {
        return Err(invalid(COST_LABEL, "blocco valuta non valido"));
    }
    let has_total = block.get("total");
    let has_days = block.get("days");
    if has_total.is_none() && has_days.is_none() {
        return Err(invalid(COST_LABEL, "dati di costo mancanti"));
    }
    if let Some(total) = has_total {
        if !total.is_array() {
            return Err(invalid(COST_LABEL, "total non valido"));
        }
    }
    if let Some(days) = has_days {
        if !days.is_array() {
            return Err(invalid(COST_LABEL, "days non valido"));
        }
    }
    let mut any_cost = false;
    if let Some(Value::Array(entries)) = has_total {
        for m in entries {
            let entry = read_model_entry(m, true)
                .ok_or_else(|| invalid(COST_LABEL, "voce di modello non valida"))?;
            any_cost |= entry.any_cost;
        }
    }
    if let Some(Value::Array(entries)) = has_days {
        for d in entries {
            let day = read_day(d, true)
                .ok_or_else(|| invalid(COST_LABEL, "giorno di costo non valido"))?;
            any_cost |= day.any_cost;
        }
    }
    if !any_cost {
        return Err(invalid(COST_LABEL, "dati di costo vuoti"));
    }
    Ok(())
}

fn pick_cost_block<'a>(biz: &'a Value, preferred_currency: &str) -> Option<(&'a Value, String)> {
    let array = biz.as_array()?;
    if array.is_empty() {
        return None;
    }
    let preferred = normalize_currency(preferred_currency);
    let mut pick = array.first()?;
    if !preferred.is_empty() {
        for el in array {
            if el.is_object()
                && normalize_currency(json_str(el, "currency")).eq_ignore_ascii_case(&preferred)
            {
                pick = el;
                break;
            }
        }
    }
    if !pick.is_object() {
        return None;
    }
    let block_currency = normalize_currency(json_str(pick, "currency"));
    Some((pick, block_currency))
}

fn read_model_entry(m: &Value, source_is_cost: bool) -> Option<ModelEntry> {
    let obj = m.as_object()?;
    let model = obj.get("model")?.as_str()?.trim();
    if model.is_empty() {
        return None;
    }
    let usage = obj.get("usage")?.as_array()?;
    let mut e = ModelEntry {
        model: model.to_string(),
        ..Default::default()
    };
    for u in usage {
        let uo = u.as_object()?;
        let kind = uo.get("type")?.as_str()?;
        let amount = json_number(uo.get("amount")?)?;
        if !amount.is_finite() || amount < 0.0 {
            return None;
        }
        let mut recognized = true;
        match kind {
            "REQUEST" => e.requests += amount,
            "PROMPT_CACHE_HIT_TOKEN" => e.hit += amount,
            "PROMPT_CACHE_MISS_TOKEN" => e.miss += amount,
            "RESPONSE_TOKEN" => e.out += amount,
            // tipo noto, ma Tokens = hit + miss + out (niente doppi conteggi)
            "PROMPT_TOKEN" => {}
            _ => recognized = false,
        }
        if source_is_cost {
            // Nel blocco costi i valori sono importi: REQUEST è un conteggio, non un costo.
            if kind != "REQUEST" {
                e.cost += amount;
                e.any_cost = true;
            }
        } else if recognized {
            e.any_usage = true;
        }
    }
    let tokens = e.hit + e.miss + e.out;
    if !e.hit.is_finite()
        || !e.miss.is_finite()
        || !e.out.is_finite()
        || !e.requests.is_finite()
        || !e.cost.is_finite()
        || !tokens.is_finite()
    {
        return None;
    }
    e.tokens = tokens;
    Some(e)
}

fn read_day(d: &Value, source_is_cost: bool) -> Option<DayEntry> {
    let obj = d.as_object()?;
    let date = try_ds_date(obj.get("date")?)?;
    let data = obj.get("data")?.as_array()?;
    let mut day = DayEntry {
        date,
        ..Default::default()
    };
    for m in data {
        let e = read_model_entry(m, source_is_cost)?;
        day.any_usage |= e.any_usage;
        day.any_cost |= e.any_cost;
        day.models.push(e);
    }
    Some(day)
}

fn try_ds_date(value: &Value) -> Option<NaiveDate> {
    let s = value.as_str()?.trim();
    if s.is_empty() {
        return None;
    }
    if let Ok(date) = NaiveDate::parse_from_str(s, "%Y-%m-%d") {
        return Some(date);
    }
    for fmt in ["%Y/%m/%d", "%m/%d/%Y"] {
        if let Ok(date) = NaiveDate::parse_from_str(s, fmt) {
            return Some(date);
        }
    }
    None
}

// ------------------------------------------------------------------ costruzione

/// Inizio della finestra «ultimi 7 giorni» (oggi incluso).
fn usage_window_start(today: NaiveDate) -> NaiveDate {
    today
        .checked_sub_days(Days::new((USAGE_WINDOW_DAYS - 1) as u64))
        .unwrap_or(today)
}

/// Giorni (token e costo) del mese precedente, per la sola finestra del grafico «Consumo».
/// Best-effort: JSON mancanti/non validi o risposte parziali vengono ignorati; i giorni del
/// mese corrente restano validi. Il blocco costi viene scelto con la valuta preferita
/// (quella del saldo), come per il mese corrente.
fn parse_previous_days(
    amount_json: Option<&str>,
    cost_json: Option<&str>,
    preferred_currency: &str,
) -> BTreeMap<NaiveDate, DayAccum> {
    let mut out: BTreeMap<NaiveDate, DayAccum> = BTreeMap::new();
    if let Some(json) = amount_json {
        if let Ok(root) = parse_json(json, AMOUNT_LABEL) {
            if let Ok(biz) = open_envelope(&root, AMOUNT_LABEL, false) {
                if let Some(Value::Array(days)) = biz.get("days") {
                    for d in days {
                        if let Some(day) = read_day(d, false) {
                            let tokens: f64 = day.models.iter().map(|e| e.tokens).sum();
                            if tokens.is_finite() && tokens >= 0.0 {
                                out.entry(day.date).or_default().tokens += tokens;
                            }
                        }
                    }
                }
            }
        }
    }
    if let Some(json) = cost_json {
        if let Ok(root) = parse_json(json, COST_LABEL) {
            if let Ok(biz) = open_envelope(&root, COST_LABEL, true) {
                if let Some((block, _)) = pick_cost_block(biz, preferred_currency) {
                    if let Some(Value::Array(days)) = block.get("days") {
                        for d in days {
                            if let Some(day) = read_day(d, true) {
                                let cost: f64 = day.models.iter().map(|e| e.cost).sum();
                                if cost.is_finite() && cost >= 0.0 {
                                    out.entry(day.date).or_default().cost += cost;
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    out
}

fn build_usage(
    amount_json: &str,
    cost_json: &str,
    previous_days: &BTreeMap<NaiveDate, DayAccum>,
    usage: &mut DeepSeekUsage,
    preferred: &str,
    local_today: NaiveDate,
) -> Result<(), String> {
    let amount_root = parse_json(amount_json, AMOUNT_LABEL)?;
    let a_biz = open_envelope(&amount_root, AMOUNT_LABEL, false)?;
    let cost_root = parse_json(cost_json, COST_LABEL)?;
    let c_biz_root = open_envelope(&cost_root, COST_LABEL, true)?;
    let (cost_block, cost_block_currency) = pick_cost_block(c_biz_root, preferred)
        .ok_or_else(|| invalid(COST_LABEL, "blocco valuta non valido"))?;
    let currency = if !preferred.is_empty() {
        preferred.to_string()
    } else {
        cost_block_currency
    };

    let mut model_totals: BTreeMap<String, ModelEntry> = BTreeMap::new();
    let mut model_from_days: BTreeMap<String, ModelEntry> = BTreeMap::new();
    let mut day_totals: BTreeMap<NaiveDate, DayAccum> = BTreeMap::new();
    let mut cost_by_model: BTreeMap<String, f64> = BTreeMap::new();
    let mut cost_by_model_from_days: BTreeMap<String, f64> = BTreeMap::new();

    // --- amount: total
    if let Some(Value::Array(total)) = a_biz.get("total") {
        for m in total {
            if let Some(e) = read_model_entry(m, false) {
                add_model(&mut model_totals, &e);
            }
        }
    }

    // --- amount: giorni (token per giorno + fallback modelli se total è vuoto)
    if let Some(Value::Array(days)) = a_biz.get("days") {
        for d in days {
            let day = read_day(d, false)
                .ok_or_else(|| invalid(AMOUNT_LABEL, "giorno di utilizzo non valido"))?;
            let acc = day_totals.entry(day.date).or_default();
            for e in &day.models {
                acc.tokens += e.tokens;
                add_model(&mut model_from_days, e);
            }
        }
    }
    if !model_totals.values().any(|e| e.any_usage) && !model_from_days.is_empty() {
        model_totals = model_from_days;
    }

    // --- cost: total per modello (autorevole per MonthValue)
    if let Some(Value::Array(total)) = cost_block.get("total") {
        for m in total {
            let e = read_model_entry(m, true)
                .ok_or_else(|| invalid(COST_LABEL, "voce di modello non valida"))?;
            *cost_by_model.entry(e.model.clone()).or_insert(0.0) += e.cost;
        }
    }

    // --- cost: giorni (costo per giorno; fallback modelli costo se total è vuoto)
    if let Some(Value::Array(days)) = cost_block.get("days") {
        for d in days {
            let day = read_day(d, true)
                .ok_or_else(|| invalid(COST_LABEL, "giorno di costo non valido"))?;
            let acc = day_totals.entry(day.date).or_default();
            for e in &day.models {
                acc.cost += e.cost;
                *cost_by_model_from_days
                    .entry(e.model.clone())
                    .or_insert(0.0) += e.cost;
            }
        }
    }
    if cost_by_model.is_empty() && !cost_by_model_from_days.is_empty() {
        cost_by_model = cost_by_model_from_days;
    }

    // --- modelli ordinati per token decrescenti, poi chiave crescente (Ordinal)
    let mut models: Vec<DeepSeekModel> = Vec::with_capacity(model_totals.len());
    for (key, e) in &model_totals {
        let tokens = e.hit + e.miss + e.out;
        let (hit_pct, miss_pct, out_pct) = if tokens > 0.0 {
            (
                e.hit / tokens * 100.0,
                e.miss / tokens * 100.0,
                e.out / tokens * 100.0,
            )
        } else {
            (0.0, 0.0, 0.0)
        };
        models.push(DeepSeekModel {
            key: key.clone(),
            name: short_name(key),
            tokens,
            requests: e.requests,
            hit: e.hit,
            miss: e.miss,
            out: e.out,
            cost: cost_by_model.get(key).copied().unwrap_or(0.0),
            hit_pct,
            miss_pct,
            out_pct,
        });
    }
    models.sort_by(|a, b| {
        b.tokens
            .partial_cmp(&a.tokens)
            .unwrap_or(std::cmp::Ordering::Equal)
            .then_with(|| a.key.cmp(&b.key))
    });

    // --- giorni del grafico «Consumo»: ultimi 7 giorni locali, oggi incluso.
    // L'API restituisce tutti i giorni del mese, inclusi quelli futuri a zero: filtro a
    // `<= local_today` (altrimenti il 1° del mese il grafico mostrerebbe solo giorni
    // futuri a zero) e, se la finestra attraversa il mese/anno precedente, aggiungo i
    // giorni del mese precedente. Deduplicati, in ordine crescente.
    let window_start = usage_window_start(local_today);
    let mut chart_days: BTreeMap<NaiveDate, DayAccum> = BTreeMap::new();
    for (&date, acc) in &day_totals {
        if date >= window_start && date <= local_today {
            chart_days.insert(
                date,
                DayAccum {
                    tokens: acc.tokens,
                    cost: acc.cost,
                },
            );
        }
    }
    for (&date, acc) in previous_days {
        if date >= window_start && date <= local_today {
            chart_days.entry(date).or_insert(DayAccum {
                tokens: acc.tokens,
                cost: acc.cost,
            });
        }
    }
    let mut days: Vec<DeepSeekDay> = Vec::with_capacity(chart_days.len());
    for (date, acc) in &chart_days {
        days.push(DeepSeekDay {
            date: date.format("%Y-%m-%d").to_string(),
            tokens: acc.tokens,
            cost: acc.cost,
            label: format!("{}/{}", date.day(), date.month()),
        });
    }

    let mut month_value: f64 = models.iter().map(|m| m.cost).sum();
    if !month_value.is_finite() {
        month_value = 0.0;
    }
    let today_cost = day_totals.get(&local_today).map(|acc| acc.cost);

    // Assegna solo a costruzione completata (fail-closed).
    usage.models = models;
    usage.days = days;
    usage.currency = currency.clone();
    usage.month_value = month_value;
    usage.month_cost = format_currency_money(month_value, &currency);
    match today_cost {
        Some(cost) => {
            usage.today_value = cost;
            usage.today_cost = format_currency_money(cost, &currency);
        }
        None => {
            usage.today_value = 0.0;
            usage.today_cost.clear();
        }
    }
    usage.usage_ok = true;
    Ok(())
}

fn add_model(dest: &mut BTreeMap<String, ModelEntry>, e: &ModelEntry) {
    let cur = dest.entry(e.model.clone()).or_insert_with(|| ModelEntry {
        model: e.model.clone(),
        ..Default::default()
    });
    cur.tokens += e.tokens;
    cur.requests += e.requests;
    cur.hit += e.hit;
    cur.miss += e.miss;
    cur.out += e.out;
    cur.cost += e.cost;
    cur.any_usage |= e.any_usage;
    cur.any_cost |= e.any_cost;
}

// ------------------------------------------------------------------ utilità

fn format_code(code: f64) -> String {
    if code >= i64::MIN as f64 && code <= i64::MAX as f64 && code == code.trunc() {
        return format!("{}", code as i64);
    }
    let s = format!("{code:.3}");
    let trimmed = s.trim_end_matches('0').trim_end_matches('.');
    if trimmed.is_empty() || trimmed == "-" {
        "0".into()
    } else {
        trimmed.to_string()
    }
}

fn looks_like_auth_failure(msg: &str) -> bool {
    if msg.trim().is_empty() {
        return false;
    }
    let m = msg.to_lowercase();
    [
        "invalid token",
        "authorization failed",
        "token expired",
        "token invalid",
        "invalid_token",
        "unauthorized",
        "not login",
        "login required",
        "未登录",
        "无效",
    ]
    .iter()
    .any(|needle| m.contains(needle))
}

#[derive(Default)]
struct ModelEntry {
    model: String,
    tokens: f64,
    requests: f64,
    hit: f64,
    miss: f64,
    out: f64,
    cost: f64,
    any_usage: bool,
    any_cost: bool,
}

#[derive(Default)]
struct DayEntry {
    date: NaiveDate,
    models: Vec<ModelEntry>,
    any_usage: bool,
    any_cost: bool,
}

#[derive(Default)]
struct DayAccum {
    tokens: f64,
    cost: f64,
}

// =====================================================================================
// Precheck token e chiamate di rete
// =====================================================================================

/// Precheck del token di utilizzo: niente rete se il token è inutilizzabile.
/// `None` = può partire; `Some(messaggio)` = rifiutato senza alcuna richiesta.
pub fn precheck_usage_token(api_key: &str, token: &str) -> Option<String> {
    if token.is_empty() {
        return Some(
            "token di utilizzo mancante: incolla il token di sessione di platform.deepseek.com."
                .into(),
        );
    }
    if !api_key.is_empty() && api_key == token {
        return Some(USAGE_TOKEN_EQUALS_API_KEY_MESSAGE.into());
    }
    // C# usa string.Length (unità UTF-16): replicato per i messaggi.
    let len = token.encode_utf16().count();
    if len < MIN_USAGE_TOKEN_LENGTH {
        return Some(format!(
            "token di utilizzo troppo corto ({len} caratteri): ne servono almeno {MIN_USAGE_TOKEN_LENGTH}."
        ));
    }
    if token.chars().any(|c| {
        let code = c as u32;
        code <= 0x20 || code > 0x7E
    }) {
        return Some("token di utilizzo non valido: contiene caratteri non ammessi.".into());
    }
    None
}

fn balance_problem(error: &str) -> String {
    if error.starts_with("saldo") {
        format!("DeepSeek {error}")
    } else {
        format!("DeepSeek saldo: {error}")
    }
}

fn fetch_balance_core(api_key: &str, usage: &mut DeepSeekUsage) -> String {
    let auth = format!("Bearer {api_key}");
    let headers = [("Authorization", auth.as_str())];
    let result = http::get(BALANCE_ENDPOINT, BALANCE_HOST, &headers);
    if !result.ok {
        return balance_failure(api_key, &result);
    }
    match parse_balance(&result.body, usage) {
        Ok(()) => String::new(),
        Err(error) => error,
    }
}

/// Messaggio d'errore del saldo: se il server rifiuta (401/403) una chiave che non ha
/// nemmeno il prefisso `sk-`, lo dice esplicitamente.
fn balance_failure(api_key: &str, result: &http::HttpResult) -> String {
    if matches!(result.status, 401 | 403) && !api_key.starts_with("sk-") {
        return BALANCE_KEY_FORMAT_MESSAGE.to_string();
    }
    http::describe(result, BALANCE_UNAUTHORIZED_MESSAGE)
}

fn fetch_usage_core(
    token: &str,
    local_now: DateTime<Local>,
    usage: &mut DeepSeekUsage,
) -> Result<(), String> {
    let query = format!("month={}&year={}", local_now.month(), local_now.year());
    let auth = format!("Bearer {token}");
    let headers = [
        ("Authorization", auth.as_str()),
        ("x-app-version", PLATFORM_APP_VERSION),
    ];

    // `amount` e `cost` usano un timeout più ampio (90 s): l'endpoint dei costi calcola il
    // mese al volo e con uso intenso può impiegare 20–40 s; con il timeout unico di 20 s
    // la lettura falliva a intermittenza e il widget restava con il solo saldo.
    let amount_url = format!("{AMOUNT_ENDPOINT}?{query}");
    let amount = http::get_with_timeout(&amount_url, PLATFORM_HOST, &headers, http::USAGE_TIMEOUT_SECS);
    if !amount.ok {
        return Err(http::describe(&amount, INVALID_USAGE_TOKEN_MESSAGE));
    }
    validate_amount_json(&amount.body)?;

    let cost_url = format!("{COST_ENDPOINT}?{query}");
    let cost = http::get_with_timeout(&cost_url, PLATFORM_HOST, &headers, http::USAGE_TIMEOUT_SECS);
    if !cost.ok {
        return Err(http::describe(&cost, INVALID_USAGE_TOKEN_MESSAGE));
    }
    let preferred = normalize_currency(&usage.currency);
    validate_cost_json(&cost.body, &preferred)?;

    // Finestra «Consumo» (ultimi 7 giorni, oggi incluso): se inizia nel mese/anno
    // precedente (es. il 1° gennaio → 26/12–1/1) chiedo anche i giorni di quel mese.
    // Richieste best-effort: un errore qui non invalida l'uso del mese corrente; il
    // grafico mostra i giorni disponibili.
    let local_today = local_now.date_naive();
    let start = usage_window_start(local_today);
    let crosses_month = start.month() != local_today.month() || start.year() != local_today.year();
    let (previous_amount, previous_cost) = if crosses_month {
        let prev_query = format!("month={}&year={}", start.month(), start.year());
        // Timeout breve (20 s): sono richieste accessorie per il solo grafico; se il
        // mese precedente non risponde in fretta, il grafico usa i giorni disponibili.
        let pa = http::get_with_timeout(
            &format!("{AMOUNT_ENDPOINT}?{prev_query}"),
            PLATFORM_HOST,
            &headers,
            http::REQUEST_TIMEOUT_SECS,
        );
        let pc = http::get_with_timeout(
            &format!("{COST_ENDPOINT}?{prev_query}"),
            PLATFORM_HOST,
            &headers,
            http::REQUEST_TIMEOUT_SECS,
        );
        (
            if pa.ok { Some(pa.body) } else { None },
            if pc.ok { Some(pc.body) } else { None },
        )
    } else {
        (None, None)
    };
    parse_usage_full(
        &amount.body,
        &cost.body,
        previous_amount.as_deref(),
        previous_cost.as_deref(),
        usage,
        local_today,
    )?;
    usage.usage_ok = true;
    usage.usage_stale = false;
    usage.usage_fetched_utc = usage.fetched_utc.clone();
    Ok(())
}

/// Legge saldo (se c'è la API key) e uso/costi del mese locale (se c'è il token).
/// Non lancia per errori di rete/parsing: i problemi finiscono in `usage.status`.
/// `fetched_utc` è lo stesso timestamp RFC3339 dello snapshot che contiene l'uso.
pub(crate) fn fetch_deepseek(secrets: &AiSecrets, fetched_utc: &str) -> DeepSeekUsage {
    let local_now = Local::now();
    let mut usage = DeepSeekUsage {
        fetched_utc: fetched_utc.to_string(),
        ..Default::default()
    };
    let s = secrets.clone().normalize();
    let has_key = !s.deepseek_api_key.is_empty();
    let has_token = !s.deepseek_usage_token.is_empty();

    if !has_key && !has_token {
        usage.status = "DeepSeek saldo: serve la API key per il saldo · DeepSeek uso: serve il token di utilizzo (platform.deepseek.com) per token, richieste e spesa".into();
        return usage;
    }

    // Token == API key: configurazione rifiutata senza inviare nulla a nessun endpoint.
    if has_key && has_token && s.deepseek_api_key == s.deepseek_usage_token {
        usage.status = format!("DeepSeek uso: {USAGE_TOKEN_EQUALS_API_KEY_MESSAGE}");
        return usage;
    }

    let mut problems: Vec<String> = Vec::new();
    if has_key {
        let balance_error = fetch_balance_core(&s.deepseek_api_key, &mut usage);
        if !balance_error.is_empty() {
            problems.push(balance_problem(&balance_error));
        }
    } else {
        problems.push("DeepSeek saldo: serve la API key per il saldo".into());
    }

    if has_token {
        match precheck_usage_token(&s.deepseek_api_key, &s.deepseek_usage_token) {
            Some(precheck) => problems.push(format!("DeepSeek uso: {precheck}")),
            None => {
                if let Err(error) = fetch_usage_core(&s.deepseek_usage_token, local_now, &mut usage)
                {
                    problems.push(format!("DeepSeek uso: {error}"));
                }
            }
        }
    } else {
        problems.push("DeepSeek uso: serve il token di utilizzo (platform.deepseek.com) per token, richieste e spesa".into());
    }

    usage.status = problems.join(" · ");
    usage
}

/// Verifica il token di utilizzo senza salvarlo. Ok solo se il token supera il precheck,
/// entrambi gli endpoint amount/cost sono 2xx con envelope `code == 0` e dati validi.
/// Se la API key è presente viene letto anche il saldo (best effort: non decide l'esito).
/// Non lancia: ogni errore è un [`DeepSeekVerification`] con `ok = false`.
pub fn verify_deepseek(api_key: &str, usage_token: &str) -> DeepSeekVerification {
    let local_now = Local::now();
    let utc_now = Utc::now();
    let mut usage = DeepSeekUsage {
        fetched_utc: rfc3339_utc(utc_now),
        ..Default::default()
    };
    let key = normalize_secret(api_key);
    let token = normalize_token(usage_token);
    if let Some(precheck) = precheck_usage_token(&key, &token) {
        usage.status = format!("DeepSeek uso: {precheck}");
        return DeepSeekVerification {
            ok: false,
            message: precheck,
            usage,
        };
    }

    // Il saldo viene letto prima dell'uso perché la sua valuta decide il blocco costi.
    // Non decide l'esito della verifica del token: un errore di saldo non la invalida.
    let mut balance_error = String::new();
    if !key.is_empty() {
        balance_error = fetch_balance_core(&key, &mut usage);
    }

    if let Err(error) = fetch_usage_core(&token, local_now, &mut usage) {
        usage.usage_ok = false;
        usage.status = format!("DeepSeek uso: {error}");
        return DeepSeekVerification {
            ok: false,
            message: error,
            usage,
        };
    }

    let mut message = "token di utilizzo verificato.".to_string();
    if token.encode_utf16().count() < TYPICAL_USAGE_TOKEN_LENGTH {
        message.push_str(" Il token è più corto del consueto, ma l'API lo ha accettato.");
    }
    if !balance_error.is_empty() {
        usage.status = balance_problem(&balance_error);
        message.push_str(&format!(" Saldo non letto: {balance_error}."));
    }
    DeepSeekVerification {
        ok: true,
        message,
        usage,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const BALANCE_USD: &str = r#"{"is_available":true,"balance_infos":[{"currency":"USD","total_balance":"12.34","granted_balance":"0.00","topped_up_balance":"20.00"}]}"#;
    const BALANCE_CNY: &str = r#"{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"877.70","granted_balance":"0.00","topped_up_balance":"1000.00"}]}"#;

    const AMOUNT_OK: &str = r#"{"code":0,"msg":"ok","data":{"biz_data":{
      "total":[
       {"model":"deepseek-chat","usage":[
         {"type":"REQUEST","amount":"6384"},
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"300000000"},
         {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"20000000"},
         {"type":"RESPONSE_TOKEN","amount":"5000000"}]},
       {"model":"deepseek-reasoner","usage":[
         {"type":"REQUEST","amount":"112"},
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10000000"},
         {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"1000000"},
         {"type":"RESPONSE_TOKEN","amount":"500000"}]}],
      "days":[
       {"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1000000"},
         {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"100000"},
         {"type":"RESPONSE_TOKEN","amount":"50000"}]}]},
       {"date":"2026-09-13","data":[{"model":"deepseek-chat","usage":[
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"2000000"},
         {"type":"RESPONSE_TOKEN","amount":"90000"}]}]},
       {"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"8000000"}]}]}]}}}"#;

    const COST_OK: &str = r#"{"code":0,"msg":"ok","data":{"biz_data":[{
       "currency":"CNY",
       "total":[
        {"model":"deepseek-chat","usage":[
          {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10.50"},
          {"type":"RESPONSE_TOKEN","amount":"2.25"}]},
        {"model":"deepseek-reasoner","usage":[
          {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.00"},
          {"type":"RESPONSE_TOKEN","amount":"0.40"}]}],
       "days":[
        {"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.50"}]}]},
        {"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.30"}]}]}]}]}}"#;

    const AMOUNT_TINY: &str = r#"{"code":0,"msg":"ok","data":{"biz_data":{
       "total":[{"model":"deepseek-chat","usage":[
         {"type":"REQUEST","amount":"2"},
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"100"},
         {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"5"},
         {"type":"RESPONSE_TOKEN","amount":"10"}]}],
       "days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[
         {"type":"REQUEST","amount":"2"},
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"100"},
         {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"5"},
         {"type":"RESPONSE_TOKEN","amount":"10"}]}]}]}}}"#;

    const COST_TINY: &str = r#"{"code":0,"msg":"ok","data":{"biz_data":[{"currency":"CNY",
       "total":[{"model":"deepseek-chat","usage":[
         {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.00"},
         {"type":"RESPONSE_TOKEN","amount":"0.25"}]}],
       "days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[
         {"type":"RESPONSE_TOKEN","amount":"0.25"}]}]}]}]}}"#;

    const COST_TWO_CURRENCIES: &str = r#"{"code":0,"msg":"ok","data":{"biz_data":[
       {"currency":"CNY","total":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0"}]}],
        "days":[{"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0"}]}]}]},
       {"currency":"USD","total":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"9.25"}]}],
        "days":[{"date":"2026-09-12","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.75"}]}]}]}]}}"#;

    fn fixed_today() -> NaiveDate {
        NaiveDate::from_ymd_opt(2026, 9, 18).unwrap()
    }

    #[test]
    fn balance_parsing_usd_cny_fallbacks_and_invalid_cases() {
        let mut usd = DeepSeekUsage::default();
        assert!(parse_balance(BALANCE_USD, &mut usd).is_ok());
        assert_eq!(usd.currency, "USD");
        assert_eq!(usd.balance, "$12,34");
        assert_eq!(usd.spent, "$7,66");
        assert!((usd.balance_value - 12.34).abs() < 1e-9);
        assert!(usd.available);

        let mut cny = DeepSeekUsage::default();
        assert!(parse_balance(BALANCE_CNY, &mut cny).is_ok());
        assert_eq!(cny.balance, "¥877,70");
        assert_eq!(cny.spent, "¥122,30");
        assert!(cny.balance.starts_with('¥') && !cny.balance.contains('$'));

        // is_available dentro balance_infos[0], valuta minuscola normalizzata
        let mut lower = DeepSeekUsage::default();
        assert!(parse_balance(
            r#"{"balance_infos":[{"currency":"cny","total_balance":"5.00","topped_up_balance":"10.00","is_available":true}]}"#,
            &mut lower
        )
        .is_ok());
        assert_eq!(lower.currency, "CNY");
        assert!(lower.available);
        assert_eq!(lower.spent, "¥5,00");

        // Spent mai negativo
        let mut debt = DeepSeekUsage::default();
        assert!(parse_balance(
            r#"{"is_available":false,"balance_infos":[{"currency":"USD","total_balance":"30.00","topped_up_balance":"20.00"}]}"#,
            &mut debt
        )
        .is_ok());
        assert_eq!(debt.spent, "$0,00");
        assert!(!debt.available);

        // topped mancante -> Spent vuoto ma saldo valido
        let mut no_topped = DeepSeekUsage::default();
        assert!(parse_balance(
            r#"{"is_available":true,"balance_infos":[{"currency":"USD","total_balance":"3.50"}]}"#,
            &mut no_topped
        )
        .is_ok());
        assert_eq!(no_topped.spent, "");
        assert_eq!(no_topped.balance, "$3,50");

        for bad in [
            "",
            "not json",
            "[]",
            r#"{"is_available":true}"#,
            r#"{"is_available":true,"balance_infos":[]}"#,
            r#"{"is_available":true,"balance_infos":["x"]}"#,
            r#"{"is_available":true,"balance_infos":[{"currency":"USD"}]}"#,
            r#"{"is_available":true,"balance_infos":[{"currency":"USD","total_balance":"boh"}]}"#,
            r#"{"is_available":true,"balance_infos":[{"total_balance":"1.00"}]}"#,
        ] {
            let mut u = DeepSeekUsage::default();
            let err = parse_balance(bad, &mut u).unwrap_err();
            assert!(!err.is_empty());
            assert_eq!(u.balance, "", "saldo popolato nonostante errore per {bad}");
            assert_eq!(u.balance_value, 0.0);
        }
    }

    #[test]
    fn usage_parse_fixtures_models_days_currency_and_sorting() {
        let mut u = DeepSeekUsage {
            currency: "CNY".into(),
            available: true,
            ..Default::default()
        };
        assert!(parse_balance(BALANCE_CNY, &mut u).is_ok());
        parse_usage(AMOUNT_OK, COST_OK, &mut u, fixed_today()).unwrap();
        assert!(u.usage_ok);
        assert_eq!(u.currency, "CNY");
        assert_eq!(u.models.len(), 2);
        let chat = &u.models[0];
        let reasoner = &u.models[1];
        assert_eq!(chat.key, "deepseek-chat");
        assert_eq!(chat.name, "Chat");
        assert_eq!(reasoner.key, "deepseek-reasoner");
        assert_eq!(reasoner.name, "Reasoner");
        assert!(chat.tokens > reasoner.tokens);
        assert!((chat.tokens - 325_000_000.0).abs() < 1e-3);
        assert!((chat.requests - 6384.0).abs() < 1e-9);
        assert!((chat.hit - 300_000_000.0).abs() < 1e-3);
        assert!((chat.miss - 20_000_000.0).abs() < 1e-3);
        assert!((chat.out - 5_000_000.0).abs() < 1e-3);
        assert!((chat.cost - 12.75).abs() < 1e-9);
        assert!((chat.hit_pct - 92.307692).abs() < 0.001);
        assert!((chat.miss_pct - 6.153846).abs() < 0.001);
        assert!((chat.out_pct - 1.538462).abs() < 0.001);
        assert!((chat.hit_pct + chat.miss_pct + chat.out_pct - 100.0).abs() < 1e-6);
        assert!((reasoner.tokens - 11_500_000.0).abs() < 1e-3);
        assert!((reasoner.cost - 1.40).abs() < 1e-9);

        // MonthValue = somma costi dei modelli (14.15), non somma dei giorni
        assert!((u.month_value - 14.15).abs() < 1e-9);
        assert_eq!(u.month_cost, "¥14,15");
        assert!((u.today_value - 0.30).abs() < 1e-9);
        assert_eq!(u.today_cost, "¥0,30");

        assert_eq!(u.days.len(), 3);
        assert_eq!(u.days[0].date, "2026-09-12");
        assert_eq!(u.days[0].label, "12/9");
        assert_eq!(u.days[2].date, "2026-09-18");
        assert_eq!(u.days[2].label, "18/9");
        assert!(u.days.windows(2).all(|w| w[0].date < w[1].date));
        assert!((u.days[0].tokens - 1_150_000.0).abs() < 1e-3);
        assert!((u.days[0].cost - 1.50).abs() < 1e-9);
        assert!((u.days[1].tokens - 2_090_000.0).abs() < 1e-3);
        assert!((u.days[2].tokens - 8_000_000.0).abs() < 1e-3);
        assert!((u.days[2].cost - 0.30).abs() < 1e-9);

        // Blocco valuta USD scelto quando il saldo è USD (CNY è il primo blocco)
        let mut usd = DeepSeekUsage {
            currency: "USD".into(),
            ..Default::default()
        };
        parse_usage(AMOUNT_OK, COST_TWO_CURRENCIES, &mut usd, fixed_today()).unwrap();
        assert_eq!(usd.currency, "USD");
        assert!((usd.month_value - 9.25).abs() < 1e-9);
        assert_eq!(usd.month_cost, "$9,25");
        assert_eq!(usd.days.len(), 3);
        assert!((usd.days[0].cost - 0.75).abs() < 1e-9);
        assert_eq!(usd.today_cost, "$0,00");
        assert!((usd.today_value).abs() < 1e-12);
        assert!((usd.models[0].cost - 9.25).abs() < 1e-9);
        assert!((usd.models[1].cost).abs() < 1e-12);

        // Senza saldo: valuta presa dal primo blocco costi (CNY), MonthCost 0,00
        let mut no_balance = DeepSeekUsage::default();
        parse_usage(
            AMOUNT_OK,
            COST_TWO_CURRENCIES,
            &mut no_balance,
            fixed_today(),
        )
        .unwrap();
        assert_eq!(no_balance.currency, "CNY");
        assert!(no_balance.month_value.abs() < 1e-12);
        assert_eq!(no_balance.month_cost, "¥0,00");
        assert!(!no_balance.month_cost.contains('$'));
    }

    #[test]
    fn usage_parse_zeros_dedup_request_only_and_prompt_token() {
        let amount_zeros = r#"{"code":0,"msg":"ok","data":{"biz_data":{
         "total":[{"model":"deepseek-chat","usage":[
           {"type":"REQUEST","amount":"4"},
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10"},
           {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"20"},
           {"type":"RESPONSE_TOKEN","amount":"5"}]}],
         "days":[
          {"date":"2026-09-18","data":[]},
          {"date":"2026-09-15","data":[{"model":"deepseek-chat","usage":[
            {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10"},
            {"type":"RESPONSE_TOKEN","amount":"5"}]}]},
          {"date":"2026-09-16","data":[{"model":"deepseek-chat","usage":[{"type":"REQUEST","amount":"3"}]}]},
          {"date":"2026-09-14","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_MISS_TOKEN","amount":"20"}]}]},
          {"date":"2026-09-15","data":[{"model":"deepseek-reasoner","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"3"}]}]}]}}}"#;
        let cost_zeros = r#"{"code":0,"msg":"ok","data":{"biz_data":[{"currency":"CNY",
         "total":[{"model":"deepseek-chat","usage":[
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"1.00"},
           {"type":"RESPONSE_TOKEN","amount":"0.25"}]}],
         "days":[
          {"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.00"}]}]},
          {"date":"2026-09-14","data":[{"model":"deepseek-chat","usage":[{"type":"PROMPT_CACHE_MISS_TOKEN","amount":"0.50"}]}]},
          {"date":"2026-09-16","data":[{"model":"deepseek-chat","usage":[{"type":"REQUEST","amount":"999"}]}]}]}]}}"#;
        let mut u = DeepSeekUsage::default();
        parse_usage(amount_zeros, cost_zeros, &mut u, fixed_today()).unwrap();
        assert_eq!(u.currency, "CNY");
        assert_eq!(u.models.len(), 1);
        assert!((u.models[0].tokens - 35.0).abs() < 1e-9);
        assert!((u.models[0].requests - 4.0).abs() < 1e-9);
        assert!((u.models[0].cost - 1.25).abs() < 1e-9);
        assert!((u.month_value - 1.25).abs() < 1e-9);
        assert_eq!(u.month_cost, "¥1,25");
        assert_eq!(u.days.len(), 4);
        assert_eq!(u.days[0].label, "14/9");
        assert_eq!(u.days[1].label, "15/9");
        assert_eq!(u.days[2].label, "16/9");
        assert_eq!(u.days[3].label, "18/9");
        assert!((u.days[0].tokens - 20.0).abs() < 1e-9);
        assert!((u.days[0].cost - 0.50).abs() < 1e-9);
        assert!((u.days[1].tokens - 18.0).abs() < 1e-9);
        assert!(u.days[1].cost.abs() < 1e-12);
        assert!(u.days[2].tokens.abs() < 1e-12);
        assert!(u.days[2].cost.abs() < 1e-12);
        assert!(u.days[3].tokens.abs() < 1e-12);
        assert!(u.days[3].cost.abs() < 1e-12);
        assert_eq!(u.today_cost, "¥0,00");
        assert!(u.today_cost.starts_with('¥'));

        // PROMPT_TOKEN e tipi sconosciuti non entrano in Tokens (hit+miss+out)
        let amount_prompt = r#"{"code":0,"data":{"biz_data":{
         "total":[{"model":"custom-model","usage":[
           {"type":"REQUEST","amount":"2"},
           {"type":"PROMPT_TOKEN","amount":"1000"},
           {"type":"PROMPT_CACHE_HIT_TOKEN","amount":"10"},
           {"type":"PROMPT_CACHE_MISS_TOKEN","amount":"5"},
           {"type":"RESPONSE_TOKEN","amount":"2"},
           {"type":"FUTURE_TYPE","amount":"999"}]}],
         "days":[]}}}"#;
        let cost_prompt = r#"{"code":0,"data":{"biz_data":[{"currency":"USD",
         "total":[{"model":"custom-model","usage":[{"type":"PROMPT_CACHE_HIT_TOKEN","amount":"0.50"}]}],
         "days":[]}]}}"#;
        let mut custom = DeepSeekUsage::default();
        parse_usage(amount_prompt, cost_prompt, &mut custom, fixed_today()).unwrap();
        assert_eq!(custom.models.len(), 1);
        assert_eq!(custom.models[0].key, "custom-model");
        assert_eq!(custom.models[0].name, "custom-model");
        assert!((custom.models[0].tokens - 17.0).abs() < 1e-9);
        assert!((custom.models[0].requests - 2.0).abs() < 1e-9);
        assert!((custom.models[0].hit_pct - 10.0 / 17.0 * 100.0).abs() < 1e-6);
        assert_eq!(custom.days.len(), 0);
        assert_eq!(custom.today_cost, "");
        assert_eq!(custom.month_cost, "$0,50");

        // Nomi brevi e ordinamento stabile a parità di token
        assert_eq!(short_name("deepseek-chat"), "Chat");
        assert_eq!(short_name("deepseek-reasoner"), "Reasoner");
        assert_eq!(short_name("deepseek-v4-flash"), "V4 Flash");
        assert_eq!(short_name("deepseek-v4-pro"), "V4 Pro");
        assert_eq!(short_name("altro-modello"), "altro-modello");

        let amount_tie = r#"{"code":0,"data":{"biz_data":{"total":[
          {"model":"zeta","usage":[{"type":"RESPONSE_TOKEN","amount":"5"}]},
          {"model":"alfa","usage":[{"type":"RESPONSE_TOKEN","amount":"5"}]}],"days":[]}}}"#;
        let cost_tie = r#"{"code":0,"data":{"biz_data":[{"currency":"USD","total":[{"model":"zeta","usage":[{"type":"RESPONSE_TOKEN","amount":"0.10"}]}],"days":[]}]}}"#;
        let mut tie = DeepSeekUsage::default();
        parse_usage(amount_tie, cost_tie, &mut tie, fixed_today()).unwrap();
        assert_eq!(tie.models[0].key, "alfa");
        assert_eq!(tie.models[1].key, "zeta");
    }

    #[test]
    fn usage_parse_fail_closed() {
        const SENTINEL: &str = "SEGRETO_BODY_DA_NON_ESPORTARE";
        let valid_amount = AMOUNT_TINY;
        let valid_cost = COST_TINY;
        let mut cases: Vec<(&str, String, String, &str)> = vec![
            ("code mancante amount", r#"{"data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}],"days":[]}}}"#.into(), valid_cost.into(), "codice"),
            ("code stringa amount", valid_amount.replace("\"code\":0", "\"code\":\"0\""), valid_cost.into(), "codice"),
            ("code non zero amount", valid_amount.replace("\"code\":0", "\"code\":7"), valid_cost.into(), "codice 7"),
            ("code auth amount", valid_amount.replace("\"code\":0,\"msg\":\"ok\"", &format!("\"code\":40003,\"msg\":\"invalid token {SENTINEL}\"")), valid_cost.into(), "token di utilizzo non valido o scaduto"),
            ("code mancante cost", valid_amount.into(), valid_cost.replace("\"code\":0,", ""), "codice"),
            ("code stringa cost", valid_amount.into(), valid_cost.replace("\"code\":0", "\"code\":\"0\""), "codice"),
            ("code non zero cost", valid_amount.into(), valid_cost.replace("\"code\":0", "\"code\":99"), "codice 99"),
            ("data mancante", r#"{"code":0}"#.into(), valid_cost.into(), "dati"),
            ("data null", r#"{"code":0,"data":null}"#.into(), valid_cost.into(), "dati"),
            ("biz_data mancante", r#"{"code":0,"data":{}}"#.into(), valid_cost.into(), "biz_data"),
            ("biz_data null", r#"{"code":0,"data":{"biz_data":null}}"#.into(), valid_cost.into(), "biz_data"),
            ("biz_data array in amount", r#"{"code":0,"data":{"biz_data":[]}}"#.into(), valid_cost.into(), "biz_data"),
            ("biz_data oggetto in cost", valid_amount.into(), r#"{"code":0,"data":{"biz_data":{"total":[]}}}"#.into(), "biz_data"),
            ("biz_data cost vuoto", valid_amount.into(), r#"{"code":0,"data":{"biz_data":[]}}"#.into(), "biz_data"),
            ("amount senza total/days", r#"{"code":0,"data":{"biz_data":{}}}"#.into(), valid_cost.into(), "utilizzo"),
            ("amount total e days vuoti", r#"{"code":0,"data":{"biz_data":{"total":[],"days":[]}}}"#.into(), valid_cost.into(), "vuoti"),
            ("amount solo giorno vuoto", r#"{"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"2026-09-18","data":[]}]}}}"#.into(), valid_cost.into(), "vuoti"),
            ("cost blocco senza total/days", valid_amount.into(), r#"{"code":0,"data":{"biz_data":[{"currency":"CNY"}]}}"#.into(), "costo"),
            ("cost total e days vuoti", valid_amount.into(), r#"{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[],"days":[]}]}}"#.into(), "vuoti"),
            ("cost solo REQUEST", valid_amount.into(), r#"{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[{"model":"m","usage":[{"type":"REQUEST","amount":"5"}]}],"days":[]}]}}"#.into(), "vuoti"),
            ("amount JSON non valido", "{non-json".into(), valid_cost.into(), "JSON"),
            ("cost JSON non valido", valid_amount.into(), "{non-json".into(), "JSON"),
            ("amount importo negativo", r#"{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"-1"}]}],"days":[]}}}"#.into(), valid_cost.into(), "modello"),
            ("amount importo non numerico", r#"{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"abc"}]}],"days":[]}}}"#.into(), valid_cost.into(), "modello"),
            ("amount usage non array", r#"{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":{}}],"days":[]}}}"#.into(), valid_cost.into(), "modello"),
            ("amount model mancante", r#"{"code":0,"data":{"biz_data":{"total":[{"usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}],"days":[]}}}"#.into(), valid_cost.into(), "modello"),
            ("amount tipo mancante", r#"{"code":0,"data":{"biz_data":{"total":[{"model":"m","usage":[{"amount":"1"}]}],"days":[]}}}"#.into(), valid_cost.into(), "modello"),
            ("amount data non valida", r#"{"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"ieri","data":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}]}]}}}"#.into(), valid_cost.into(), "giorno"),
            ("amount data non array", r#"{"code":0,"data":{"biz_data":{"total":[],"days":[{"date":"2026-09-18","data":{}}]}}}"#.into(), valid_cost.into(), "giorno"),
        ];
        // Casi extra: cost amount non numerico / usage non array / model mancante
        cases.push(("cost importo negativo", valid_amount.into(), r#"{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"-2"}]}],"days":[]}]}}"#.into(), "modello"));
        cases.push(("cost model mancante", valid_amount.into(), r#"{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[{"usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}],"days":[]}]}}"#.into(), "modello"));
        cases.push(("cost giorno data non valida", valid_amount.into(), r#"{"code":0,"data":{"biz_data":[{"currency":"CNY","total":[],"days":[{"date":"xx","data":[{"model":"m","usage":[{"type":"RESPONSE_TOKEN","amount":"1"}]}]}]}]}}"#.into(), "giorno"));

        for (name, amount, cost, fragment) in cases {
            let mut u = DeepSeekUsage {
                currency: "CNY".into(),
                ..Default::default()
            };
            let result = parse_usage(&amount, &cost, &mut u, fixed_today());
            assert!(result.is_err(), "fail-closed: {name} è stato accettato");
            let error = result.unwrap_err();
            assert!(!error.is_empty(), "fail-closed: {name} senza messaggio");
            assert!(
                error.to_lowercase().contains(&fragment.to_lowercase()),
                "fail-closed: {name}: messaggio '{error}' non contiene '{fragment}'"
            );
            assert!(
                !error.contains(SENTINEL),
                "fail-closed: {name}: corpo riflesso nel messaggio"
            );
            assert!(!u.usage_ok, "fail-closed: {name}: UsageOk true");
            assert_eq!(u.models.len(), 0, "fail-closed: {name}: modelli popolati");
            assert_eq!(u.days.len(), 0, "fail-closed: {name}: giorni popolati");
            assert_eq!(u.today_cost, "", "fail-closed: {name}: TodayCost popolato");
            assert_eq!(u.month_cost, "", "fail-closed: {name}: MonthCost popolato");
        }
    }

    #[test]
    fn usage_parse_fallback_from_days_and_code_zero_point_zero() {
        let days_only_amount = r#"{"code":0.0,"data":{"biz_data":{"total":[],"days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"7"},{"type":"REQUEST","amount":"1"}]}]}]}}}"#;
        let days_only_cost = r#"{"code":0,"data":{"biz_data":[{"currency":"USD","total":[],"days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"1.10"}]}]}]}]}}"#;
        let mut u = DeepSeekUsage::default();
        parse_usage(days_only_amount, days_only_cost, &mut u, fixed_today()).unwrap();
        assert_eq!(u.models.len(), 1);
        assert_eq!(u.models[0].key, "deepseek-chat");
        assert!((u.models[0].tokens - 7.0).abs() < 1e-9);
        assert!((u.models[0].requests - 1.0).abs() < 1e-9);
        assert!((u.models[0].cost - 1.10).abs() < 1e-9);
        assert!((u.month_value - 1.10).abs() < 1e-9);
        assert_eq!(u.currency, "USD");
        assert_eq!(u.today_cost, "$1,10");
    }

    #[test]
    fn usage_parse_today_only_in_cost_block_exists() {
        // Oggi presente solo nel blocco costi: giorno aggiunto con token 0, TodayCost 0,00.
        let amount = r#"{"code":0,"data":{"biz_data":{
          "total":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"10"}]}],
          "days":[{"date":"2026-09-19","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"10"}]}]}]}}}"#;
        let cost = r#"{"code":0,"data":{"biz_data":[{"currency":"CNY",
          "total":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"1.00"}]}],
          "days":[{"date":"2026-09-18","data":[{"model":"deepseek-chat","usage":[{"type":"RESPONSE_TOKEN","amount":"0"}]}]}]}]}}"#;
        let mut u = DeepSeekUsage {
            currency: "CNY".into(),
            ..Default::default()
        };
        parse_usage(amount, cost, &mut u, fixed_today()).unwrap();
        // Il giorno futuro (19/9) resta fuori dal grafico: la finestra finisce oggi.
        // Il costo di oggi arriva dal blocco costi (giorno aggiunto con token 0).
        assert_eq!(u.days.len(), 1);
        assert_eq!(u.days[0].label, "18/9");
        assert_eq!(u.today_cost, "¥0,00");
        assert!((u.today_value).abs() < 1e-12);
    }

    /// Genera amount+cost di un mese con un solo modello e giorni 1..=days_in_month.
    fn month_fixture(
        year: i32,
        month: u32,
        days_in_month: u32,
        model: &str,
        tokens: &dyn Fn(u32) -> f64,
        costs: &dyn Fn(u32) -> f64,
    ) -> (String, String) {
        let mut a_days = String::new();
        let mut c_days = String::new();
        let mut total_tokens = 0.0_f64;
        let mut total_cost = 0.0_f64;
        for day in 1..=days_in_month {
            if day > 1 {
                a_days.push(',');
                c_days.push(',');
            }
            let t = tokens(day);
            let c = costs(day);
            total_tokens += t;
            total_cost += c;
            a_days.push_str(&format!(
                r#"{{"date":"{year:04}-{month:02}-{day:02}","data":[{{"model":"{model}","usage":[{{"type":"RESPONSE_TOKEN","amount":"{t}"}}]}}]}}"#
            ));
            c_days.push_str(&format!(
                r#"{{"date":"{year:04}-{month:02}-{day:02}","data":[{{"model":"{model}","usage":[{{"type":"RESPONSE_TOKEN","amount":"{c}"}}]}}]}}"#
            ));
        }
        let amount = format!(
            r#"{{"code":0,"data":{{"biz_data":{{"total":[{{"model":"{model}","usage":[{{"type":"RESPONSE_TOKEN","amount":"{total_tokens}"}}]}}],"days":[{a_days}]}}}}}}"#
        );
        let cost = format!(
            r#"{{"code":0,"data":{{"biz_data":[{{"currency":"USD","total":[{{"model":"{model}","usage":[{{"type":"RESPONSE_TOKEN","amount":"{total_cost}"}}]}}],"days":[{c_days}]}}]}}}}"#
        );
        (amount, cost)
    }

    #[test]
    fn usage_days_are_last_seven_ending_today() {
        // L'API restituisce tutto il mese (10..25 settembre): il grafico deve mostrare
        // solo la finestra 12..18 settembre, cioè gli ultimi 7 giorni fino a oggi.
        let (amount, cost) = month_fixture(
            2026,
            9,
            30,
            "deepseek-chat",
            &|day| if (10..=25).contains(&day) { f64::from(day) } else { 0.0 },
            &|day| if (10..=25).contains(&day) { 1.0 } else { 0.0 },
        );
        let mut u = DeepSeekUsage {
            currency: "USD".into(),
            ..Default::default()
        };
        parse_usage(&amount, &cost, &mut u, NaiveDate::from_ymd_opt(2026, 9, 18).unwrap()).unwrap();
        let dates: Vec<&str> = u.days.iter().map(|d| d.date.as_str()).collect();
        assert_eq!(
            dates,
            vec![
                "2026-09-12",
                "2026-09-13",
                "2026-09-14",
                "2026-09-15",
                "2026-09-16",
                "2026-09-17",
                "2026-09-18"
            ]
        );
        assert_eq!(u.days[0].label, "12/9");
        assert_eq!(u.days[6].label, "18/9");
        assert!((u.days[0].tokens - 12.0).abs() < 1e-9);
        assert!((u.days[6].tokens - 18.0).abs() < 1e-9);
        assert!((u.days[6].cost - 1.0).abs() < 1e-9);
        assert_eq!(u.today_cost, "$1,00");
        // I giorni futuri (19..25) e quelli prima della finestra (10, 11) sono esclusi.
        assert!(!dates.contains(&"2026-09-11"));
        assert!(!dates.contains(&"2026-09-19"));
    }

    #[test]
    fn usage_days_cross_year_include_previous_december() {
        // 1° gennaio 2027: il grafico deve mostrare 26/12..31/12/2026 + 1/1/2027.
        // I dati di dicembre non devono entrare in «Mese», modelli o «Oggi».
        let (cur_a, cur_c) = month_fixture(
            2027,
            1,
            31,
            "deepseek-flash",
            &|day| if day == 1 { 1000.0 } else { 0.0 },
            &|day| if day == 1 { 5.0 } else { 0.0 },
        );
        let (prev_a, prev_c) = month_fixture(
            2026,
            12,
            31,
            "deepseek-v4-pro",
            &|day| if day >= 26 { f64::from(day) } else { 0.0 },
            &|day| if day >= 26 { f64::from(day) * 0.1 } else { 0.0 },
        );
        let today = NaiveDate::from_ymd_opt(2027, 1, 1).unwrap();
        let mut u = DeepSeekUsage {
            currency: "USD".into(),
            ..Default::default()
        };
        parse_usage_full(&cur_a, &cur_c, Some(&prev_a), Some(&prev_c), &mut u, today).unwrap();
        assert!(u.usage_ok);
        assert_eq!(u.currency, "USD");
        let dates: Vec<&str> = u.days.iter().map(|d| d.date.as_str()).collect();
        assert_eq!(
            dates,
            vec![
                "2026-12-26",
                "2026-12-27",
                "2026-12-28",
                "2026-12-29",
                "2026-12-30",
                "2026-12-31",
                "2027-01-01"
            ]
        );
        let labels: Vec<&str> = u.days.iter().map(|d| d.label.as_str()).collect();
        assert_eq!(labels, vec!["26/12", "27/12", "28/12", "29/12", "30/12", "31/12", "1/1"]);
        assert!((u.days[0].tokens - 26.0).abs() < 1e-9);
        assert!((u.days[5].tokens - 31.0).abs() < 1e-9);
        assert!((u.days[6].tokens - 1000.0).abs() < 1e-9);
        assert!((u.days[0].cost - 2.6).abs() < 1e-9);
        assert!((u.days[5].cost - 3.1).abs() < 1e-9);
        assert!((u.days[6].cost - 5.0).abs() < 1e-9);
        // Solo il mese corrente entra nei totali e nei modelli.
        assert_eq!(u.models.len(), 1);
        assert_eq!(u.models[0].key, "deepseek-flash");
        assert!((u.models[0].tokens - 1000.0).abs() < 1e-9);
        assert!((u.month_value - 5.0).abs() < 1e-9);
        assert_eq!(u.month_cost, "$5,00");
        assert!((u.today_value - 5.0).abs() < 1e-9);
        assert_eq!(u.today_cost, "$5,00");

        // Mese precedente non disponibile o non valido: l'uso del mese corrente resta
        // valido, il grafico mostra solo i giorni disponibili (1/1).
        for (pa, pc) in [(None, None), (Some("non-json"), Some("{}"))] {
            let mut degraded = DeepSeekUsage {
                currency: "USD".into(),
                ..Default::default()
            };
            parse_usage_full(&cur_a, &cur_c, pa, pc, &mut degraded, today).unwrap();
            assert!(degraded.usage_ok);
            let dates: Vec<&str> = degraded.days.iter().map(|d| d.date.as_str()).collect();
            assert_eq!(dates, vec!["2027-01-01"]);
            assert!((degraded.month_value - 5.0).abs() < 1e-9);
        }
    }

    #[test]
    fn precheck_token_rules_match_csharp() {
        let key = "sk-test-key";
        let valid40 = "x".repeat(40);
        assert_eq!(
            precheck_usage_token(key, "").unwrap(),
            "token di utilizzo mancante: incolla il token di sessione di platform.deepseek.com."
        );
        assert!(precheck_usage_token(key, "   ").is_some()); // normalizzato a vuoto prima, ma qui resta non-ASCII? ' ' <= 0x20
        assert!(precheck_usage_token(key, key).unwrap().contains("coincide"));
        assert!(precheck_usage_token(key, &"x".repeat(39))
            .unwrap()
            .contains("corto"));
        assert!(
            precheck_usage_token(key, &format!("{} {}", "x".repeat(20), "y".repeat(20))).is_some()
        );
        assert!(
            precheck_usage_token(key, &format!("{}\n{}", "x".repeat(20), "y".repeat(20))).is_some()
        );
        assert!(
            precheck_usage_token(key, &format!("{}\u{1}{}", "x".repeat(20), "y".repeat(20)))
                .is_some()
        );
        assert!(
            precheck_usage_token(key, &format!("{}è{}", "x".repeat(20), "y".repeat(20))).is_some()
        );
        assert!(precheck_usage_token(key, &valid40).is_none());
        assert!(precheck_usage_token("", &valid40).is_none());
        assert!(precheck_usage_token(key, &valid40).is_none());
    }

    #[test]
    fn token_normalization_strips_quotes_and_console_json() {
        assert_eq!(normalize_token("\"abc123\""), "abc123");
        assert_eq!(
            normalize_token(r#"{"value":"tok-xyz","other":1}"#),
            "tok-xyz"
        );
        assert_eq!(normalize_token("  tok-plain  "), "tok-plain");
    }

    #[test]
    fn balance_failure_explains_missing_sk_prefix_on_401() {
        let rejected = http::HttpResult {
            ok: false,
            status: 401,
            body: String::new(),
            error: String::new(),
        };
        // Un UUID copiato al posto della API key riceve il messaggio specifico.
        let msg = balance_failure("5e0f7c1a-2b3d-4e5f-8a9b-0c1d2e3f4e845", &rejected);
        assert!(msg.contains("sk-"), "{msg}");
        assert!(msg.contains("non sembra una API key"), "{msg}");
        // Una chiave con il formato giusto ma rifiutata resta generica.
        let msg = balance_failure("sk-finta-formato-valido-0001", &rejected);
        assert_eq!(msg, BALANCE_UNAUTHORIZED_MESSAGE);
        // Errori non di autenticazione non vengono scambiati per un problema di formato.
        let rate = http::HttpResult {
            ok: false,
            status: 429,
            body: String::new(),
            error: String::new(),
        };
        assert!(balance_failure("not-a-key", &rate).contains("429"));
    }
}
