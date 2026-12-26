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
    discarding: bool,
}
#[derive(Default)]
struct FileState {
    cursor: Cursor,
    modified: i64,
    modified_ns: u128,
    size: u64,
    last_event: i64,
    model: Option<String>,
    active: bool,
    activity_known: bool,
    stream_id: Option<String>,
    anonymous_today: u64,
    skipped_record: bool,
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
            // Only keep the last cumulative identity for each stream across
            // midnight. Historical message IDs would otherwise grow without bound.
            let mut retained = HashSet::new();
            for (path, state) in &mut self.files {
                state.anonymous_today = 0;
                state.skipped_record = false;
                if let Some(id) = &state.stream_id {
                    retained.insert(id.clone());
                } else if self.id == "copilot" {
                    retained.insert(format!("stream:{}", path.display()));
                }
            }
            self.cumulative.retain(|id, _| retained.contains(id));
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
                self,
                now,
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
            for (path, modified, size, modified_ns) in found {
                if !self.files.contains_key(&path) {
                    // Begin at byte zero, then catch up in bounded chunks while marking
                    // the measured total partial until the current file end is reached.
                    let mut state = FileState {
                        cursor: Cursor::default(),
                        modified,
                        modified_ns,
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
                        self.id,
                    );
                    self.files.insert(path, state);
                } else if let Some(state) = self.files.get_mut(&path) {
                    if size < state.cursor.offset
                        || (size == state.size && modified_ns != state.modified_ns)
                    {
                        *state = FileState::default();
                    }
                    state.modified = modified;
                    state.modified_ns = modified_ns;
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
                            self.id,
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
                let modified = meta
                    .modified()
                    .unwrap_or(UNIX_EPOCH)
                    .duration_since(UNIX_EPOCH)
                    .unwrap_or_default();
                if size < state.cursor.offset
                    || (size == state.size && modified.as_nanos() != state.modified_ns)
                {
                    *state = FileState::default();
                }
                state.modified_ns = modified.as_nanos();
                state.modified = modified.as_secs() as i64;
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
                        self.id,
                    );
                }
                state.size = size;
            }
        }
        self.incomplete |= self.files.values().any(|s| {
            s.cursor.offset < s.size
                || !s.cursor.pending.is_empty()
                || s.skipped_record
                || s.cursor.discarding
        });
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
    provider: &str,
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
    // Never treat the suffix of an oversized record as a separate event.
    // Keep only a partial line between samples, not the entire read buffer.
    let mut pending = std::mem::take(&mut state.cursor.pending);
    let data = if pending.is_empty() {
        bytes.as_slice()
    } else {
        pending.extend_from_slice(&bytes);
        pending.as_slice()
    };
    for part in data.split_inclusive(|byte| *byte == b'\n') {
        if state.cursor.discarding {
            state.cursor.discarding = !part.ends_with(b"\n");
            continue;
        }
        let Some(line) = part.strip_suffix(b"\n") else {
            if part.len() <= MAX_BYTES_PER_SAMPLE as usize {
                state.cursor.pending = part.to_vec();
            } else {
                state.cursor.discarding = true;
                state.skipped_record = true;
            }
            continue;
        };
        if line.len() > MAX_BYTES_PER_SAMPLE as usize {
            state.skipped_record = true;
            continue;
        }
        let event = parser(line);
        if let Some(at) = event.at {
            if at > now.saturating_add(ACTIVE_SECONDS) {
                continue;
            }
            if now.abs_diff(at) <= 60 * 60 * 24 * 366 {
                state.last_event = at;
                if let Some(active) = event.active {
                    state.active = active;
                    state.activity_known = true;
                }
                if event.model.is_some() {
                    state.model = event.model.clone();
                }
            }
            let is_today = DateTime::<Utc>::from_timestamp(at, 0)
                .map(|d| d.with_timezone(&Local).date_naive() == today)
                .unwrap_or(false);
            if let Some(amount) = event.tokens {
                if event.cumulative {
                    // Older Copilot shutdown records may omit their session ID.
                    // Keep explicit session IDs distinct across replayed or moved logs.
                    let id = if provider == "copilot" {
                        if let Some(id) = event.id.filter(|id| !id.is_empty()) {
                            if state.stream_id.is_none() {
                                if let Some(baseline) =
                                    cumulative.remove(&format!("stream:{}", path.display()))
                                {
                                    // Remove just the overlap. An anonymous snapshot
                                    // may already exceed the last explicit high-water mark.
                                    let existing = cumulative.get(&id).copied().unwrap_or_default();
                                    let fresh = baseline.saturating_sub(existing);
                                    *tokens = tokens.saturating_sub(
                                        state.anonymous_today.saturating_sub(fresh),
                                    );
                                    state.anonymous_today = 0;
                                    seen_cumulative(cumulative, id.clone(), baseline);
                                }
                            }
                            state.stream_id = Some(id);
                        }
                        state
                            .stream_id
                            .clone()
                            .unwrap_or_else(|| format!("stream:{}", path.display()))
                    } else {
                        event.id.unwrap_or_else(|| {
                            format!("{}:{:016x}", path.display(), line_hash(line))
                        })
                    };
                    if provider != "copilot" {
                        state.stream_id = Some(id.clone());
                    }
                    let previous = seen_cumulative(cumulative, id, amount);
                    if is_today {
                        *usage_seen = true;
                        let added = amount.saturating_sub(previous);
                        *tokens = tokens.saturating_add(added);
                        if state.stream_id.is_none() {
                            state.anonymous_today = state.anonymous_today.saturating_add(added);
                        }
                    }
                } else if is_today {
                    *usage_seen = true;
                    let identity = event
                        .id
                        .unwrap_or_else(|| format!("{}:{:016x}", path.display(), line_hash(line)));
                    if seen.insert(identity) {
                        *tokens = tokens.saturating_add(amount);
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
    provider: &JsonlProvider,
    now: i64,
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
        let relevant = match provider.id {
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
            collect(&path, depth + 1, out, provider, now, visits, partial);
        } else if relevant {
            let modified = meta
                .modified()
                .unwrap_or(UNIX_EPOCH)
                .duration_since(UNIX_EPOCH)
                .unwrap_or_default()
                .as_secs() as i64;
            // Windows can retain yesterday's last-write time until the writer
            // closes. Follow our existing streams inside the same filtered scan.
            let resumed = provider.files.get(&path).is_some_and(|s| {
                meta.len() != s.cursor.offset || now.saturating_sub(s.last_event) <= IDLE_SECONDS
            });
            if resumed
                || DateTime::<Utc>::from_timestamp(modified, 0)
                    .map(|d| d.with_timezone(&Local).date_naive() == provider.day)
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
    fn large_record_suffix_is_not_a_new_event_and_allocations_are_released() {
        let root = temp("oversized-suffix");
        let file = root.join("session.jsonl");
        let date = Local::now().to_rfc3339();
        let mut bytes = vec![b'x'; MAX_BYTES_PER_SAMPLE as usize];
        bytes.extend_from_slice(format!("{{\"id\":\"fake\",\"date\":\"{date}\",\"usage\":100}}\n{{\"id\":\"real\",\"date\":\"{date}\",\"usage\":7}}\n").as_bytes());
        fs::write(&file, bytes).unwrap();
        let mut p = JsonlProvider::new("claude", "Claude Code", root.clone());
        p.sample(fixture);
        let row = p.sample(fixture);
        assert_eq!(row["tokens_today"], 7);
        assert_eq!(p.files[&file].cursor.pending.capacity(), 0);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn truncation_and_replacement_end_activity_without_losing_daily_usage() {
        let root = temp("replace-active");
        let file = root.join("session.jsonl");
        let date = Local::now().to_rfc3339();
        fs::write(
            &file,
            format!("{{\"id\":\"a\",\"date\":\"{date}\",\"usage\":11}}\n"),
        )
        .unwrap();
        let mut p = JsonlProvider::new("claude", "Claude Code", root.clone());
        assert_eq!(p.sample(fixture)["active_count"], 1);
        fs::write(&file, "").unwrap();
        let row = p.sample(fixture);
        assert_ne!(row["active_count"], 1);
        assert_eq!(row["tokens_today"], 11);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn extreme_timestamp_cannot_overflow_age_or_keep_a_future_agent_running() {
        let root = temp("extreme-timestamp");
        let file = root.join("session.jsonl");
        fs::write(
            &file,
            format!(
                "{{\"date\":{}}}\n{{\"date\":{}}}\n",
                i64::MIN,
                Local::now().timestamp() + 86400
            ),
        )
        .unwrap();
        let mut p = JsonlProvider::new("claude", "Claude Code", root.clone());
        assert_ne!(p.sample(fixture)["active_count"], 1);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn different_explicit_session_ids_and_replayed_streams_are_counted_once() {
        let root = temp("explicit-source-ids");
        let file = root.join("events.jsonl");
        let when = Local::now().to_rfc3339();
        let row = |id: &str, usage: u64| {
            format!("{{\"id\":\"{id}\",\"date\":\"{when}\",\"usage\":{usage}}}\n")
        };
        fs::write(&file, row("session-a", 100) + &row("session-b", 50)).unwrap();
        let mut p = JsonlProvider::new("copilot", "Copilot", root.clone());
        assert_eq!(p.sample(fixture)["tokens_today"], 150);
        fs::create_dir(root.join("copy")).unwrap();
        fs::copy(&file, root.join("copy/events.jsonl")).unwrap();
        p.last_discovery = None;
        assert_eq!(p.sample(fixture)["tokens_today"], 150);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn anonymous_copilot_snapshot_replay_deduplicates_after_explicit_id() {
        let root = temp("anonymous-copilot-replay");
        let when = Local::now().to_rfc3339();
        let anonymous = format!("{{\"date\":\"{when}\",\"usage\":100}}\n");
        let explicit = format!("{{\"id\":\"s1\",\"date\":\"{when}\",\"usage\":120}}\n");
        let original = root.join("events.jsonl");
        fs::write(&original, format!("{anonymous}{explicit}")).unwrap();
        let mut p = JsonlProvider::new("copilot", "Copilot", root.clone());
        assert_eq!(p.sample(fixture)["tokens_today"], 120);

        let copy = root.join("copy/events.jsonl");
        fs::create_dir_all(copy.parent().unwrap()).unwrap();
        fs::copy(&original, &copy).unwrap();
        p.last_discovery = None;
        assert_eq!(p.sample(fixture)["tokens_today"], 120);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn tracked_stream_with_yesterdays_mtime_is_read_after_day_rollover() {
        let root = temp("midnight-stream");
        let file = root.join("session.jsonl");
        let yesterday = (Local::now() - chrono::Duration::days(1)).to_rfc3339();
        let today = Local::now().to_rfc3339();
        fs::write(
            &file,
            format!("{{\"id\":\"before\",\"date\":\"{yesterday}\",\"usage\":5}}\n"),
        )
        .unwrap();
        let mut p = JsonlProvider::new("claude", "Claude Code", root.clone());
        p.sample(fixture);
        let mut f = fs::OpenOptions::new().append(true).open(&file).unwrap();
        writeln!(f, "{{\"id\":\"after\",\"date\":\"{today}\",\"usage\":7}}").unwrap();
        drop(f);
        let old_time = std::time::SystemTime::now() - Duration::from_secs(2 * 24 * 60 * 60);
        File::options()
            .write(true)
            .open(&file)
            .unwrap()
            .set_modified(old_time)
            .unwrap();
        p.day = Local::now().date_naive() - chrono::Duration::days(1);
        p.last_discovery = None;
        assert_eq!(p.sample(fixture)["tokens_today"], 7);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn same_length_rewrite_in_the_same_second_updates_the_active_model() {
        let root = temp("same-second");
        let path = root.join("session.jsonl");
        let now = Local::now();
        let base = UNIX_EPOCH + Duration::from_secs(now.timestamp() as u64);
        let write = |model: &str, millis| {
            fs::write(
                &path,
                format!(
                    "{{\"date\":\"{}\",\"model\":\"{model}\"}}\n",
                    now.to_rfc3339()
                ),
            )
            .unwrap();
            File::options()
                .write(true)
                .open(&path)
                .unwrap()
                .set_modified(base + Duration::from_millis(millis))
                .unwrap();
        };
        write("old", 100);
        let mut p = JsonlProvider::new("cursor-test", "Fixture", root.clone());
        assert_eq!(p.sample(fixture)["model"], "old");
        write("new", 700);
        assert_eq!(p.sample(fixture)["model"], "new");
        fs::remove_dir_all(root).unwrap();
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
