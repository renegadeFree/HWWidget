//! Token totali dai log locali delle CLI, senza chiavi e senza rete.
//! - Codex: `~/.codex/sessions/**/*.jsonl` -> ultimo `payload.info.total_token_usage.total_tokens`
//!   dell'evento `token_count` (valore cumulativo della sessione); settimana = file con
//!   mtime >= adesso-7g.
//! - Claude: `~/.claude/projects/**/*.jsonl`, solo file modificati negli ultimi 30 giorni ->
//!   somma di `message.usage.{input,output,cache_creation_input,cache_read_input}_tokens`
//!   per i messaggi assistant.
//! Per ogni file si legge solo la coda (max 2 MB), solo `*.jsonl`, max 3000 file, profondità
//! max 6, niente reparse point (junction/symlink). Cache per path+lunghezza+mtime con
//! potatura. Nessun contenuto dei log viene conservato oltre ai numeri; nessuna eccezione
//! verso l'esterno.
//!
//! ponytail: cache unica sotto Mutex e scansione sequenziale; il chiamante invoca già
//! `fetch_all` in background. Se servisse parallelismo, separare le due radici.

use super::json_number;
use chrono::{DateTime, Duration, Utc};
use serde_json::Value;
use std::collections::{HashMap, HashSet};
use std::fs;
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};
use std::sync::Mutex;

pub const DEFAULT_MAX_FILES: usize = 3000;
pub const DEFAULT_MAX_BYTES_PER_FILE: u64 = 2 * 1024 * 1024;
pub const DEFAULT_MAX_DEPTH: usize = 6;
pub const DEFAULT_CLAUDE_MAX_AGE_DAYS: i64 = 30;
pub const DEFAULT_CODEX_WEEK_DAYS: i64 = 7;

const CLAUDE_USAGE_FIELDS: [&str; 4] = [
    "input_tokens",
    "output_tokens",
    "cache_creation_input_tokens",
    "cache_read_input_tokens",
];

/// Limiti di scansione (valori predefiniti fissi; sovrascrivibili solo dai test).
#[derive(Clone, Debug)]
pub struct LocalCliScanLimits {
    pub max_files: usize,
    pub max_bytes_per_file: u64,
    pub max_depth: usize,
    pub claude_max_age_days: i64,
    pub codex_week_days: i64,
}

impl Default for LocalCliScanLimits {
    fn default() -> Self {
        Self {
            max_files: DEFAULT_MAX_FILES,
            max_bytes_per_file: DEFAULT_MAX_BYTES_PER_FILE,
            max_depth: DEFAULT_MAX_DEPTH,
            claude_max_age_days: DEFAULT_CLAUDE_MAX_AGE_DAYS,
            codex_week_days: DEFAULT_CODEX_WEEK_DAYS,
        }
    }
}

impl LocalCliScanLimits {
    fn clamped(self) -> Self {
        Self {
            max_files: self.max_files.clamp(1, 100_000),
            max_bytes_per_file: self.max_bytes_per_file.clamp(256, 16 * 1024 * 1024),
            max_depth: self.max_depth.clamp(0, 32),
            claude_max_age_days: self.claude_max_age_days.clamp(1, 3650),
            codex_week_days: self.codex_week_days.clamp(1, 3650),
        }
    }
}

#[derive(Clone, Debug)]
struct CodexCacheEntry {
    length: u64,
    mtime: DateTime<Utc>,
    tokens: Option<f64>,
}

#[derive(Clone, Debug)]
struct ClaudeCacheEntry {
    length: u64,
    mtime: DateTime<Utc>,
    tokens: f64,
}

#[derive(Default)]
struct Cache {
    codex: HashMap<String, CodexCacheEntry>,
    claude: HashMap<String, ClaudeCacheEntry>,
}

struct FileMeta {
    path: PathBuf,
    name: String,
    len: u64,
    mtime: DateTime<Utc>,
}

/// Scanner dei log locali Codex/Claude. `profile` None = profilo utente corrente
/// (`USERPROFILE` su Windows, `HOME` altrove). Non lancia mai.
pub struct LocalCliTokenScanner {
    profile: Option<PathBuf>,
    limits: LocalCliScanLimits,
    cache: Mutex<Cache>,
}

impl LocalCliTokenScanner {
    /// `profile`: directory profilo alternativa (test); `limits`: limiti opzionali.
    pub fn new(profile: Option<&Path>, limits: Option<LocalCliScanLimits>) -> Self {
        Self {
            profile: resolve_profile(profile),
            limits: limits.unwrap_or_default().clamped(),
            cache: Mutex::new(Cache::default()),
        }
    }

    pub fn limits(&self) -> &LocalCliScanLimits {
        &self.limits
    }

    /// Numero di voci attualmente in cache (diagnostica/test).
    pub fn cached_entries(&self) -> usize {
        match self.cache.lock() {
            Ok(cache) => cache.codex.len() + cache.claude.len(),
            Err(poisoned) => {
                let cache = poisoned.into_inner();
                cache.codex.len() + cache.claude.len()
            }
        }
    }

    /// Restituisce `(codex_total, codex_week, claude_total)`. Migliore sforzo: un file
    /// illeggibile non ferma la scansione e i valori sono sempre finiti e >= 0.
    pub fn scan(&self) -> (f64, f64, f64) {
        let mut cache = match self.cache.lock() {
            Ok(cache) => cache,
            Err(poisoned) => poisoned.into_inner(),
        };
        let mut codex_total = 0.0;
        let mut codex_week = 0.0;
        let mut claude_total = 0.0;
        let Some(profile) = &self.profile else {
            return (0.0, 0.0, 0.0);
        };
        let utc_now = Utc::now();

        // ---------------- Codex ----------------
        let root = profile.join(".codex").join("sessions");
        let files = collect_files(&root, false, utc_now, &self.limits);
        let mut seen: HashSet<String> = HashSet::new();
        let week_cutoff = utc_now - Duration::days(self.limits.codex_week_days);
        for f in files {
            let key = f.path.to_string_lossy().into_owned();
            seen.insert(key.clone());
            let tokens = match cache.codex.get(&key) {
                Some(hit) if hit.length == f.len && hit.mtime == f.mtime => hit.tokens,
                _ => {
                    let parsed = read_tail(&f.path, self.limits.max_bytes_per_file)
                        .and_then(|text| parse_codex_tail(&text));
                    cache.codex.insert(
                        key.clone(),
                        CodexCacheEntry {
                            length: f.len,
                            mtime: f.mtime,
                            tokens: parsed,
                        },
                    );
                    parsed
                }
            };
            if let Some(value) = tokens {
                if value.is_finite() && value >= 0.0 {
                    codex_total += value;
                    if f.mtime >= week_cutoff {
                        codex_week += value;
                    }
                }
            }
        }
        cache.codex.retain(|k, _| seen.contains(k));

        // ---------------- Claude ----------------
        let root = profile.join(".claude").join("projects");
        let files = collect_files(&root, true, utc_now, &self.limits);
        let mut seen: HashSet<String> = HashSet::new();
        for f in files {
            let key = f.path.to_string_lossy().into_owned();
            seen.insert(key.clone());
            let tokens = match cache.claude.get(&key) {
                Some(hit) if hit.length == f.len && hit.mtime == f.mtime => hit.tokens,
                _ => {
                    let parsed = read_tail(&f.path, self.limits.max_bytes_per_file)
                        .map(|text| parse_claude_tail(&text))
                        .unwrap_or(0.0);
                    cache.claude.insert(
                        key.clone(),
                        ClaudeCacheEntry {
                            length: f.len,
                            mtime: f.mtime,
                            tokens: parsed,
                        },
                    );
                    parsed
                }
            };
            if tokens.is_finite() && tokens > 0.0 {
                claude_total += tokens;
            }
        }
        cache.claude.retain(|k, _| seen.contains(k));

        if !codex_total.is_finite() || codex_total < 0.0 {
            codex_total = 0.0;
        }
        if !codex_week.is_finite() || codex_week < 0.0 {
            codex_week = 0.0;
        }
        if !claude_total.is_finite() || claude_total < 0.0 {
            claude_total = 0.0;
        }
        (codex_total, codex_week, claude_total)
    }
}

// ------------------------------------------------------------------ enumerazione limitata

fn is_reparse(md: &fs::Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        // FILE_ATTRIBUTE_REPARSE_POINT: symlink, junction e mount point.
        if md.file_attributes() & 0x400 != 0 {
            return true;
        }
    }
    md.file_type().is_symlink()
}

fn collect_files(
    root: &Path,
    claude: bool,
    utc_now: DateTime<Utc>,
    limits: &LocalCliScanLimits,
) -> Vec<FileMeta> {
    let mut result: Vec<FileMeta> = Vec::new();
    if root.as_os_str().is_empty() {
        return result;
    }
    let Ok(root_md) = fs::symlink_metadata(root) else {
        return result;
    };
    if !root_md.is_dir() || is_reparse(&root_md) {
        return result;
    }
    let cutoff = utc_now - Duration::days(limits.claude_max_age_days);
    let mut pending: Vec<(PathBuf, usize)> = vec![(root.to_path_buf(), 0)];
    while let Some((dir, depth)) = pending.pop() {
        if result.len() >= limits.max_files {
            break;
        }
        let Ok(md) = fs::symlink_metadata(&dir) else {
            continue;
        };
        if !md.is_dir() || is_reparse(&md) {
            continue;
        }
        let Ok(entries) = fs::read_dir(&dir) else {
            continue;
        };
        let mut files: Vec<FileMeta> = Vec::new();
        let mut subdirs: Vec<(String, PathBuf)> = Vec::new();
        for entry in entries.flatten() {
            let path = entry.path();
            let Ok(md) = fs::symlink_metadata(&path) else {
                continue;
            };
            if is_reparse(&md) {
                continue;
            }
            let name = path
                .file_name()
                .map(|n| n.to_string_lossy().into_owned())
                .unwrap_or_default();
            if md.is_dir() {
                if depth < limits.max_depth {
                    subdirs.push((name, path));
                }
            } else if md.is_file() {
                if !name.to_ascii_lowercase().ends_with(".jsonl") {
                    continue;
                }
                let len = md.len();
                if len == 0 {
                    continue;
                }
                let Ok(mtime_sys) = md.modified() else {
                    continue;
                };
                let mtime: DateTime<Utc> = mtime_sys.into();
                if claude && mtime < cutoff {
                    continue;
                }
                files.push(FileMeta {
                    path,
                    name,
                    len,
                    mtime,
                });
            }
        }
        // Prima i file modificati più di recente, così il limite privilegia i recenti.
        files.sort_by(|a, b| b.mtime.cmp(&a.mtime).then_with(|| a.name.cmp(&b.name)));
        for f in files {
            if result.len() >= limits.max_files {
                break;
            }
            result.push(f);
        }
        subdirs.sort_by(|a, b| a.0.cmp(&b.0));
        // Stack LIFO: i nomi più recenti (es. 2026/12/24) vengono visitati per primi.
        for (_, sd) in subdirs {
            pending.push((sd, depth + 1));
        }
    }
    result
}

// ------------------------------------------------------------------ lettura coda e parsing

/// Legge solo gli ultimi `max_bytes` del file; se parte a metà riga scarta la riga parziale.
fn read_tail(path: &Path, max_bytes: u64) -> Option<String> {
    let mut file = fs::File::open(path).ok()?;
    let length = file.metadata().ok()?.len();
    if length == 0 {
        return None;
    }
    let start = length.saturating_sub(max_bytes);
    let mut partial_start = false;
    if start > 0 {
        file.seek(SeekFrom::Start(start - 1)).ok()?;
        let mut prev = [0u8; 1];
        file.read_exact(&mut prev).ok()?;
        partial_start = prev[0] != b'\n';
    }
    file.seek(SeekFrom::Start(start)).ok()?;
    let remaining = (length - start).min(usize::MAX as u64) as usize;
    let mut buffer = vec![0u8; remaining];
    let mut read = 0usize;
    while read < buffer.len() {
        match file.read(&mut buffer[read..]) {
            Ok(0) => break,
            Ok(n) => read += n,
            Err(_) => return None,
        }
    }
    if read == 0 {
        return None;
    }
    let mut text = String::from_utf8_lossy(&buffer[..read]).into_owned();
    if partial_start {
        match text.find('\n') {
            Some(idx) => text = text[idx + 1..].to_string(),
            None => return Some(String::new()),
        }
    }
    Some(text)
}

/// Ultimo `total_token_usage.total_tokens` dell'evento `token_count` nella coda del file.
fn parse_codex_tail(text: &str) -> Option<f64> {
    let mut found = None;
    for line in text.lines() {
        if line.is_empty() || !line.contains("\"token_count\"") {
            continue;
        }
        let Ok(root) = serde_json::from_str::<Value>(line) else {
            continue;
        };
        if !root.is_object() {
            continue;
        }
        let Some(payload) = root.get("payload") else {
            continue;
        };
        if !payload.is_object() {
            continue;
        }
        if let Some(kind) = payload.get("type") {
            if kind.as_str() != Some("token_count") {
                continue;
            }
        }
        let Some(info) = payload.get("info") else {
            continue;
        };
        if !info.is_object() {
            continue;
        }
        let Some(total_usage) = info.get("total_token_usage") else {
            continue;
        };
        if !total_usage.is_object() {
            continue;
        }
        let Some(total) = total_usage.get("total_tokens").and_then(json_number) else {
            continue;
        };
        if !total.is_finite() || total < 0.0 {
            continue;
        }
        found = Some(total);
    }
    found
}

/// Somma input+output+cache_creation+cache_read dei messaggi assistant nella coda del file.
fn parse_claude_tail(text: &str) -> f64 {
    let mut total = 0.0;
    for line in text.lines() {
        if line.is_empty() || !line.contains("\"usage\"") {
            continue;
        }
        let Ok(root) = serde_json::from_str::<Value>(line) else {
            continue;
        };
        if !root.is_object() {
            continue;
        }
        let Some(message) = root.get("message") else {
            continue;
        };
        if !message.is_object() {
            continue;
        }
        let assistant = match message.get("role").and_then(Value::as_str) {
            Some(role) => role.eq_ignore_ascii_case("assistant"),
            None => match root.get("type").and_then(Value::as_str) {
                Some(kind) => kind.eq_ignore_ascii_case("assistant"),
                None => false,
            },
        };
        if !assistant {
            continue;
        }
        let Some(usage) = message.get("usage") else {
            continue;
        };
        if !usage.is_object() {
            continue;
        }
        let mut sum = 0.0;
        for field in CLAUDE_USAGE_FIELDS {
            if let Some(v) = usage.get(field).and_then(json_number) {
                if v.is_finite() && v > 0.0 {
                    sum += v;
                }
            }
        }
        if !sum.is_finite() {
            continue;
        }
        let next = total + sum;
        if !next.is_finite() {
            continue;
        }
        total = next;
    }
    total
}

// ------------------------------------------------------------------ utilità

fn resolve_profile(profile: Option<&Path>) -> Option<PathBuf> {
    match profile {
        Some(p) if !p.as_os_str().is_empty() && !p.to_string_lossy().trim().is_empty() => {
            Some(PathBuf::from(p.to_string_lossy().trim()))
        }
        _ => default_profile(),
    }
}

fn default_profile() -> Option<PathBuf> {
    std::env::var_os("USERPROFILE")
        .or_else(|| std::env::var_os("HOME"))
        .map(PathBuf::from)
        .filter(|p| !p.as_os_str().is_empty())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicU64, Ordering};
    use std::time::{Duration as StdDuration, SystemTime};

    static UNIQUE: AtomicU64 = AtomicU64::new(0);

    fn temp_root(tag: &str) -> PathBuf {
        let n = UNIQUE.fetch_add(1, Ordering::SeqCst);
        let dir =
            std::env::temp_dir().join(format!("hww-ai-scan-{tag}-{}-{n}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn write_file(path: &Path, content: &str) {
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent).unwrap();
        }
        fs::write(path, content).unwrap();
    }

    fn set_age_days(path: &Path, days_ago: f64) {
        let file = fs::OpenOptions::new().write(true).open(path).unwrap();
        let age = StdDuration::from_secs_f64(days_ago * 86400.0);
        file.set_modified(SystemTime::now() - age).unwrap();
    }

    fn codex_line(total: u64) -> String {
        format!(
            r#"{{"timestamp":"2026-09-18T10:00:00Z","type":"event_msg","payload":{{"type":"token_count","info":{{"total_token_usage":{{"total_tokens":{total}}}}}}}}}"#
        )
    }

    fn claude_line(input: u64, output: u64, cache_create: u64, cache_read: u64) -> String {
        format!(
            r#"{{"type":"assistant","message":{{"role":"assistant","usage":{{"input_tokens":{input},"output_tokens":{output},"cache_creation_input_tokens":{cache_create},"cache_read_input_tokens":{cache_read}}}}}}}"#
        )
    }

    #[test]
    fn scanner_codex_and_claude_fixtures_with_cache_and_pruning() {
        let root = temp_root("fixtures");
        let home = root.join("home");
        let codex_a = home.join(".codex/sessions/2026/09/18/rollout-a.jsonl");
        write_file(
            &codex_a,
            &format!(
                "{}\nnot json\n{}\n{}\n{}\n",
                codex_line(100),
                codex_line(250),
                r#"{"type":"event_msg","payload":{"type":"token_count","info":null}}"#,
                r#"{"type":"response_item","payload":{"type":"message","content":"token_count"}}"#
            ),
        );
        set_age_days(&codex_a, 1.0);
        let codex_b = home.join(".codex/sessions/2026/09/10/rollout-b.jsonl");
        write_file(
            &codex_b,
            &format!("{}\n{}\n", codex_line(40), codex_line(75)),
        );
        set_age_days(&codex_b, 10.0);
        let codex_c = home.join(".codex/sessions/2026/09/12/nested/rollout-c.jsonl");
        write_file(&codex_c, &format!("{}\n", codex_line(25)));
        set_age_days(&codex_c, 6.0);
        let codex_ignored = home.join(".codex/sessions/ignored.json");
        write_file(&codex_ignored, &format!("{}\n", codex_line(999)));
        let codex_txt = home.join(".codex/sessions/rollout.txt");
        write_file(&codex_txt, &format!("{}\n", codex_line(888)));

        let claude_a = home.join(".claude/projects/p1/session-a.jsonl");
        write_file(
            &claude_a,
            &format!(
                "{}\n{}\n{}\nriga non json\n{}\n{}\n",
                claude_line(100, 20, 5, 200),
                r#"{"type":"user","message":{"role":"user","usage":{"input_tokens":9999}}}"#,
                r#"{"type":"assistant","message":{"usage":{"input_tokens":50,"output_tokens":10}}}"#,
                r#"{"type":"assistant","message":{"role":"assistant","usage":{"input_tokens":"bad","output_tokens":5}}}"#,
                r#"{"type":"assistant","message":{"role":"assistant","usage":{"input_tokens":-100,"output_tokens":0}}}"#
            ),
        );
        set_age_days(&claude_a, 2.0);
        let claude_b = home.join(".claude/projects/p2/session-b.jsonl");
        write_file(&claude_b, &format!("{}\n", claude_line(1000, 100, 0, 0)));
        set_age_days(&claude_b, 29.0);
        let claude_old = home.join(".claude/projects/p2/old.jsonl");
        write_file(&claude_old, &format!("{}\n", claude_line(7777, 0, 0, 0)));
        set_age_days(&claude_old, 40.0);
        let claude_txt = home.join(".claude/projects/p2/note.txt");
        write_file(&claude_txt, &format!("{}\n", claude_line(5555, 0, 0, 0)));
        set_age_days(&claude_txt, 1.0);

        let scanner = LocalCliTokenScanner::new(Some(&home), None);
        assert_eq!(scanner.limits().max_files, 3000);
        assert_eq!(scanner.limits().max_bytes_per_file, 2 * 1024 * 1024);
        assert_eq!(scanner.limits().max_depth, 6);
        assert_eq!(scanner.limits().claude_max_age_days, 30);
        assert_eq!(scanner.limits().codex_week_days, 7);

        let (ct, cw, cl) = scanner.scan();
        assert!((ct - 350.0).abs() < 1e-9, "CodexTotal {ct}");
        assert!((cw - 275.0).abs() < 1e-9, "CodexWeek {cw}");
        assert!((cl - 1490.0).abs() < 1e-9, "ClaudeTotal {cl}");
        assert_eq!(scanner.cached_entries(), 5);

        // Seconda scansione senza modifiche: stessi valori (cache), cache stabile.
        let (ct2, cw2, cl2) = scanner.scan();
        assert!((ct2 - 350.0).abs() < 1e-9);
        assert!((cw2 - 275.0).abs() < 1e-9);
        assert!((cl2 - 1490.0).abs() < 1e-9);
        assert_eq!(scanner.cached_entries(), 5);

        // File Codex modificato (nuovo evento cumulativo): cache invalidata da lunghezza/mtime.
        {
            let mut f = fs::OpenOptions::new().append(true).open(&codex_a).unwrap();
            use std::io::Write;
            writeln!(f, "{}", codex_line(400)).unwrap();
        }
        set_age_days(&codex_a, 1.0);
        let (ct3, cw3, cl3) = scanner.scan();
        assert!((ct3 - 500.0).abs() < 1e-9, "CodexTotal dopo modifica {ct3}");
        assert!((cw3 - 425.0).abs() < 1e-9, "CodexWeek dopo modifica {cw3}");
        assert!((cl3 - 1490.0).abs() < 1e-9);

        // File Claude modificato: nuovo messaggio assistant.
        {
            let mut f = fs::OpenOptions::new().append(true).open(&claude_a).unwrap();
            use std::io::Write;
            writeln!(f, "{}", claude_line(10, 0, 0, 0)).unwrap();
        }
        set_age_days(&claude_a, 2.0);
        let (_, _, cl4) = scanner.scan();
        assert!(
            (cl4 - 1500.0).abs() < 1e-9,
            "ClaudeTotal dopo modifica {cl4}"
        );

        // Cancellazione: i totali diminuiscono e la cache viene potata.
        fs::remove_file(&codex_b).unwrap();
        fs::remove_file(&claude_b).unwrap();
        let (ct5, cw5, cl5) = scanner.scan();
        assert!(
            (ct5 - 425.0).abs() < 1e-9,
            "CodexTotal dopo cancellazione {ct5}"
        );
        assert!(
            (cw5 - 425.0).abs() < 1e-9,
            "CodexWeek dopo cancellazione {cw5}"
        );
        assert!(
            (cl5 - 400.0).abs() < 1e-9,
            "ClaudeTotal dopo cancellazione {cl5}"
        );
        assert_eq!(scanner.cached_entries(), 3);

        // File che diventa vecchio (>30 giorni per Claude): escluso e rimosso dalla cache.
        set_age_days(&claude_a, 31.0);
        let (_, _, cl6) = scanner.scan();
        assert!(
            cl6.abs() < 1e-12,
            "ClaudeTotal con unico file oltre 30 giorni {cl6}"
        );
        assert_eq!(scanner.cached_entries(), 2);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn scanner_depth_max_files_and_tail_budget() {
        let root = temp_root("limits");
        let home = root.join("home");
        write_file(
            &home.join(".codex/sessions/f0.jsonl"),
            &format!("{}\n", codex_line(1)),
        );
        write_file(
            &home.join(".codex/sessions/d1/f1.jsonl"),
            &format!("{}\n", codex_line(2)),
        );
        write_file(
            &home.join(".codex/sessions/d1/d2/f2.jsonl"),
            &format!("{}\n", codex_line(4)),
        );
        write_file(
            &home.join(".codex/sessions/d1/d2/d3/f3.jsonl"),
            &format!("{}\n", codex_line(8)),
        );
        write_file(
            &home.join(".claude/projects/p/c1.jsonl"),
            &format!("{}\n", claude_line(100, 0, 0, 0)),
        );
        write_file(
            &home.join(".claude/projects/p/q/r/c3.jsonl"),
            &format!("{}\n", claude_line(900, 0, 0, 0)),
        );
        let scanner = LocalCliTokenScanner::new(
            Some(&home),
            Some(LocalCliScanLimits {
                max_files: 100,
                max_depth: 2,
                ..Default::default()
            }),
        );
        let (ct, cw, cl) = scanner.scan();
        assert!((ct - 7.0).abs() < 1e-9, "Codex profondità 2: {ct}");
        assert!((cw - 7.0).abs() < 1e-9, "CodexWeek profondità 2: {cw}");
        assert!((cl - 100.0).abs() < 1e-9, "Claude profondità 2: {cl}");

        // MaxFiles = 2: privilegia i più recenti (mtime più alto).
        let root2 = temp_root("maxfiles");
        let home2 = root2.join("home");
        for (i, (age_min, codex, claude)) in
            [(4, 10, 100), (3, 20, 200), (2, 30, 300), (1, 40, 400)]
                .into_iter()
                .enumerate()
        {
            let cf = home2.join(format!(".codex/sessions/f{i}.jsonl"));
            write_file(&cf, &format!("{}\n", codex_line(codex)));
            set_age_days(&cf, age_min as f64 / 1440.0);
            let clf = home2.join(format!(".claude/projects/p/c{i}.jsonl"));
            write_file(&clf, &format!("{}\n", claude_line(claude, 0, 0, 0)));
            set_age_days(&clf, age_min as f64 / 1440.0);
        }
        let scanner2 = LocalCliTokenScanner::new(
            Some(&home2),
            Some(LocalCliScanLimits {
                max_files: 2,
                ..Default::default()
            }),
        );
        let (ct2, cw2, cl2) = scanner2.scan();
        assert!((ct2 - 70.0).abs() < 1e-9, "MaxFiles=2 Codex: {ct2}");
        assert!((cw2 - 70.0).abs() < 1e-9, "MaxFiles=2 CodexWeek: {cw2}");
        assert!((cl2 - 700.0).abs() < 1e-9, "MaxFiles=2 Claude: {cl2}");
        assert_eq!(scanner2.cached_entries(), 4);

        // Coda: con limite 1024 byte si legge solo l'ultimo evento/uso.
        let root3 = temp_root("tail");
        let home3 = root3.join("home");
        let pad = "x".repeat(900);
        let codex_last = home3.join(".codex/sessions/tail-last.jsonl");
        write_file(
            &codex_last,
            &format!("{}\n{pad}\n{pad}\n{}\n", codex_line(111), codex_line(222)),
        );
        let codex_start = home3.join(".codex/sessions/tail-start.jsonl");
        write_file(
            &codex_start,
            &format!("{}\n{pad}\n{pad}\n{pad}\n{pad}\n", codex_line(333)),
        );
        let claude_last = home3.join(".claude/projects/p/tail-last.jsonl");
        write_file(
            &claude_last,
            &format!(
                "{}\n{pad}\n{pad}\n{}\n",
                claude_line(500, 0, 0, 0),
                claude_line(700, 0, 0, 0)
            ),
        );
        let claude_start = home3.join(".claude/projects/p/tail-start.jsonl");
        write_file(
            &claude_start,
            &format!(
                "{}\n{pad}\n{pad}\n{pad}\n{pad}\n",
                claude_line(500, 0, 0, 0)
            ),
        );
        let scanner3 = LocalCliTokenScanner::new(
            Some(&home3),
            Some(LocalCliScanLimits {
                max_bytes_per_file: 1024,
                max_files: 100,
                ..Default::default()
            }),
        );
        let (ct3, cw3, cl3) = scanner3.scan();
        assert!((ct3 - 222.0).abs() < 1e-9, "Codex coda: {ct3}");
        assert!((cw3 - 222.0).abs() < 1e-9, "CodexWeek coda: {cw3}");
        assert!((cl3 - 700.0).abs() < 1e-9, "Claude coda: {cl3}");

        let _ = fs::remove_dir_all(&root);
        let _ = fs::remove_dir_all(&root2);
        let _ = fs::remove_dir_all(&root3);
    }

    #[test]
    fn scanner_missing_or_invalid_profile_returns_zero_without_panicking() {
        let root = temp_root("missing");
        let missing = root.join("non-esiste");
        let scanner = LocalCliTokenScanner::new(Some(&missing), None);
        assert_eq!(scanner.scan(), (0.0, 0.0, 0.0));
        assert_eq!(scanner.cached_entries(), 0);

        // Profilo che è un file, non una directory.
        let as_file = root.join("unfile.txt");
        write_file(&as_file, "x");
        let scanner_file = LocalCliTokenScanner::new(Some(&as_file), None);
        let (ct, cw, cl) = scanner_file.scan();
        assert!(ct.abs() < 1e-12 && cw.abs() < 1e-12 && cl.abs() < 1e-12);

        // Directory esistenti ma vuote.
        let empty = root.join("vuoto");
        fs::create_dir_all(empty.join(".codex/sessions")).unwrap();
        fs::create_dir_all(empty.join(".claude/projects")).unwrap();
        let scanner_empty = LocalCliTokenScanner::new(Some(&empty), None);
        assert_eq!(scanner_empty.scan(), (0.0, 0.0, 0.0));
        assert_eq!(scanner_empty.cached_entries(), 0);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn parsers_ignore_malformed_lines_and_non_assistant_messages() {
        let codex = format!(
            "{}\n{}\n{}\n{}\n",
            r#"{"payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":"15"}}}}"#,
            r#"{"payload":{"info":{"total_token_usage":{"total_tokens":7}}}}"#,
            r#"{"payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":-1}}}}"#,
            r#"{"payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":9}}}}"#
        );
        assert_eq!(parse_codex_tail(&codex), Some(9.0));
        assert_eq!(parse_codex_tail(""), None);

        let claude = [
            r#"{"type":"user","message":{"role":"user","usage":{"input_tokens":999}}}"#.to_string(),
            claude_line(10, 5, 1, 2),
            r#"{"type":"assistant","message":{"role":"assistant","usage":{"input_tokens":"NaN","output_tokens":3}}}"#.to_string(),
            r#"{"message":{"usage":{"input_tokens":100}}}"#.to_string(),
        ]
        .join("\n");
        assert!((parse_claude_tail(&claude) - 21.0).abs() < 1e-9);
        assert_eq!(parse_claude_tail(""), 0.0);
    }
}
