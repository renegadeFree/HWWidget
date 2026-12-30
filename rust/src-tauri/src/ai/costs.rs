//! Costi OpenAI/Anthropic del mese di calendario UTC e degli ultimi 7 giorni UTC.
//! Paginazione massima 10 pagine (`has_more`/`next_page`), parser prudente degli importi
//! (numero, stringa decimale o oggetto `{value}`), bucket filtrati nell'intervallo
//! richiesto. Importi negativi, non finiti o non parsabili vengono scartati.

use super::http::{self, validate_http_endpoint};
use super::{date_text, format_money, json_number, summarize_daily, unix_seconds_date};
use chrono::{DateTime, Datelike, Days, NaiveDate, Utc};
use serde_json::Value;
use std::collections::BTreeMap;

pub const OPENAI_HOST: &str = "api.openai.com";
pub const OPENAI_ENDPOINT: &str = "https://api.openai.com/v1/organization/costs";
pub const OPENAI_UNAUTHORIZED_MESSAGE: &str = "chiave OpenAI non valida o non autorizzata";
pub const ANTHROPIC_HOST: &str = "api.anthropic.com";
pub const ANTHROPIC_ENDPOINT: &str = "https://api.anthropic.com/v1/organizations/cost_report";
pub const ANTHROPIC_VERSION: &str = "2023-06-01";
pub const ANTHROPIC_UNAUTHORIZED_MESSAGE: &str = "chiave Anthropic non valida o non autorizzata";
pub const MAX_PAGES: usize = 10;
pub const PAGE_LIMIT: usize = 31;

/// Una pagina di costi già letta: importi validi per giorno (UTC), flag di paginazione.
#[derive(Clone, Debug, Default)]
pub struct CostPage {
    pub has_more: bool,
    pub next_page: Option<String>,
    pub amounts: BTreeMap<NaiveDate, f64>,
}

/// Risultato aggregato di un provider di costi (OpenAI o Anthropic).
#[derive(Clone, Debug, Default)]
pub(crate) struct CostFetchOutcome {
    pub month_value: f64,
    pub week_value: f64,
    pub has_data: bool,
    pub month_text: String,
    pub week_text: String,
    pub status: String,
    pub problems: Vec<String>,
}

impl CostFetchOutcome {
    pub(crate) fn add_problem(&mut self, problem: &str) {
        if problem.is_empty() || self.problems.iter().any(|p| p == problem) {
            return;
        }
        self.problems.push(problem.to_string());
    }
}

/// Parser tollerante ma prudente di una pagina di costo OpenAI/Anthropic:
/// - data bucket: OpenAI `start_time` Unix, Anthropic `starting_at` RFC3339 (accetta anche l'altro);
/// - amount: numero, stringa decimale oppure oggetto `{ value }`;
/// - scarta importi non finiti, negativi, > 1e15 o non parsabili; salta bucket senza data
///   o senza risultati validi;
/// - `has_more`/`next_page` per la paginazione.
/// Nessun corpo viene restituito nei messaggi di errore.
pub fn try_parse_cost_page(json: &str, anthropic: bool) -> Result<CostPage, String> {
    if json.is_empty() {
        return Err("risposta non valida (vuota)".into());
    }
    let root: Value = serde_json::from_str(json)
        .map_err(|_| "risposta non valida (JSON non valido)".to_string())?;
    let obj = root
        .as_object()
        .ok_or_else(|| "risposta non valida (radice non valida)".to_string())?;
    let data = obj
        .get("data")
        .and_then(Value::as_array)
        .ok_or_else(|| "risposta non valida (data mancante)".to_string())?;
    let has_more = matches!(obj.get("has_more"), Some(Value::Bool(true)));
    let next_page = obj
        .get("next_page")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(str::to_string);

    let mut amounts: BTreeMap<NaiveDate, f64> = BTreeMap::new();
    for bucket in data {
        if !bucket.is_object() {
            continue;
        }
        let Some(date) = bucket_date(bucket, anthropic) else {
            continue;
        };
        let Some(results) = bucket.get("results").and_then(Value::as_array) else {
            continue;
        };
        let mut day_sum = 0.0;
        let mut valid = 0usize;
        for result in results {
            if !result.is_object() {
                continue;
            }
            let Some(amount) = result_amount(result) else {
                continue;
            };
            if !amount.is_finite() || amount < 0.0 || amount > 1e15 {
                continue;
            }
            let next = day_sum + amount;
            if !next.is_finite() {
                continue;
            }
            day_sum = next;
            valid += 1;
        }
        if valid == 0 {
            continue;
        }
        let merged = amounts.get(&date).copied().unwrap_or(0.0) + day_sum;
        if merged.is_finite() {
            amounts.insert(date, merged);
        }
    }
    Ok(CostPage {
        has_more,
        next_page,
        amounts,
    })
}

fn bucket_date(bucket: &Value, anthropic: bool) -> Option<NaiveDate> {
    if anthropic {
        if let Some(starting_at) = bucket.get("starting_at") {
            if let Some(date) = date_text(starting_at) {
                return Some(date);
            }
        }
        if let Some(start_time) = bucket.get("start_time") {
            if let Some(date) = unix_seconds_date(start_time) {
                return Some(date);
            }
            if let Some(date) = date_text(start_time) {
                return Some(date);
            }
        }
        return None;
    }
    if let Some(start_time) = bucket.get("start_time") {
        if let Some(date) = unix_seconds_date(start_time) {
            return Some(date);
        }
        if let Some(date) = date_text(start_time) {
            return Some(date);
        }
    }
    if let Some(starting_at) = bucket.get("starting_at") {
        if let Some(date) = date_text(starting_at) {
            return Some(date);
        }
    }
    None
}

fn result_amount(result: &Value) -> Option<f64> {
    let amount = result.get("amount")?;
    if let Some(obj) = amount.as_object() {
        return obj.get("value").and_then(json_number);
    }
    json_number(amount)
}

/// Percent-encoding RFC 3986 come `Uri.EscapeDataString` (lascia solo A-Z a-z 0-9 - _ . ~).
fn escape_query_component(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for byte in value.as_bytes() {
        let b = *byte;
        if b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b'.' | b'~') {
            out.push(b as char);
        } else {
            out.push_str(&format!("%{b:02X}"));
        }
    }
    out
}

pub(crate) fn build_openai_uri(month_start_unix: i64, now_unix: i64, page: Option<&str>) -> String {
    let mut url = format!(
        "{OPENAI_ENDPOINT}?start_time={month_start_unix}&end_time={now_unix}&bucket_width=1d&limit={PAGE_LIMIT}"
    );
    if let Some(page) = page {
        url.push_str("&page=");
        url.push_str(&escape_query_component(page));
    }
    url
}

pub(crate) fn build_anthropic_uri(starting_at: &str, page: Option<&str>) -> String {
    let mut url = format!(
        "{ANTHROPIC_ENDPOINT}?starting_at={starting_at}&bucket_width=1d&limit={PAGE_LIMIT}"
    );
    if let Some(page) = page {
        url.push_str("&page=");
        url.push_str(&escape_query_component(page));
    }
    url
}

/// Costi OpenAI del mese UTC e degli ultimi 7 giorni (oggi incluso).
pub(crate) fn fetch_openai_cost(api_key: &str, utc_now: DateTime<Utc>) -> CostFetchOutcome {
    let auth = format!("Bearer {api_key}");
    let headers = [("Authorization", auth.as_str())];
    let Some(month_start) = NaiveDate::from_ymd_opt(utc_now.year(), utc_now.month(), 1) else {
        return unexpected_outcome("OpenAI");
    };
    let from = month_start
        .and_hms_opt(0, 0, 0)
        .map(|dt| dt.and_utc().timestamp())
        .unwrap_or(0);
    let to = utc_now.timestamp();
    let build = |page: Option<&str>| build_openai_uri(from, to, page);
    fetch_cost_report(
        "OpenAI",
        OPENAI_HOST,
        false,
        &headers,
        OPENAI_UNAUTHORIZED_MESSAGE,
        &build,
        utc_now,
    )
}

/// Costi Anthropic del mese UTC e degli ultimi 7 giorni (oggi incluso).
pub(crate) fn fetch_anthropic_cost(api_key: &str, utc_now: DateTime<Utc>) -> CostFetchOutcome {
    let headers = [
        ("x-api-key", api_key),
        ("anthropic-version", ANTHROPIC_VERSION),
    ];
    let starting_at = format!("{:04}-{:02}-01T00:00:00Z", utc_now.year(), utc_now.month());
    let build = |page: Option<&str>| build_anthropic_uri(&starting_at, page);
    fetch_cost_report(
        "Anthropic",
        ANTHROPIC_HOST,
        true,
        &headers,
        ANTHROPIC_UNAUTHORIZED_MESSAGE,
        &build,
        utc_now,
    )
}

fn unexpected_outcome(provider: &str) -> CostFetchOutcome {
    let mut outcome = CostFetchOutcome::default();
    outcome.add_problem("errore imprevisto");
    outcome.status = format!("{provider}: errore imprevisto");
    outcome
}

#[allow(clippy::too_many_arguments)]
fn fetch_cost_report(
    provider_name: &str,
    host: &str,
    anthropic: bool,
    headers: &[(&str, &str)],
    unauthorized_message: &str,
    build_uri: &dyn Fn(Option<&str>) -> String,
    utc_now: DateTime<Utc>,
) -> CostFetchOutcome {
    let mut outcome = CostFetchOutcome::default();
    let today = utc_now.date_naive();
    let Some(month_start) = NaiveDate::from_ymd_opt(utc_now.year(), utc_now.month(), 1) else {
        return unexpected_outcome(provider_name);
    };
    let Some(week_start) = today.checked_sub_days(Days::new(6)) else {
        return unexpected_outcome(provider_name);
    };
    // Mese = mese di calendario UTC; settimana = ultimi 7 giorni UTC (oggi incluso).
    let range_start = if month_start < week_start {
        month_start
    } else {
        week_start
    };
    let mut daily: BTreeMap<NaiveDate, f64> = BTreeMap::new();
    let mut any_page_ok = false;
    let mut page: Option<String> = None;
    let mut page_no = 1usize;

    while page_no <= MAX_PAGES {
        let uri = build_uri(page.as_deref());
        if validate_http_endpoint(&uri, host).is_err() {
            outcome.add_problem("endpoint non consentito");
            break;
        }

        let result = http::get(&uri, host, headers);
        if !result.ok {
            let described = http::describe(&result, unauthorized_message);
            outcome.add_problem(&described);
            break;
        }
        let parsed = match try_parse_cost_page(&result.body, anthropic) {
            Ok(parsed) => parsed,
            Err(error) => {
                outcome.add_problem(&error);
                break;
            }
        };
        any_page_ok = true;
        for (date, value) in &parsed.amounts {
            // Prudenza: niente date future o fuori dall'intervallo richiesto.
            if *date < range_start || *date > today {
                continue;
            }
            if !value.is_finite() || *value < 0.0 {
                continue;
            }
            let merged = daily.get(date).copied().unwrap_or(0.0) + *value;
            if !merged.is_finite() {
                continue;
            }
            daily.insert(*date, merged);
        }

        if !parsed.has_more {
            break;
        }
        let Some(next_page) = parsed.next_page else {
            outcome.add_problem("risultato troncato (cursore di paginazione mancante)");
            break;
        };
        if page_no == MAX_PAGES {
            outcome.add_problem(&format!(
                "risultato troncato (limite di {MAX_PAGES} pagine)"
            ));
            break;
        }
        if page.as_deref() == Some(next_page.as_str()) {
            outcome.add_problem("risultato troncato (cursore di paginazione ripetuto)");
            break;
        }
        page = Some(next_page);
        page_no += 1;
    }

    // Dati parziali: se almeno una pagina è stata letta e contiene importi validi
    // nell'intervallo, si mostrano i valori accumulati; lo Status segnala l'eventuale
    // errore o troncamento.
    if any_page_ok && !daily.is_empty() {
        if let Some((month, week)) = summarize_daily(&daily, month_start, week_start, today) {
            outcome.has_data = true;
            outcome.month_value = month;
            outcome.week_value = week;
            outcome.month_text = format_money(month);
            outcome.week_text = format_money(week);
        }
    }
    outcome.status = if outcome.problems.is_empty() {
        String::new()
    } else {
        format!("{provider_name}: {}", outcome.problems.join("; "))
    };
    outcome
}

#[cfg(test)]
mod tests {
    use super::*;
    use chrono::TimeZone;

    fn utc_now() -> DateTime<Utc> {
        Utc.with_ymd_and_hms(2026, 9, 18, 12, 0, 0)
            .single()
            .unwrap()
    }

    fn unix(year: i32, month: u32, day: u32) -> i64 {
        Utc.with_ymd_and_hms(year, month, day, 0, 0, 0)
            .single()
            .unwrap()
            .timestamp()
    }

    fn oa_bucket(start_unix: i64, results: &[&str]) -> String {
        format!(
            r#"{{"object":"bucket","start_time":{start_unix},"end_time":{},"results":[{}]}}"#,
            start_unix + 86400,
            results.join(",")
        )
    }

    fn oa_amount(raw: &str) -> String {
        format!(
            r#"{{"object":"organization.costs.result","amount":{{"value":{raw},"currency":"usd"}},"line_item":null}}"#
        )
    }

    fn an_bucket(starting_at: &str, results: &[&str]) -> String {
        format!(
            r#"{{"starting_at":"{starting_at}","results":[{}]}}"#,
            results.join(",")
        )
    }

    fn an_amount(raw: &str) -> String {
        format!(r#"{{"amount":{raw},"currency":"USD","cost_type":"tokens"}}"#)
    }

    fn page(buckets: &str, has_more: bool, next: Option<&str>) -> String {
        let next_json = match next {
            Some(n) => format!("\"{n}\""),
            None => "null".into(),
        };
        format!(
            r#"{{"object":"page","data":[{buckets}],"has_more":{},"next_page":{next_json}}}"#,
            if has_more { "true" } else { "false" }
        )
    }

    #[test]
    fn openai_page_parser_accepts_amount_forms_and_filters_invalid_buckets() {
        let body = page(
            &[
                oa_bucket(unix(2026, 9, 1), &[&oa_amount("1.00")]),
                oa_bucket(unix(2026, 9, 11), &[&oa_amount("\"2.00\"")]),
                oa_bucket(
                    unix(2026, 9, 12),
                    &[
                        &oa_amount("0.50"),
                        &oa_amount("-5"),
                        &oa_amount("\"NaN\""),
                        &oa_amount("\"abc\""),
                        r#"{"amount":{}}"#,
                    ],
                ),
                oa_bucket(unix(2026, 9, 18), &[&oa_amount("0.75"), &oa_amount("3.00")]),
                oa_bucket(unix(2026, 9, 19), &[&oa_amount("100.00")]),
                oa_bucket(unix(2026, 8, 31), &[&oa_amount("50.00")]),
                oa_bucket(unix(2026, 9, 16), &[]),
                r#"{"start_time":"boh","results":[{"amount":{"value":9.99}}]}"#.to_string(),
            ]
            .join(","),
            false,
            None,
        );
        let parsed = try_parse_cost_page(&body, false).unwrap();
        assert!(!parsed.has_more);
        assert_eq!(parsed.next_page, None);
        // Il parser non filtra l'intervallo (lo fa fetch_cost_report): 6 bucket validi.
        assert_eq!(parsed.amounts.len(), 6);
        assert!((parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 1).unwrap()] - 1.0).abs() < 1e-9);
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 11).unwrap()] - 2.0).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 12).unwrap()] - 0.5).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 18).unwrap()] - 3.75).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 19).unwrap()] - 100.0).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 8, 31).unwrap()] - 50.0).abs() < 1e-9
        );
        assert!(!parsed
            .amounts
            .contains_key(&NaiveDate::from_ymd_opt(2026, 9, 16).unwrap()));

        // Paginazione: next_page trim e has_more solo se booleano true
        let p = try_parse_cost_page(
            r#"{"data":[],"has_more":true,"next_page":"  oa-p2  "}"#,
            false,
        )
        .unwrap();
        assert!(p.has_more);
        assert_eq!(p.next_page.as_deref(), Some("oa-p2"));
        let p =
            try_parse_cost_page(r#"{"data":[],"has_more":"true","next_page":""}"#, false).unwrap();
        assert!(!p.has_more);
        assert_eq!(p.next_page, None);
    }

    #[test]
    fn anthropic_page_parser_accepts_rfc3339_unix_and_object_values() {
        let body = page(
            &[
                an_bucket("2026-09-01T00:00:00Z", &[&an_amount("\"4.10\"")]),
                an_bucket("2026-09-12T00:00:00+00:00", &[&an_amount("\"0.50\"")]),
                an_bucket("2026-09-17T00:00:00Z", &[&an_amount("1.00")]),
                an_bucket(
                    "2026-09-18T00:00:00Z",
                    &[
                        &an_amount("\"0.25\""),
                        &an_amount("\"NaN\""),
                        &an_amount("\"-3.00\""),
                        r#"{"amount":{"value":0.75}}"#,
                        r#"{"amount":"abc"}"#,
                    ],
                ),
                an_bucket("2026-09-19T00:00:00Z", &[&an_amount("\"50.00\"")]),
                an_bucket("non-una-data", &[&an_amount("\"9.99\"")]),
                an_bucket("2026-09-16T00:00:00Z", &[]),
            ]
            .join(","),
            true,
            Some("an-p2"),
        );
        let parsed = try_parse_cost_page(&body, true).unwrap();
        assert!(parsed.has_more);
        assert_eq!(parsed.next_page.as_deref(), Some("an-p2"));
        // Il parser non filtra l'intervallo: 5 bucket validi (9/1, 9/12, 9/17, 9/18, 9/19).
        assert_eq!(parsed.amounts.len(), 5);
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 1).unwrap()] - 4.10).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 12).unwrap()] - 0.50).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 17).unwrap()] - 1.00).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 18).unwrap()] - 1.00).abs() < 1e-9
        );
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 19).unwrap()] - 50.0).abs() < 1e-9
        );

        // Anthropic accetta anche start_time Unix come fallback
        let body_unix = r#"{"data":[{"start_time":1789344000,"results":[{"amount":"1.25"}]}],"has_more":false}"#;
        let parsed = try_parse_cost_page(body_unix, true).unwrap();
        assert!(
            (parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 14).unwrap()] - 1.25).abs() < 1e-9
        );
    }

    #[test]
    fn cost_page_parser_fail_closed_on_envelope() {
        for bad in [
            "",
            "{non-json",
            "[]",
            r#"{"object":"page"}"#,
            r#"{"data":{}}"#,
            r#"{"data":null}"#,
        ] {
            let err = try_parse_cost_page(bad, false).unwrap_err();
            assert!(!err.is_empty(), "errore vuoto per {bad}");
            assert!(!err.contains("SEGRETO"));
        }
        assert_eq!(
            try_parse_cost_page("", false).unwrap_err(),
            "risposta non valida (vuota)"
        );
        assert_eq!(
            try_parse_cost_page("{x", false).unwrap_err(),
            "risposta non valida (JSON non valido)"
        );
        assert_eq!(
            try_parse_cost_page("[]", false).unwrap_err(),
            "risposta non valida (radice non valida)"
        );
        assert_eq!(
            try_parse_cost_page("{}", false).unwrap_err(),
            "risposta non valida (data mancante)"
        );
    }

    #[test]
    fn uri_builders_match_expected_queries_and_validate() {
        let now = utc_now();
        let month_start = NaiveDate::from_ymd_opt(2026, 9, 1).unwrap();
        let from = month_start
            .and_hms_opt(0, 0, 0)
            .unwrap()
            .and_utc()
            .timestamp();
        let to = now.timestamp();
        assert_eq!(from, 1_788_220_800);
        assert_eq!(to, 1_789_732_800);
        let uri = build_openai_uri(from, to, None);
        assert_eq!(
            uri,
            "https://api.openai.com/v1/organization/costs?start_time=1788220800&end_time=1789732800&bucket_width=1d&limit=31"
        );
        assert!(validate_http_endpoint(&uri, OPENAI_HOST).is_ok());
        let uri2 = build_openai_uri(from, to, Some("oa p2"));
        assert!(uri2.ends_with("&page=oa%20p2"));
        assert!(validate_http_endpoint(&uri2, OPENAI_HOST).is_ok());

        let starting_at = "2026-09-01T00:00:00Z";
        let an_uri = build_anthropic_uri(starting_at, None);
        assert_eq!(
            an_uri,
            "https://api.anthropic.com/v1/organizations/cost_report?starting_at=2026-09-01T00:00:00Z&bucket_width=1d&limit=31"
        );
        assert!(!an_uri.contains("ending_at"));
        assert!(validate_http_endpoint(&an_uri, ANTHROPIC_HOST).is_ok());
        let an_uri2 = build_anthropic_uri(starting_at, Some("a/b"));
        assert!(an_uri2.ends_with("&page=a%2Fb"));
    }

    #[test]
    fn daily_aggregation_week_boundaries_and_month_sum() {
        // 18/9/2026 12:00 UTC; oggi = 18/9, settimana = 12..18, mese = 1..18.
        let body = page(
            &[
                an_bucket("2026-09-01T00:00:00Z", &[&an_amount("\"4.10\"")]),
                an_bucket("2026-09-11T00:00:00Z", &[&an_amount("\"2.00\"")]),
                an_bucket("2026-09-12T00:00:00Z", &[&an_amount("\"0.50\"")]),
                an_bucket("2026-09-17T00:00:00Z", &[&an_amount("1.00")]),
                an_bucket(
                    "2026-09-18T00:00:00Z",
                    &[
                        &an_amount("\"0.25\""),
                        &an_amount("\"NaN\""),
                        &an_amount("\"-3.00\""),
                        r#"{"amount":{"value":0.75}}"#,
                    ],
                ),
                an_bucket("2026-09-19T00:00:00Z", &[&an_amount("\"50.00\"")]),
                an_bucket("non-una-data", &[&an_amount("\"9.99\"")]),
            ]
            .join(","),
            false,
            None,
        );
        let parsed = try_parse_cost_page(&body, true).unwrap();
        let today = NaiveDate::from_ymd_opt(2026, 9, 18).unwrap();
        let month_start = NaiveDate::from_ymd_opt(2026, 9, 1).unwrap();
        let week_start = today.checked_sub_days(Days::new(6)).unwrap();
        let range_start = month_start.min(week_start);
        let daily: BTreeMap<NaiveDate, f64> = parsed
            .amounts
            .into_iter()
            .filter(|(d, v)| *d >= range_start && *d <= today && v.is_finite() && *v >= 0.0)
            .collect();
        let (month, week) = summarize_daily(&daily, month_start, week_start, today).unwrap();
        assert!((month - 8.60).abs() < 1e-9, "mese {month}");
        assert!((week - 2.50).abs() < 1e-9, "settimana {week}");
        assert_eq!(format_money(month), "8,60 $");
        assert_eq!(format_money(week), "2,50 $");
        assert_eq!(format_money(0.0), "0,00 $");
    }

    #[test]
    fn zero_amounts_are_valid_data_and_produce_formatted_zero() {
        let body = page(
            &oa_bucket(unix(2026, 9, 18), &[&oa_amount("0")]),
            false,
            None,
        );
        let parsed = try_parse_cost_page(&body, false).unwrap();
        assert_eq!(parsed.amounts.len(), 1);
        assert_eq!(
            parsed.amounts[&NaiveDate::from_ymd_opt(2026, 9, 18).unwrap()],
            0.0
        );
        let empty = try_parse_cost_page(&page("", false, None), false).unwrap();
        assert!(empty.amounts.is_empty());
    }
}
