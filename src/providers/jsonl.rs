use chrono::{DateTime, Local, NaiveDate, Utc};
use serde::Deserialize;
use serde_json::Value;
use std::collections::{HashMap, HashSet};
use std::fs::{self, File};
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

const DISCOVERY: Duration = Duration::from_secs(5);
const MAX_FILES: usize = 512;
const MAX_DISCOVERY_ENTRIES: usize = 100_000;
const MAX_BYTES_PER_SAMPLE: u64 = 2 * 1024 * 1024;
const SAMPLE_BUDGET: u64 = 4 * 1024 * 1024;
const ACTIVE_SECONDS: i64 = 2 * 60;
const IDLE_SECONDS: i64 = 30 * 60;

#[derive(Default)]
pub struct Event {
    pub tokens: Option<u64>,
    pub model: Option<String>,
    pub at: Option<i64>,
    pub id: Option<String>,
    pub active: Option<bool>,
    pub cumulative: bool,
}
pub type Parser = fn(&[u8]) -> Event;

#[derive(Deserialize)]
#[serde(untagged)]
pub enum TimeValue {
    Number(i64),
    Text(String),
}
pub fn timestamp(v: Option<&TimeValue>) -> Option<i64> {
    match v? {
        TimeValue::Number(n) => Some(if *n > 10_000_000_000 { *n / 1000 } else { *n }),
        TimeValue::Text(s) => DateTime::parse_from_rfc3339(s).ok().map(|d| d.timestamp()),
    }
}

#[derive(Default)]
struct Cursor {
    offset: u64,
    pending: Vec<u8>,
}
#[derive(Default)]
struct FileState {
    cursor: Cursor,
    modified: i64,
    size: u64,
    last_event: i64,
    model: Option<String>,
    active: bool,
    activity_known: bool,
}

pub struct JsonlProvider {
    id: &'static str,
    name: &'static str,
    root: PathBuf,
    files: HashMap<PathBuf, FileState>,
    seen: HashSet<String>,
    cumulative: HashMap<String, u64>,
    tokens: u64,
    usage_seen: bool,
    incomplete: bool,
    model: Option<String>,
    last_discovery: Option<SystemTime>,
    day: NaiveDate,
}

impl JsonlProvider {
    pub fn new(id: &'static str, name: &'static str, root: PathBuf) -> Self {
        Self {
            id,
            name,
            root,
            files: HashMap::new(),
            seen: HashSet::new(),
            cumulative: HashMap::new(),
            tokens: 0,
            usage_seen: false,
            incomplete: false,
            model: None,
            last_discovery: None,
            day: Local::now().date_naive(),
        }
    }

    pub fn sample(&mut self, parser: Parser) -> Value {
        let now = Local::now().timestamp();
        let today = Local::now().date_naive();
        if today != self.day {
            self.day = today;
            self.tokens = 0;
            self.usage_seen = false;
            self.incomplete = false;
            self.seen.clear();
            self.cumulative.clear();
            self.files.clear();
            self.last_discovery = None;
        }
        let mut discovered = false;
        if !self
            .last_discovery
            .is_some_and(|t| SystemTime::now().duration_since(t).unwrap_or_default() < DISCOVERY)
        {
            discovered = true;
            self.last_discovery = Some(SystemTime::now());
            self.incomplete = false;
            let mut found = Vec::new();
            let mut visits = 0usize;
            let mut scan_partial = false;
            collect(
                &self.root,
                0,
                &mut found,
                self.id,
                today,
                &mut visits,
                &mut scan_partial,
            );
            found.sort_by_key(|(p, _, _, ns)| (std::cmp::Reverse(*ns), p.clone()));
            if found.len() > MAX_FILES {
                scan_partial = true;
            }
            self.incomplete = scan_partial;
            found.truncate(MAX_FILES);
            let present = found
                .iter()
                .map(|(p, _, _, _)| p.clone())
                .collect::<std::collections::HashSet<_>>();
            self.files.retain(|path, _| present.contains(path));
            let mut budget = SAMPLE_BUDGET;
            for (path, modified, size, _) in found {
                if !self.files.contains_key(&path) {
                    // Begin at byte zero, then catch up in bounded chunks while marking
                    // the measured total partial until the current file end is reached.
                    let mut state = FileState {
                        cursor: Cursor::default(),
                        modified,
                        size,
                        last_event: modified,
                        ..FileState::default()
                    };
                    let amount = size.min(MAX_BYTES_PER_SAMPLE).min(budget);
                    if size > amount {
                        self.incomplete = true;
                    }
                    budget = budget.saturating_sub(amount);
                    read_file(
                        &path,
                        &mut state,
                        amount,
                        parser,
                        now,
                        today,
                        &mut self.tokens,
                        &mut self.usage_seen,
                        &mut self.incomplete,
                        &mut self.seen,
                        &mut self.cumulative,
                    );
                    self.files.insert(path, state);
                } else if let Some(state) = self.files.get_mut(&path) {
                    let old_modified = state.modified;
                    state.modified = modified;
                    if size < state.cursor.offset
                        || (size == state.size && modified != old_modified)
                    {
                        state.cursor = Cursor::default();
                        state.size = 0;
                    }
                    if size > state.cursor.offset && budget > 0 {
                        let amount = (size - state.cursor.offset)
                            .min(MAX_BYTES_PER_SAMPLE)
                            .min(budget);
                        if size - state.cursor.offset > amount {
                            self.incomplete = true;
                        }
                        budget = budget.saturating_sub(amount);
                        read_file(
                            &path,
                            state,
                            amount,
                            parser,
                            now,
                            today,
                            &mut self.tokens,
                            &mut self.usage_seen,
                            &mut self.incomplete,
                            &mut self.seen,
                            &mut self.cumulative,
                        );
                    }
                    state.size = size;
                }
            }
        }
        // Continue bounded catch-up every sample. This makes large active logs
        // converge without repeatedly rescanning or reparsing their prefixes.
        let mut budget = SAMPLE_BUDGET;
        for (path, state) in self.files.iter_mut() {
            if discovered {
                break;
            }
            if budget == 0 {
                self.incomplete = true;
                break;
            }
            if let Ok(meta) = fs::metadata(path) {
                let size = meta.len();
                if size < state.cursor.offset
                    || (size == state.size
                        && meta.modified().ok().map(|m| {
                            m.duration_since(UNIX_EPOCH).unwrap_or_default().as_secs() as i64
                        }) != Some(state.modified))
                {
                    state.cursor = Cursor::default();
                }
                if size > state.cursor.offset {
                    let amount = (size - state.cursor.offset)
                        .min(MAX_BYTES_PER_SAMPLE)
                        .min(budget);
                    if size - state.cursor.offset > amount {
                        self.incomplete = true;
                    }
                    budget = budget.saturating_sub(amount);
                    read_file(
                        path,
                        state,
                        amount,
                        parser,
                        now,
                        today,
                        &mut self.tokens,
                        &mut self.usage_seen,
                        &mut self.incomplete,
                        &mut self.seen,
                        &mut self.cumulative,
                    );
                }
                state.size = size;
                state.modified = meta
                    .modified()
                    .unwrap_or(UNIX_EPOCH)
                    .duration_since(UNIX_EPOCH)
                    .unwrap_or_default()
                    .as_secs() as i64;
            }
        }
        self.incomplete |= self
            .files
            .values()
            .any(|s| s.cursor.offset < s.size || !s.cursor.pending.is_empty());
        let mut active = 0usize;
        let mut known = 0usize;
        let mut latest = 0i64;
        for state in self.files.values() {
            if now.saturating_sub(state.last_event) <= IDLE_SECONDS {
                known += 1;
            }
            if state.active && now.saturating_sub(state.last_event) <= ACTIVE_SECONDS {
                active += 1;
            }
            if state.last_event > latest {
                latest = state.last_event;
                if state.model.is_some() {
                    self.model = state.model.clone();
                }
            }
        }
        let root_exists = self.root.is_dir();
        let activity_known = self.files.values().any(|state| state.activity_known);
        let status = if !root_exists {
            "Local session directory unavailable"
        } else if active > 0 {
            "Active"
        } else if activity_known && known > 0 {
            "Idle"
        } else if known > 0 {
            "Recent local session"
        } else if self.usage_seen {
            "No recent session"
        } else {
            "No local usage data"
        };
        serde_json::json!({"id":self.id,"name":self.name,"available":root_exists,"status":status,
            "tokens_today": if self.usage_seen { Some(self.tokens) } else { None }, "tokens_partial": self.incomplete,
            "active_count": if activity_known { Some(active) } else { None }, "model":self.model})
    }
}

fn read_file(
    path: &Path,
    state: &mut FileState,
    amount: u64,
    parser: Parser,
    now: i64,
    today: NaiveDate,
    tokens: &mut u64,
    usage_seen: &mut bool,
    incomplete: &mut bool,
    seen: &mut HashSet<String>,
    cumulative: &mut HashMap<String, u64>,
) {
    if amount == 0 {
        return;
    }
    let Ok(mut file) = File::open(path) else {
        *incomplete = true;
        return;
    };
    if file.seek(SeekFrom::Start(state.cursor.offset)).is_err() {
        *incomplete = true;
        return;
    }
    let mut bytes = vec![0; amount as usize];
    let Ok(count) = file.read(&mut bytes) else {
        *incomplete = true;
        return;
    };
    bytes.truncate(count);
    state.cursor.offset += count as u64;
    state.cursor.pending.extend_from_slice(&bytes);
    let mut consumed = 0;
    for (i, byte) in state.cursor.pending.iter().enumerate() {
        if *byte != b'\n' {
            continue;
        }
        let line = &state.cursor.pending[consumed..i];
        consumed = i + 1;
        let event = parser(line);
        if let Some(at) = event.at {
            if (now - at).abs() <= 60 * 60 * 24 * 366 {
                state.last_event = at;
                if let Some(active) = event.active {
                    state.active = active;
                    state.activity_known = true;
                }
                if event.model.is_some() {
                    state.model = event.model.clone();
                }
            }
            if DateTime::<Utc>::from_timestamp(at, 0)
                .map(|d| d.with_timezone(&Local).date_naive() == today)
                .unwrap_or(false)
            {
                if let Some(amount) = event.tokens {
                    *usage_seen = true;
                    let delta = if event.cumulative {
                        let id = event.id.unwrap_or_else(|| {
                            format!("{}:{:016x}", path.display(), line_hash(line))
                        });
                        let previous = seen_cumulative(cumulative, id, amount);
                        amount.saturating_sub(previous)
                    } else {
                        let identity = event.id.unwrap_or_else(|| {
                            format!("{}:{:016x}", path.display(), line_hash(line))
                        });
                        if seen.insert(identity) {
                            amount
                        } else {
                            0
                        }
                    };
                    if delta > 0 {
                        *tokens = tokens.saturating_add(delta);
                    }
                }
            }
        } else if let Some(active) = event.active {
            state.active = active;
            state.activity_known = true;
            if active {
                state.last_event = state.last_event.max(state.modified);
            }
        }
    }
    if consumed > 0 {
        state.cursor.pending.drain(..consumed);
    }
    if state.cursor.pending.len() > 1024 * 1024 {
        state.cursor.pending.clear();
        *incomplete = true;
    }
}

fn seen_cumulative(values: &mut HashMap<String, u64>, id: String, amount: u64) -> u64 {
    let previous = values.get(&id).copied().unwrap_or(0);
    if amount > previous {
        values.insert(id, amount);
        previous
    } else {
        amount
    }
}

fn collect(
    root: &Path,
    depth: usize,
    out: &mut Vec<(PathBuf, i64, u64, u128)>,
    provider: &str,
    today: NaiveDate,
    visits: &mut usize,
    partial: &mut bool,
) {
    if depth > 7 || *visits >= MAX_DISCOVERY_ENTRIES {
        *partial = true;
        return;
    }
    let Ok(entries) = fs::read_dir(root) else {
        if root.exists() {
            *partial = true;
        }
        return;
    };
    for entry in entries.flatten() {
        *visits += 1;
        if *visits > MAX_DISCOVERY_ENTRIES {
            *partial = true;
            return;
        }
        let path = entry.path();
        let Ok(file_type) = entry.file_type() else {
            continue;
        };
        if file_type.is_symlink() || is_reparse(&entry) {
            continue;
        }
        let Ok(meta) = entry.metadata() else {
            continue;
        };
        let relevant = match provider {
            // Copilot CLI has one authoritative event stream per session.
            "copilot" => path.file_name().and_then(|s| s.to_str()) == Some("events.jsonl"),
            // Cursor transcript usage exists only in agent-transcripts trees.
            "cursor"
                if path
                    .extension()
                    .is_some_and(|ext| ext.eq_ignore_ascii_case("jsonl")) =>
            {
                path.components()
                    .any(|c| c.as_os_str() == "agent-transcripts")
            }
            _ => path
                .extension()
                .is_some_and(|ext| ext.eq_ignore_ascii_case("jsonl")),
        };
        if meta.is_dir() {
            collect(&path, depth + 1, out, provider, today, visits, partial);
        } else if relevant {
            let modified = meta
                .modified()
                .unwrap_or(UNIX_EPOCH)
                .duration_since(UNIX_EPOCH)
                .unwrap_or_default()
                .as_secs() as i64;
            if DateTime::<Utc>::from_timestamp(modified, 0)
                .map(|d| d.with_timezone(&Local).date_naive() == today)
                .unwrap_or(false)
            {
                let precise = meta
                    .modified()
                    .ok()
                    .and_then(|m| m.duration_since(UNIX_EPOCH).ok())
                    .map(|d| d.as_nanos())
                    .unwrap_or_else(|| {
                        *partial = true;
                        0
                    });
                out.push((path, modified, meta.len(), precise));
            }
        }
    }
}

#[cfg(windows)]
fn is_reparse(entry: &fs::DirEntry) -> bool {
    use std::os::windows::fs::MetadataExt;
    entry
        .metadata()
        .map(|m| m.file_attributes() & 0x400 != 0)
        .unwrap_or(true)
}
#[cfg(not(windows))]
fn is_reparse(_: &fs::DirEntry) -> bool {
    false
}

fn line_hash(line: &[u8]) -> u64 {
    use std::hash::{Hash, Hasher};
    let mut h = std::collections::hash_map::DefaultHasher::new();
    line.hash(&mut h);
    h.finish()
}

#[cfg(test)]
mod tests {
    use super::*;
    use chrono::SecondsFormat;
    use std::io::Write;

    fn temp(name: &str) -> PathBuf {
        let p = std::env::temp_dir().join(format!(
            "bettermonitor-{name}-{}-{}",
            std::process::id(),
            Local::now().timestamp_nanos_opt().unwrap_or_default()
        ));
        fs::create_dir_all(&p).unwrap();
        p
    }
    fn fixture(raw: &[u8]) -> Event {
        #[derive(Deserialize)]
        struct Row {
            usage: Option<u64>,
            model: Option<String>,
            date: Option<TimeValue>,
            id: Option<String>,
        }
        let Ok(v) = serde_json::from_slice::<Row>(raw) else {
            return Event::default();
        };
        Event {
            tokens: v.usage,
            model: v.model,
            at: timestamp(v.date.as_ref()),
            id: v.id,
            active: Some(true),
            cumulative: true,
        }
    }

    #[test]
    fn scans_only_provider_layout_and_deduplicates_session_events() {
        let root = temp("cursor-path");
        let transcript = root.join("project/agent-transcripts/session-a/a.jsonl");
        let ignored = root.join("project/other.jsonl");
        fs::create_dir_all(transcript.parent().unwrap()).unwrap();
        let date = Local::now().to_rfc3339_opts(SecondsFormat::Secs, true);
        let line=format!("{{\"id\":\"turn-1\",\"date\":\"{date}\",\"usage\":5,\"model\":\"cursor-model\",\"content\":\"PRIVATE\"}}\n");
        fs::write(&transcript, &line).unwrap();
        fs::write(&ignored, line).unwrap();
        let mut p = JsonlProvider::new("cursor", "Cursor", root.clone());
        let row = p.sample(fixture);
        assert_eq!(row["tokens_today"], 5);
        assert_eq!(row["model"], "cursor-model");
        assert!(!row.to_string().contains("PRIVATE"));
        let b = root.join("project/agent-transcripts/session-b/b.jsonl");
        fs::create_dir_all(b.parent().unwrap()).unwrap();
        fs::write(
            &b,
            format!("{{\"id\":\"turn-1\",\"date\":\"{date}\",\"usage\":5}}\n"),
        )
        .unwrap();
        p.last_discovery = None;
        let row = p.sample(fixture);
        assert_eq!(row["tokens_today"], 5);
        let _ = fs::remove_dir_all(root);
    }

    #[test]
    fn holds_partial_jsonl_record_until_newline_then_counts_once() {
        let root = temp("partial-line");
        let file = root.join("session.jsonl");
        let date = Local::now().to_rfc3339_opts(SecondsFormat::Secs, true);
        let raw = format!("{{\"id\":\"m1\",\"date\":\"{date}\",\"usage\":7}}");
        fs::write(&file, &raw).unwrap();
        let mut p = JsonlProvider::new("claude", "Claude Code", root.clone());
        let row = p.sample(fixture);
        assert_eq!(row["tokens_today"], Value::Null);
        let mut f = fs::OpenOptions::new().append(true).open(&file).unwrap();
        f.write_all(b"\n").unwrap();
        drop(f);
        let row = p.sample(fixture);
        assert_eq!(row["tokens_today"], 7);
        let _ = fs::remove_dir_all(root);
    }

    #[test]
    fn newest_today_file_survives_candidate_cap_and_is_marked_partial() {
        let root = temp("many-sessions");
        for n in 0..520 {
            let dir = root.join(format!("history-{n:04}"));
            fs::create_dir_all(&dir).unwrap();
            fs::write(dir.join("chat.jsonl"), b"{}\n").unwrap();
        }
        let date = Local::now().to_rfc3339_opts(SecondsFormat::Secs, true);
        fs::write(
            root.join("zzz-active.jsonl"),
            format!("{{\"id\":\"current\",\"date\":\"{date}\",\"usage\":9}}\n"),
        )
        .unwrap();
        let mut p = JsonlProvider::new("claude", "Claude Code", root.clone());
        let row = p.sample(fixture);
        assert_eq!(row["tokens_today"], 9);
        assert_eq!(row["tokens_partial"], true);
        let _ = fs::remove_dir_all(root);
    }
}
