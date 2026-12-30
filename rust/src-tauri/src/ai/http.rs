//! HTTP comune del modulo AI: solo HTTPS verso host fissi, nessun redirect automatico,
//! risposte limitate a 4 MB, timeout 20 s (90 s per l'endpoint `cost` di DeepSeek
//! platform, che con molti dati impiega decine di secondi), User-Agent dichiarato.
//! Gli header di autenticazione sono passati dal chiamante e valgono solo per la singola
//! richiesta; nessun corpo o segreto compare in messaggi di errore o log.

use std::sync::OnceLock;
use std::time::Duration;
use ureq::Agent;
use ureq::tls::{TlsConfig, TlsProvider};

pub const USER_AGENT: &str = "HWWidgetRs/2.1";
pub const MAX_RESPONSE_BYTES: u64 = 4 * 1024 * 1024;
pub const REQUEST_TIMEOUT_SECS: u64 = 20;
/// Timeout per `/usage/amount` e `/usage/cost` di platform.deepseek.com: il costo del
/// mese è calcolato al volo dal server e con uso intenso può superare i 20 s (misurati
/// 21–39 s); con il vecchio timeout l'uso andava in errore e il widget restava col solo saldo.
pub const USAGE_TIMEOUT_SECS: u64 = 90;

/// Esito di una GET già filtrata da [`validate_http_endpoint`]: corpo solo per 2xx,
/// messaggio utente già ripulito (mai corpo, header o segreti).
#[derive(Clone, Debug, Default)]
pub(crate) struct HttpResult {
    pub ok: bool,
    pub status: u16,
    pub body: String,
    pub error: String,
}

impl HttpResult {
    fn fail(status: u16, error: impl Into<String>) -> Self {
        Self {
            ok: false,
            status,
            body: String::new(),
            error: error.into(),
        }
    }
}

/// Agente ureq 3.6.1 condiviso: `max_redirects(0)` (in ureq 2 si chiamava `redirects(0)`),
/// errori HTTP restituiti come risposta (status ispezionabile), solo HTTPS, timeout
/// globale (header + corpo) pari a `timeout_secs`. Due istanze condivise: 20 s per le
/// chiamate normali, 90 s per l'uso DeepSeek.
fn agent(timeout_secs: u64) -> &'static Agent {
    fn build(timeout_secs: u64) -> Agent {
        Agent::config_builder()
            .timeout_global(Some(Duration::from_secs(timeout_secs)))
            .max_redirects(0)
            .http_status_as_error(false)
            .https_only(true)
            .user_agent(USER_AGENT)
            .tls_config(
                TlsConfig::builder()
                    .provider(TlsProvider::NativeTls)
                    .build(),
            )
            .build()
            .into()
    }
    if timeout_secs == USAGE_TIMEOUT_SECS {
        static AGENT_USAGE: OnceLock<Agent> = OnceLock::new();
        AGENT_USAGE.get_or_init(|| build(USAGE_TIMEOUT_SECS))
    } else {
        static AGENT: OnceLock<Agent> = OnceLock::new();
        AGENT.get_or_init(|| build(REQUEST_TIMEOUT_SECS))
    }
}

/// Valida un endpoint: solo HTTPS assoluto, host esatto (case-insensitive), nessuna
/// credenziale nell'URL, nessuna porta esplicita, nessun frammento.
pub fn validate_http_endpoint(url: &str, allowed_host: &str) -> Result<(), String> {
    if url.is_empty()
        || url.chars().any(|c| c.is_control() || c.is_whitespace())
        || url.contains('\\')
    {
        return Err("Sono ammessi solo endpoint HTTPS assoluti.".into());
    }
    let Some((scheme, rest)) = url.split_once("://") else {
        return Err("Sono ammessi solo endpoint HTTPS assoluti.".into());
    };
    if !scheme.eq_ignore_ascii_case("https") {
        return Err("Sono ammessi solo endpoint HTTPS assoluti.".into());
    }
    if rest.contains('#') {
        return Err("Frammento nell'URL non ammesso.".into());
    }
    let authority_end = rest.find(['/', '?']).unwrap_or(rest.len());
    let authority = &rest[..authority_end];
    if authority.is_empty() {
        return Err("Host non consentito: ".into());
    }
    if authority.contains('@') {
        return Err("Credenziali nell'URL non ammesse.".into());
    }
    let host = if authority.starts_with('[') {
        // IPv6 letterale: niente porta dopo la parentesi chiusa.
        let Some(close) = authority.find(']') else {
            return Err(format!("Host non consentito: {authority}"));
        };
        let after = &authority[close + 1..];
        if after.starts_with(':') {
            return Err("Porta non predefinita non ammessa.".into());
        }
        if !after.is_empty() {
            return Err(format!("Host non consentito: {authority}"));
        }
        &authority[..=close]
    } else {
        if authority.contains(':') {
            return Err("Porta non predefinita non ammessa.".into());
        }
        authority
    };
    if host.is_empty()
        || host
            .chars()
            .any(|c| !(c.is_ascii_alphanumeric() || c == '.' || c == '-'))
    {
        return Err(format!("Host non consentito: {host}"));
    }
    if allowed_host.is_empty() || !host.eq_ignore_ascii_case(allowed_host) {
        return Err(format!("Host non consentito: {host}"));
    }
    Ok(())
}

/// GET verso `url` (già validato contro `allowed_host`). Non segue redirect, non legge
/// oltre 4 MB, non restituisce mai corpi per stati non 2xx.
pub(crate) fn get(url: &str, allowed_host: &str, headers: &[(&str, &str)]) -> HttpResult {
    get_with_timeout(url, allowed_host, headers, REQUEST_TIMEOUT_SECS)
}

/// Come [`get`], con timeout globale esplicito (usato per l'uso DeepSeek, più lento).
pub(crate) fn get_with_timeout(
    url: &str,
    allowed_host: &str,
    headers: &[(&str, &str)],
    timeout_secs: u64,
) -> HttpResult {
    if validate_http_endpoint(url, allowed_host).is_err() {
        return HttpResult::fail(0, "endpoint non consentito");
    }
    let timeout_secs = timeout_secs.max(1);
    let timeout_message = format!("timeout della richiesta ({timeout_secs} s)");
    let mut request = agent(timeout_secs).get(url);
    for (name, value) in headers {
        request = request.header(*name, *value);
    }
    let mut response = match request.call() {
        Ok(response) => response,
        Err(ureq::Error::Timeout(_)) => {
            return HttpResult::fail(0, timeout_message);
        }
        Err(ureq::Error::BadUri(_)) | Err(ureq::Error::Http(_)) => {
            return HttpResult::fail(0, "endpoint non consentito");
        }
        Err(_e) => {
            #[cfg(debug_assertions)]
            eprintln!("[ai] errore di trasporto: {_e:?}");
            return HttpResult::fail(0, "errore di rete");
        }
    };
    let status = response.status().as_u16();
    // Nessun redirect automatico: un 3xx è un errore e non viene seguito (nessuna seconda
    // richiesta, nessun header di autenticazione verso un altro host).
    if (300..=399).contains(&status) {
        return HttpResult::fail(status, format!("redirect non consentito (HTTP {status})"));
    }
    if !(200..=299).contains(&status) {
        return HttpResult::fail(status, "");
    }
    match response
        .body_mut()
        .with_config()
        .limit(MAX_RESPONSE_BYTES)
        .lossy_utf8(true)
        .read_to_string()
    {
        Ok(body) => HttpResult {
            ok: true,
            status,
            body,
            error: String::new(),
        },
        Err(ureq::Error::BodyExceedsLimit(_)) => {
            HttpResult::fail(status, "risposta oltre il limite di 4 MB")
        }
        Err(ureq::Error::Timeout(_)) => HttpResult::fail(0, timeout_message),
        Err(_) => HttpResult::fail(0, "errore di rete"),
    }
}

/// Messaggio per l'utente di un esito non riuscito; mai il corpo o il token.
pub(crate) fn describe(result: &HttpResult, unauthorized_message: &str) -> String {
    if result.ok {
        return String::new();
    }
    if !result.error.is_empty() {
        return result.error.clone();
    }
    match result.status {
        401 | 403 => unauthorized_message.to_string(),
        429 => "troppe richieste (HTTP 429)".into(),
        404 => "endpoint non trovato (HTTP 404)".into(),
        other => format!("HTTP {other}"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn endpoint_accepts_only_https_exact_host_without_extras() {
        assert!(validate_http_endpoint(
            "https://api.deepseek.com/user/balance",
            "api.deepseek.com"
        )
        .is_ok());
        assert!(validate_http_endpoint(
            "https://platform.deepseek.com/api/v0/usage/amount?month=9&year=2026",
            "platform.deepseek.com"
        )
        .is_ok());
        // host confrontato senza distinzione di maiuscole/minuscole
        assert!(validate_http_endpoint(
            "https://API.DEEPSEEK.COM/user/balance",
            "api.deepseek.com"
        )
        .is_ok());
        assert!(validate_http_endpoint(
            "https://api.openai.com/v1/organization/costs?start_time=1&end_time=2&bucket_width=1d&limit=31&page=a%20b",
            "api.openai.com"
        )
        .is_ok());
    }

    #[test]
    fn endpoint_rejects_http_other_host_port_userinfo_fragment() {
        assert!(
            validate_http_endpoint("http://api.deepseek.com/user/balance", "api.deepseek.com")
                .is_err()
        );
        assert!(
            validate_http_endpoint("ftp://api.deepseek.com/user/balance", "api.deepseek.com")
                .is_err()
        );
        assert!(validate_http_endpoint("/user/balance", "api.deepseek.com").is_err());
        assert!(
            validate_http_endpoint("https://evil.example/user/balance", "api.deepseek.com")
                .is_err()
        );
        assert!(validate_http_endpoint(
            "https://api.deepseek.com.evil.example/user/balance",
            "api.deepseek.com"
        )
        .is_err());
        assert!(validate_http_endpoint(
            "https://api.deepseek.com:443/user/balance",
            "api.deepseek.com"
        )
        .is_err());
        assert!(validate_http_endpoint(
            "https://api.deepseek.com:8443/user/balance",
            "api.deepseek.com"
        )
        .is_err());
        assert!(validate_http_endpoint(
            "https://user:pass@api.deepseek.com/user/balance",
            "api.deepseek.com"
        )
        .is_err());
        assert!(validate_http_endpoint(
            "https://user@api.deepseek.com/user/balance",
            "api.deepseek.com"
        )
        .is_err());
        assert!(validate_http_endpoint(
            "https://api.deepseek.com/user/balance#frag",
            "api.deepseek.com"
        )
        .is_err());
        assert!(validate_http_endpoint("https://api.deepseek.com/user/balance", "").is_err());
        assert!(validate_http_endpoint("", "api.deepseek.com").is_err());
        assert!(
            validate_http_endpoint("https://api.deepseek.com/a b", "api.deepseek.com").is_err()
        );
    }

    #[test]
    fn describe_maps_statuses_without_body() {
        let ok = HttpResult {
            ok: true,
            status: 200,
            body: "corpo".into(),
            error: String::new(),
        };
        assert_eq!(describe(&ok, "non autorizzato"), "");
        let mut r = HttpResult::fail(0, "");
        assert_eq!(describe(&r, "non autorizzato"), "HTTP 0");
        r.status = 401;
        assert_eq!(describe(&r, "non autorizzato"), "non autorizzato");
        r.status = 403;
        assert_eq!(describe(&r, "non autorizzato"), "non autorizzato");
        r.status = 429;
        assert_eq!(
            describe(&r, "non autorizzato"),
            "troppe richieste (HTTP 429)"
        );
        r.status = 404;
        assert_eq!(
            describe(&r, "non autorizzato"),
            "endpoint non trovato (HTTP 404)"
        );
        r.status = 500;
        assert_eq!(describe(&r, "non autorizzato"), "HTTP 500");
        let redirect = HttpResult::fail(302, "redirect non consentito (HTTP 302)");
        assert_eq!(
            describe(&redirect, "x"),
            "redirect non consentito (HTTP 302)"
        );
    }
}
