//! Read-only Codex Desktop session and quota monitor.
//!
//! This module deliberately reads only metadata fields from Codex's JSONL
//! session files. Message bodies, prompt text, tool arguments, and model output
//! are never copied into monitor state or returned to the caller.

use chrono::{DateTime, Local, TimeZone};
use serde::Deserialize;
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet, VecDeque};
use std::fs::{self, File};
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

mod metadata;
use metadata::ThreadMeta;

const DISCOVERY_INTERVAL: Duration = Duration::from_secs(5);
const STARTUP_WINDOW: Duration = Duration::from_secs(10 * 60);
const ACTIVE_WINDOW: Duration = Duration::from_secs(6 * 60);
const COLD_HISTORY_FILES: usize = 8;
const QUOTA_HISTORY_WINDOW: Duration = Duration::from_secs(7 * 24 * 60 * 60);
const QUOTA_HISTORY_TAIL_BYTES: u64 = 64 * 1024;
const STARTUP_TAIL_BYTES: u64 = 512 * 1024;
const TURN_RECOVERY_TAIL_BYTES: u64 = 8 * 1024 * 1024;
const MAX_BYTES_PER_FILE_SAMPLE: u64 = 1024 * 1024;
const MAX_HISTORY: usize = 120;
const MAX_DAILY_COLD_FILES: usize = 64;

#[derive(Clone, Debug, Default)]
struct QuotaWindow {
    used_pct: f64,
    reset_at: i64,
    window_minutes: i64,
    estimated_reset: bool,
}

#[derive(Clone, Debug, Default)]
struct Cursor {
    offset: u64,
    pending: Vec<u8>,
}

#[derive(Clone, Debug, Default)]
struct Session {
    path: PathBuf,
    cursor: Cursor,
    title: Option<String>,
    model: Option<String>,
    effort: Option<String>,
    parent_thread_id: Option<String>,
    agent_nickname: Option<String>,
    running: bool,
    last_event_at: i64,
    last_file_modified: i64,
    file_len: u64,
    needs_read: bool,
    seen_start: bool,
    turn_id: Option<String>,
    activity_at: Option<i64>,
}

#[derive(Clone, Debug)]
struct QuotaObservation {
    at: i64,
    used_pct: f64,
    reset_at: i64,
    window_minutes: i64,
}

#[derive(Debug, Deserialize)]
struct Record {
    #[serde(rename = "type")]
    kind: Option<String>,
    timestamp: Option<String>,
    payload: Option<RecordPayload>,
}

#[derive(Debug, Deserialize)]
struct RecordPayload {
    #[serde(rename = "type")]
    kind: Option<String>,
    parent_thread_id: Option<String>,
    agent_nickname: Option<String>,
    model: Option<String>,
    effort: Option<String>,
    turn_id: Option<String>,
    response_id: Option<String>,
    usage: Option<Usage>,
    rate_limits: Option<RateLimits>,
}

#[derive(Debug, Deserialize)]
struct RateLimits {
    limit_id: Option<String>,
    plan_type: Option<String>,
    primary: Option<RawQuotaWindow>,
    secondary: Option<RawQuotaWindow>,
}

#[derive(Debug, Deserialize)]
struct RawQuotaWindow {
    used_percent: Option<f64>,
    window_minutes: Option<i64>,
    resets_at: Option<i64>,
}

#[derive(Debug, Deserialize)]
struct Usage {
    input_tokens: Option<u64>,
    cached_input_tokens: Option<u64>,
    cache_write_input_tokens: Option<u64>,
    output_tokens: Option<u64>,
}

/// Incrementally samples local Codex Desktop metadata.
pub struct CodexMonitor {
    home: PathBuf,
    sessions_root: PathBuf,
    sessions: HashMap<String, Session>,
    primary: Option<QuotaWindow>,
    secondary: Option<QuotaWindow>,
    plan: Option<String>,
    quota_observed_at: Option<i64>,
    history: VecDeque<(i64, f64)>,
    quota_observations: VecDeque<QuotaObservation>,
    cost_today_usd: Option<f64>,
    cost_partial: bool,
    cost_response_ids: HashSet<String>,
    cost_date: Option<chrono::NaiveDate>,
    daily_scan_partial: bool,
    last_discovery: Option<SystemTime>,
    history_file_stamps: HashMap<PathBuf, (SystemTime, u64)>,
    tail_activity: HashMap<PathBuf, i64>,
    metadata_cache: HashMap<String, ThreadMeta>,
    last_metadata_lookup: Option<SystemTime>,
    observed_at: Option<i64>,
}

impl Default for CodexMonitor {
    fn default() -> Self {
        Self::new()
    }
}

impl CodexMonitor {
    pub fn new() -> Self {
        let home = std::env::var_os("CODEX_HOME")
            .map(PathBuf::from)
            .unwrap_or_else(|| {
                std::env::var_os("USERPROFILE")
                    .map(PathBuf::from)
                    .unwrap_or_else(|| PathBuf::from("."))
                    .join(".codex")
            });
        Self::with_home(home)
    }

    fn with_home(home: PathBuf) -> Self {
        Self {
            home: home.clone(),
            sessions_root: home.join("sessions"),
            sessions: HashMap::new(),
            primary: None,
            secondary: None,
            plan: None,
            quota_observed_at: None,
            history: VecDeque::new(),
            quota_observations: VecDeque::new(),
            cost_today_usd: None,
            // No verified local per-token pricing source is used, so no cost
            // estimate is emitted and there is no partial estimate to label.
            cost_partial: false,
            cost_response_ids: HashSet::new(),
            cost_date: Some(Local::now().date_naive()),
            daily_scan_partial: false,
            last_discovery: None,
            history_file_stamps: HashMap::new(),
            tail_activity: HashMap::new(),
            metadata_cache: HashMap::new(),
            last_metadata_lookup: None,
            observed_at: None,
        }
    }

    /// Return the current metadata snapshot. Missing/unsupported local data is
    /// represented as null instead of guessed.
    pub fn sample(&mut self) -> Value {
        let now = unix_now();
        self.roll_cost_date(Local::now().date_naive());
        self.discover_sessions();
        self.read_session_updates(now);
        self.enrich_active_metadata(now);
        self.apply_titles();
        self.refresh_expired_quotas(now);
        self.observed_at = self.quota_observed_at;
        if self.cost_today_usd.is_some() && self.daily_scan_partial {
            self.cost_partial = true;
        }

        let mut agents = self
            .sessions
            .iter()
            .filter_map(|(id, session)| {
                if !session_is_running(session, now) {
                    return None;
                }
                Some(json!({
                    "id": id,
                    "title": session.title.clone()
                        .or_else(|| session.agent_nickname.clone())
                        .unwrap_or_else(|| chat_fallback_title(id)),
                    "model": session.model,
                    "effort": session.effort,
                }))
            })
            .collect::<Vec<_>>();
        let today = Local::now().date_naive();
        let today_start = Local
            .from_local_datetime(&today.and_hms_opt(0, 0, 0).unwrap())
            .earliest()
            .map(|midnight| midnight.timestamp());
        let mut daily_ids = HashSet::new();
        let mut agents_today_partial = !self.sessions_root.is_dir() || today_start.is_none();
        for (path, &at) in &self.tail_activity {
            if today_start.is_some_and(|start| at >= start && at <= now) {
                if let Some(id) = session_id_from_path(path) {
                    daily_ids.insert(id);
                }
            }
        }
        agents_today_partial |= self
            .history_file_stamps
            .iter()
            .any(|(path, (modified, _))| {
                DateTime::<Local>::from(*modified).date_naive() == today
                    && session_id_from_path(path).is_some_and(|id| {
                        !self.sessions.contains_key(&id) && !daily_ids.contains(&id)
                    })
            });
        for (id, session) in &self.sessions {
            let activity_today = session
                .activity_at
                .is_some_and(|at| today_start.is_some_and(|start| at >= start && at <= now));
            if activity_today {
                daily_ids.insert(id.clone());
            }
            // Legacy or truncated records may prove a session exists without
            // exposing any task/usage event from today.
            if session.file_len > TURN_RECOVERY_TAIL_BYTES
                && !activity_today
                && today_start.is_some_and(|start| session.last_file_modified >= start)
            {
                agents_today_partial = true;
            }
        }
        let (used_today_pct, usage_today_partial) = daily_quota_usage(
            &self.quota_observations,
            today_start,
            self.daily_scan_partial,
        );
        agents.sort_by(|a, b| value_string(a, "id").cmp(&value_string(b, "id")));

        let status = if !self.sessions_root.is_dir() {
            "Codex session directory unavailable"
        } else if self
            .sessions
            .values()
            .any(|session| session_is_running(session, now))
        {
            "Codex active"
        } else if self.sessions.is_empty() {
            "No Codex sessions found"
        } else {
            "Codex idle"
        };

        json!({
            "plan": self.plan,
            "primary": self.primary.as_ref().map(window_json),
            "secondary": self.secondary.as_ref().map(window_json),
            "history": self.history.iter().map(|(at, remaining)| json!({"at": at, "remaining": remaining})).collect::<Vec<_>>(),
            "agents": agents,
            "cost_today_usd": self.cost_today_usd,
            "cost_partial": self.cost_partial,
            "agents_today": self.sessions_root.is_dir().then_some(daily_ids.len()),
            "agents_today_partial": agents_today_partial,
            "used_today_pct": used_today_pct,
            "usage_today_partial": usage_today_partial,
            "observed_at": self.observed_at,
            "status": status,
        })
    }

    fn apply_titles(&mut self) {
        for (id, session) in &mut self.sessions {
            if let Some(metadata) = self.metadata_cache.get(id) {
                session.title = metadata.title.clone();
                if session.model.is_none() {
                    session.model = metadata.model.clone();
                }
                if session.effort.is_none() {
                    session.effort = metadata.effort.clone();
                }
            }
        }
    }

    fn enrich_active_metadata(&mut self, now: i64) {
        let wall_now = SystemTime::now();
        if self.last_metadata_lookup.is_some_and(|last| {
            wall_now.duration_since(last).unwrap_or_default() < DISCOVERY_INTERVAL
        }) {
            return;
        }
        self.last_metadata_lookup = Some(wall_now);
        let ids = self
            .sessions
            .iter()
            .filter(|(_, session)| session_is_running(session, now))
            .map(|(id, _)| id.clone())
            .collect::<Vec<_>>();
        if ids.is_empty() {
            return;
        }
        let found = metadata::lookup(&self.home, &ids);
        self.metadata_cache.extend(found);
    }

    fn discover_sessions(&mut self) {
        let now = SystemTime::now();
        if self
            .last_discovery
            .is_some_and(|last| now.duration_since(last).unwrap_or_default() < DISCOVERY_INTERVAL)
        {
            return;
        }
        self.last_discovery = Some(now);
        let mut files = Vec::new();
        collect_session_files(&self.sessions_root, &mut files, 5);
        files.sort_by_key(|(_, modified, _)| std::cmp::Reverse(*modified));
        self.collect_quota_history(&files, now);
        let today = Local::now().date_naive();
        let today_paths = files
            .iter()
            .filter(|(_, modified, _)| DateTime::<Local>::from(*modified).date_naive() == today)
            .map(|(path, _, _)| path.clone())
            .collect::<HashSet<_>>();

        let cold_ids = files
            .iter()
            .filter(|(_, modified, _)| {
                now.duration_since(*modified).unwrap_or_default() > STARTUP_WINDOW
            })
            .take(COLD_HISTORY_FILES)
            .map(|(path, _, _)| path.clone())
            .collect::<HashSet<_>>();
        let daily_cold_ids = files
            .iter()
            .filter(|(_, modified, _)| {
                DateTime::<Local>::from(*modified).date_naive() == today
                    && now.duration_since(*modified).unwrap_or_default() > STARTUP_WINDOW
            })
            .take(MAX_DAILY_COLD_FILES)
            .map(|(path, _, _)| path.clone())
            .collect::<HashSet<_>>();
        let eligible_today = files
            .iter()
            .filter(|(path, modified, _)| {
                DateTime::<Local>::from(*modified).date_naive() == today
                    && (now.duration_since(*modified).unwrap_or_default() <= STARTUP_WINDOW
                        || daily_cold_ids.contains(path))
            })
            .count();
        self.daily_scan_partial = eligible_today < today_paths.len()
            || files
                .iter()
                .any(|(path, _, len)| today_paths.contains(path) && *len > STARTUP_TAIL_BYTES);
        for (path, modified, len) in files {
            let Some(id) = session_id_from_path(&path) else {
                continue;
            };
            let stamp = modified;
            let modified_seconds = system_seconds(modified);
            if let Some(session) = self.sessions.get_mut(&id) {
                session.last_file_modified = modified_seconds;
                if session.file_len != len {
                    session.needs_read = true;
                }
                continue;
            }
            let age = now.duration_since(stamp).unwrap_or_default();
            let recent_startup = age <= STARTUP_WINDOW;
            if !recent_startup && !cold_ids.contains(&path) && !daily_cold_ids.contains(&path) {
                continue;
            }
            let start_offset = len.saturating_sub(STARTUP_TAIL_BYTES);
            let mut session = Session {
                path: path.clone(),
                cursor: Cursor {
                    offset: start_offset,
                    pending: Vec::new(),
                },
                last_file_modified: modified_seconds,
                file_len: len,
                ..Session::default()
            };
            read_session_header(self, &path, &mut session);
            // On a bounded tail, drop bytes through the first newline so a
            // partial JSON object at the seek boundary cannot be misparsed.
            if start_offset > 0 {
                if let Ok(mut file) = File::open(&path) {
                    if file.seek(SeekFrom::Start(start_offset)).is_ok() {
                        let mut tail = Vec::new();
                        let mut bounded = file.take(len - start_offset);
                        if bounded.read_to_end(&mut tail).is_ok() {
                            if let Some(newline) = tail.iter().position(|b| *b == b'\n') {
                                session.cursor.offset = start_offset + tail.len() as u64;
                                process_bytes(
                                    self,
                                    &id,
                                    &mut session,
                                    &tail[newline + 1..],
                                    modified_seconds,
                                );
                            } else {
                                session.cursor.offset = start_offset + tail.len() as u64;
                            }
                        }
                    }
                }
            } else if let Ok(file) = File::open(&path) {
                let mut initial = Vec::new();
                let mut bounded = file.take(len);
                if bounded.read_to_end(&mut initial).is_ok() {
                    session.cursor.offset = initial.len() as u64;
                    process_bytes(self, &id, &mut session, &initial, modified_seconds);
                }
            }
            if DateTime::<Local>::from(stamp).date_naive() == today
                && session.activity_at.is_none()
                && len > STARTUP_TAIL_BYTES
            {
                recover_daily_activity(&path, len, &mut session);
            }
            if recent_startup || cold_ids.contains(&path) {
                recover_turn_state(&path, len, &mut session);
            }
            self.sessions.insert(id, session);
        }
    }

    fn collect_quota_history(&mut self, files: &[(PathBuf, SystemTime, u64)], now: SystemTime) {
        let mut current = HashSet::new();
        for (path, modified, len) in files {
            if now.duration_since(*modified).unwrap_or_default() > QUOTA_HISTORY_WINDOW {
                continue;
            }
            current.insert(path.clone());
            if self.history_file_stamps.get(path) == Some(&(*modified, *len)) {
                continue;
            }
            read_quota_history_tail(self, path, *len, system_seconds(*modified));
            self.history_file_stamps
                .insert(path.clone(), (*modified, *len));
        }
        self.history_file_stamps
            .retain(|path, _| current.contains(path));
        self.tail_activity.retain(|path, _| current.contains(path));
    }

    fn read_session_updates(&mut self, now: i64) {
        // Keep only active or recently changed files hot. The discovery pass
        // still notices an old session when it is resumed and marks it dirty.
        let ids = self.sessions.keys().cloned().collect::<Vec<_>>();
        for id in ids {
            let Some(mut session) = self.sessions.remove(&id) else {
                continue;
            };
            let recently_modified =
                now.saturating_sub(session.last_file_modified) <= ACTIVE_WINDOW.as_secs() as i64;
            if !session.running && !session.needs_read && !recently_modified {
                self.sessions.insert(id, session);
                continue;
            }
            if let Ok(mut file) = File::open(&session.path) {
                if let Ok(meta) = file.metadata() {
                    let len = meta.len();
                    if len < session.cursor.offset {
                        // Rotation/truncation: restart the byte cursor while
                        // keeping metadata already recovered for this session.
                        session.cursor = Cursor::default();
                    }
                    let remaining = len.saturating_sub(session.cursor.offset);
                    if remaining > 0 && file.seek(SeekFrom::Start(session.cursor.offset)).is_ok() {
                        let take = remaining.min(MAX_BYTES_PER_FILE_SAMPLE) as usize;
                        let mut bytes = vec![0; take];
                        if let Ok(read) = file.read(&mut bytes) {
                            bytes.truncate(read);
                            session.cursor.offset += read as u64;
                            process_bytes(self, &id, &mut session, &bytes, now);
                        }
                    }
                    if let Ok(modified) = meta.modified() {
                        session.last_file_modified = system_seconds(modified);
                    }
                    session.file_len = len;
                    session.needs_read = session.cursor.offset < len;
                }
            }
            self.sessions.insert(id, session);
        }
    }

    fn refresh_expired_quotas(&mut self, now: i64) {
        if let Some(window) = self.primary.as_mut() {
            refresh_expired_window(window, now);
        }
        if let Some(window) = self.secondary.as_mut() {
            refresh_expired_window(window, now);
        }
    }
}

fn collect_session_files(root: &Path, out: &mut Vec<(PathBuf, SystemTime, u64)>, depth: usize) {
    if depth == 0 {
        return;
    }
    let Ok(entries) = fs::read_dir(root) else {
        return;
    };
    for entry in entries.flatten() {
        let Ok(meta) = entry.metadata() else { continue };
        let path = entry.path();
        if meta.is_dir() {
            collect_session_files(&path, out, depth - 1);
        } else if meta.is_file() && path.extension().is_some_and(|ext| ext == "jsonl") {
            if let Ok(modified) = meta.modified() {
                out.push((path, modified, meta.len()));
            }
        }
    }
}

fn read_session_header(monitor: &mut CodexMonitor, path: &Path, session: &mut Session) {
    let Ok(mut file) = File::open(path) else {
        return;
    };
    let mut header = vec![0; 64 * 1024];
    let Ok(read) = file.read(&mut header) else {
        return;
    };
    header.truncate(read);
    for line in header.split(|byte| *byte == b'\n') {
        let Ok(record) = serde_json::from_slice::<Record>(line) else {
            continue;
        };
        if record.kind.as_deref() == Some("session_meta") {
            process_line(monitor, session, line, session.last_file_modified);
            return;
        }
    }
}

fn read_quota_history_tail(
    monitor: &mut CodexMonitor,
    path: &Path,
    file_len: u64,
    fallback_at: i64,
) {
    let start = file_len.saturating_sub(QUOTA_HISTORY_TAIL_BYTES);
    let Ok(mut file) = File::open(path) else {
        return;
    };
    if file.seek(SeekFrom::Start(start)).is_err() {
        return;
    }
    let mut tail = Vec::new();
    let mut bounded = file.take(file_len - start);
    if bounded.read_to_end(&mut tail).is_err() {
        return;
    }
    let bytes = if start == 0 {
        tail.as_slice()
    } else if let Some(newline) = tail.iter().position(|byte| *byte == b'\n') {
        &tail[newline + 1..]
    } else {
        return;
    };
    for line in bytes.split(|byte| *byte == b'\n') {
        let Ok(record) = serde_json::from_slice::<Record>(line) else {
            continue;
        };
        if record.kind.as_deref() != Some("event_msg") {
            continue;
        }
        let Some(payload) = record.payload else {
            continue;
        };
        // Windows can keep yesterday's last-write time on an open rollout.
        // Use the event timestamp in the already-read tail for resumed chats.
        if matches!(
            payload.kind.as_deref(),
            Some("task_started" | "token_count")
        ) {
            if let Some(at) = record.timestamp.as_deref().and_then(parse_timestamp) {
                monitor.tail_activity.insert(path.to_owned(), at);
            }
        }
        if payload.kind.as_deref() != Some("token_count") {
            continue;
        }
        let Some(rate_limits) = payload.rate_limits.as_ref() else {
            continue;
        };
        if rate_limits
            .limit_id
            .as_deref()
            .map_or(true, |id| id == "codex")
        {
            let at = record
                .timestamp
                .as_deref()
                .and_then(parse_timestamp)
                .unwrap_or(fallback_at);
            update_rate_limits(monitor, rate_limits, at);
        }
    }
}

fn process_bytes(
    monitor: &mut CodexMonitor,
    _id: &str,
    session: &mut Session,
    bytes: &[u8],
    now: i64,
) {
    session.cursor.pending.extend_from_slice(bytes);
    let lines = session
        .cursor
        .pending
        .split(|byte| *byte == b'\n')
        .map(<[u8]>::to_vec)
        .collect::<Vec<_>>();
    let complete_count = session
        .cursor
        .pending
        .iter()
        .filter(|byte| **byte == b'\n')
        .count();
    let complete = session
        .cursor
        .pending
        .iter()
        .rposition(|byte| *byte == b'\n')
        .map(|index| index + 1)
        .unwrap_or(0);
    if complete > 0 {
        session.cursor.pending.drain(..complete);
    }
    for line in lines.into_iter().take(complete_count) {
        process_line(monitor, session, &line, now);
    }
    // Avoid unbounded retention from a corrupted or unexpectedly huge partial
    // line. JSONL records are normally small; discard malformed oversized data.
    if session.cursor.pending.len() > 2 * 1024 * 1024 {
        session.cursor.pending.clear();
    }
}

fn process_line(monitor: &mut CodexMonitor, session: &mut Session, line: &[u8], now: i64) {
    let Ok(record) = serde_json::from_slice::<Record>(line) else {
        return;
    };
    let Some(kind) = record.kind.as_deref() else {
        return;
    };
    let Some(payload) = record.payload.as_ref() else {
        return;
    };
    let event_at = record
        .timestamp
        .as_deref()
        .and_then(parse_timestamp)
        .unwrap_or(now);
    if session.running {
        // JSONL events, including tool and token events, provide structural
        // progress without inspecting their content or arguments.
        session.last_event_at = event_at;
    }
    match kind {
        "session_meta" => {
            session.parent_thread_id = payload.parent_thread_id.clone();
            session.agent_nickname = payload.agent_nickname.clone();
        }
        "turn_context" => {
            session.model = payload.model.clone();
            session.effort = payload.effort.clone();
            session.seen_start = true;
        }
        "event_msg" => {
            if let Some(event_type) = payload.kind.as_deref() {
                process_event(monitor, session, event_type, payload, event_at);
            }
        }
        "token_usage_record" => {
            if record
                .timestamp
                .as_deref()
                .and_then(parse_timestamp)
                .is_some()
            {
                session.activity_at = Some(event_at);
            }
            if let Some(model) = payload.model.as_deref() {
                session.model = Some(model.to_owned());
            }
            update_daily_cost(monitor, payload, record.timestamp.as_deref());
        }
        _ => {}
    }
}

fn process_event(
    monitor: &mut CodexMonitor,
    session: &mut Session,
    event_type: &str,
    payload: &RecordPayload,
    event_at: i64,
) {
    match event_type {
        "task_started" => {
            session.running = true;
            session.seen_start = true;
            session.last_event_at = event_at;
            session.turn_id = payload.turn_id.clone();
            session.activity_at = Some(event_at);
        }
        "turn_aborted" | "turn_complete" | "turn_completed" | "task_complete"
        | "task_completed" => {
            if session.turn_id.is_some()
                && payload.turn_id.is_some()
                && session.turn_id != payload.turn_id
            {
                return;
            }
            session.running = false;
            session.last_event_at = event_at;
            session.turn_id = None;
        }
        "token_count" => {
            session.activity_at = Some(event_at);
            if let Some(rate_limits) = payload.rate_limits.as_ref() {
                if rate_limits
                    .limit_id
                    .as_deref()
                    .map_or(true, |id| id == "codex")
                {
                    update_rate_limits(monitor, rate_limits, event_at);
                }
            }
        }
        _ => {}
    }
}

fn recover_turn_state(path: &Path, file_len: u64, session: &mut Session) {
    let start = file_len.saturating_sub(TURN_RECOVERY_TAIL_BYTES);
    let Ok(mut file) = File::open(path) else {
        return;
    };
    if file.seek(SeekFrom::Start(start)).is_err() {
        return;
    }
    let mut tail = Vec::new();
    let mut bounded = file.take(file_len - start);
    if bounded.read_to_end(&mut tail).is_err() {
        return;
    }
    let bytes = if start == 0 {
        tail.as_slice()
    } else if let Some(newline) = tail.iter().position(|byte| *byte == b'\n') {
        &tail[newline + 1..]
    } else {
        return;
    };
    let mut state = None;
    for line in bytes.split(|byte| *byte == b'\n') {
        let Ok(record) = serde_json::from_slice::<Record>(line) else {
            continue;
        };
        if record.kind.as_deref() != Some("event_msg") {
            continue;
        }
        let Some(payload) = record.payload else {
            continue;
        };
        let Some(kind) = payload.kind.as_deref() else {
            continue;
        };
        match kind {
            "task_started" => {
                state = Some((
                    true,
                    payload.turn_id,
                    record.timestamp.as_deref().and_then(parse_timestamp),
                ));
            }
            "task_complete" | "task_completed" | "turn_complete" | "turn_completed"
            | "turn_aborted" => {
                if state
                    .as_ref()
                    .and_then(
                        |(running, active_id, _)| if *running { active_id.as_ref() } else { None },
                    )
                    .is_some_and(|active_id| {
                        payload
                            .turn_id
                            .as_ref()
                            .is_some_and(|event_id| active_id != event_id)
                    })
                {
                    continue;
                }
                state = Some((
                    false,
                    None,
                    record.timestamp.as_deref().and_then(parse_timestamp),
                ));
            }
            _ => {}
        }
    }
    if let Some((running, turn_id, timestamp)) = state {
        session.running = running;
        session.turn_id = turn_id;
        if let Some(timestamp) = timestamp {
            session.last_event_at = timestamp;
        }
    }
}

fn recover_daily_activity(path: &Path, file_len: u64, session: &mut Session) {
    let start = file_len.saturating_sub(TURN_RECOVERY_TAIL_BYTES);
    let Ok(mut file) = File::open(path) else {
        return;
    };
    if file.seek(SeekFrom::Start(start)).is_err() {
        return;
    }
    let mut tail = Vec::new();
    let mut bounded = file.take(file_len - start);
    if bounded.read_to_end(&mut tail).is_err() {
        return;
    }
    let bytes = if start == 0 {
        tail.as_slice()
    } else if let Some(newline) = tail.iter().position(|byte| *byte == b'\n') {
        &tail[newline + 1..]
    } else {
        return;
    };
    for line in bytes.split(|byte| *byte == b'\n') {
        let Ok(record) = serde_json::from_slice::<Record>(line) else {
            continue;
        };
        let Some(at) = record.timestamp.as_deref().and_then(parse_timestamp) else {
            continue;
        };
        let qualifies = match record.kind.as_deref() {
            Some("token_usage_record") => true,
            Some("event_msg") => record
                .payload
                .as_ref()
                .and_then(|payload| payload.kind.as_deref())
                .is_some_and(|kind| matches!(kind, "task_started" | "token_count")),
            _ => false,
        };
        if qualifies && session.activity_at.map_or(true, |previous| at > previous) {
            session.activity_at = Some(at);
        }
    }
}

fn update_rate_limits(monitor: &mut CodexMonitor, rate_limits: &RateLimits, observed_at: i64) {
    let is_stale_cycle = |window: &QuotaWindow, previous: Option<&QuotaWindow>| {
        // A quota reset must still be in the future at the event timestamp.
        // At equal timestamps, keep the first cycle boundary observed.
        window.reset_at <= observed_at
            || (monitor.quota_observed_at == Some(observed_at)
                && previous.is_some_and(|old| window.reset_at < old.reset_at))
    };
    let primary = parse_window(rate_limits.primary.as_ref())
        .filter(|window| !is_stale_cycle(window, monitor.primary.as_ref()));
    let secondary = parse_window(rate_limits.secondary.as_ref())
        .filter(|window| !is_stale_cycle(window, monitor.secondary.as_ref()));
    if let Some(window) = primary.as_ref() {
        if !monitor.quota_observations.iter().any(|observation| {
            observation.at == observed_at && observation.reset_at == window.reset_at
        }) {
            let position = monitor
                .quota_observations
                .iter()
                .position(|observation| observation.at > observed_at)
                .unwrap_or(monitor.quota_observations.len());
            monitor.quota_observations.insert(
                position,
                QuotaObservation {
                    at: observed_at,
                    used_pct: window.used_pct,
                    reset_at: window.reset_at,
                    window_minutes: window.window_minutes,
                },
            );
            let cutoff = observed_at.saturating_sub(QUOTA_HISTORY_WINDOW.as_secs() as i64);
            monitor
                .quota_observations
                .retain(|observation| observation.at >= cutoff);
        }
    }
    if let Some(window) = primary.as_ref() {
        let remaining = (100.0 - window.used_pct).clamp(0.0, 100.0);
        if !monitor.history.iter().any(|(at, _)| *at == observed_at) {
            let position = monitor
                .history
                .iter()
                .position(|(at, _)| *at > observed_at)
                .unwrap_or(monitor.history.len());
            monitor.history.insert(position, (observed_at, remaining));
            while monitor.history.len() > MAX_HISTORY {
                monitor.history.pop_front();
            }
        }
    }
    if monitor
        .quota_observed_at
        .is_some_and(|previous| observed_at < previous)
    {
        return;
    }
    if primary.is_none() && secondary.is_none() {
        return;
    }
    if let Some(plan) = rate_limits.plan_type.as_deref() {
        monitor.plan = Some(plan.to_owned());
    }
    // A rate_limits record is a full account snapshot. Missing windows in a
    // newer snapshot must clear old values rather than leave a stale account
    // plan/window visible beside the new primary window.
    monitor.primary = primary;
    monitor.secondary = secondary;
    monitor.quota_observed_at = Some(observed_at);
}

fn daily_quota_usage(
    observations: &VecDeque<QuotaObservation>,
    today_start: Option<i64>,
    scan_partial: bool,
) -> (Option<f64>, bool) {
    let Some(start) = today_start else {
        return (None, true);
    };
    let mut before = None;
    let mut today = Vec::new();
    for observation in observations {
        if observation.at < start {
            before = Some(observation);
        } else {
            today.push(observation);
        }
    }
    if today.is_empty() {
        return (None, true);
    }
    let mut partial = scan_partial;
    let mut previous = before;
    let mut total = 0.0;
    if previous.is_some_and(|observation| start.saturating_sub(observation.at) > 15 * 60) {
        // Keep the last pre-midnight observation as the best available
        // baseline, while exposing uncertainty from a long gap.
        partial = true;
    }
    if previous.is_none() {
        // Without midnight baseline, report only usage attributable to an
        // observed reset today. Current window usage is not a daily total.
        partial = true;
    }
    let mut high_water = previous
        .map(|observation| observation.used_pct)
        .unwrap_or(0.0);
    for observation in today {
        match previous {
            Some(prior)
                if observation.reset_at.abs_diff(prior.reset_at) <= 120
                    && observation.window_minutes == prior.window_minutes =>
            {
                let new_high = observation.used_pct.max(high_water);
                total += new_high - high_water;
                high_water = new_high;
            }
            Some(prior)
                if observation.reset_at.abs_diff(prior.reset_at) > 120
                    && observation.window_minutes == prior.window_minutes =>
            {
                // A new reset cycle observed during the day starts a new
                // contribution at the observed current window percentage.
                total += observation.used_pct;
                high_water = observation.used_pct;
            }
            Some(_) => {
                partial = true;
                high_water = observation.used_pct;
            }
            None if observation
                .reset_at
                .saturating_sub(observation.window_minutes.saturating_mul(60))
                >= start =>
            {
                total += observation.used_pct;
                high_water = observation.used_pct;
            }
            None => {
                high_water = observation.used_pct;
            }
        }
        previous = Some(observation);
    }
    (Some(total), partial)
}

fn parse_window(value: Option<&RawQuotaWindow>) -> Option<QuotaWindow> {
    let value = value?;
    let used_pct = value.used_percent?;
    let window_minutes = value.window_minutes?;
    let reset_at = value.resets_at?;
    if !(0.0..=100.0).contains(&used_pct) || window_minutes <= 0 || reset_at <= 0 {
        return None;
    }
    Some(QuotaWindow {
        used_pct,
        reset_at,
        window_minutes,
        estimated_reset: false,
    })
}

fn refresh_expired_window(window: &mut QuotaWindow, now: i64) {
    if window.reset_at > now {
        return;
    }
    let period = window.window_minutes.saturating_mul(60);
    if period <= 0 {
        return;
    }
    let elapsed = now.saturating_sub(window.reset_at);
    let periods = elapsed / period + 1;
    window.reset_at = window
        .reset_at
        .saturating_add(period.saturating_mul(periods));
    window.used_pct = 0.0;
    window.estimated_reset = true;
}

fn session_is_running(session: &Session, now: i64) -> bool {
    let active_window = ACTIVE_WINDOW.as_secs() as i64;
    session.running
        && ((session.last_event_at > 0
            && now.saturating_sub(session.last_event_at) <= active_window)
            || (session.last_file_modified > 0
                && now.saturating_sub(session.last_file_modified) <= active_window))
}

fn window_json(window: &QuotaWindow) -> Value {
    json!({"used_pct": window.used_pct, "reset_at": window.reset_at, "window_minutes": window.window_minutes, "estimated_reset": window.estimated_reset})
}

fn value_string(value: &Value, key: &str) -> String {
    value
        .get(key)
        .and_then(Value::as_str)
        .unwrap_or_default()
        .to_owned()
}

fn chat_fallback_title(id: &str) -> String {
    format!("Chat · {}", id.chars().take(8).collect::<String>())
}

fn session_id_from_path(path: &Path) -> Option<String> {
    let stem = path.file_stem()?.to_str()?;
    let suffix = stem
        .chars()
        .rev()
        .take(36)
        .collect::<String>()
        .chars()
        .rev()
        .collect::<String>();
    if suffix.len() == 36 && suffix.as_bytes().get(8) == Some(&b'-') {
        Some(suffix)
    } else {
        Some(stem.to_owned())
    }
}

fn unix_now() -> i64 {
    Local::now().timestamp()
}

fn system_seconds(value: SystemTime) -> i64 {
    value
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs() as i64
}

fn parse_timestamp(raw: &str) -> Option<i64> {
    DateTime::parse_from_rfc3339(raw)
        .ok()
        .map(|value| value.timestamp())
}

fn update_daily_cost(monitor: &mut CodexMonitor, payload: &RecordPayload, timestamp: Option<&str>) {
    if let Some(response_id) = payload.response_id.as_deref() {
        if !monitor.cost_response_ids.insert(response_id.to_owned()) {
            return;
        }
    }
    let date = timestamp
        .and_then(parse_timestamp)
        .and_then(|seconds| DateTime::from_timestamp(seconds, 0))
        .map(|utc| utc.with_timezone(&Local).date_naive());
    if date != Some(Local::now().date_naive()) {
        return;
    }
    let model = payload.model.as_deref().unwrap_or_default();
    let (input_rate, cached_rate, output_rate) = match model {
        "gpt-6.2-astra" => (8.0, 0.4, 40.0),
        "gpt-6.2-sol" => (2.0, 0.1, 10.0),
        _ => {
            monitor.cost_partial = true;
            return;
        }
    };
    let Some(usage) = payload.usage.as_ref() else {
        monitor.cost_partial = true;
        return;
    };
    let input = usage.input_tokens.unwrap_or(0) as f64;
    let cached = usage.cached_input_tokens.unwrap_or(0).min(input as u64) as f64;
    let output = usage.output_tokens.unwrap_or(0) as f64;
    let cost =
        ((input - cached) * input_rate + cached * cached_rate + output * output_rate) / 1_000_000.0;
    monitor.cost_today_usd = Some(monitor.cost_today_usd.unwrap_or(0.0) + cost);
    // Cache-write pricing and non-standard/long-context tiers are intentionally
    // excluded from this standard API-equivalent estimate.
    if usage.cache_write_input_tokens.unwrap_or(0) > 0 {
        monitor.cost_partial = true;
    }
}

impl CodexMonitor {
    fn roll_cost_date(&mut self, today: chrono::NaiveDate) {
        if self.cost_date != Some(today) {
            self.cost_date = Some(today);
            self.cost_today_usd = None;
            self.cost_partial = false;
            self.cost_response_ids.clear();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_home(name: &str) -> PathBuf {
        let base =
            std::env::temp_dir().join(format!("codex-monitor-{name}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&base);
        fs::create_dir_all(base.join("sessions/2026/12/10")).unwrap();
        base
    }

    #[test]
    fn output_has_contract_and_null_unknowns() {
        let home = temp_home("contract");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let value = monitor.sample();
        assert!(value.get("plan").unwrap().is_null());
        assert!(value.get("primary").unwrap().is_null());
        assert!(value.get("secondary").unwrap().is_null());
        assert_eq!(value["history"], json!([]));
        assert_eq!(value["agents"], json!([]));
        assert!(value["cost_today_usd"].is_null());
        assert_eq!(value["cost_partial"], json!(false));
        assert_eq!(value["agents_today"], json!(0));
        assert_eq!(value["agents_today_partial"], json!(false));
        assert!(value["used_today_pct"].is_null());
        assert_eq!(value["usage_today_partial"], json!(true));
        assert!(value["observed_at"].is_null());
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn daily_count_handles_open_rollouts_with_old_file_times_and_repeated_turns() {
        let home = temp_home("open-rollout");
        let stamp = Local::now().to_rfc3339();
        let record =
            json!({"timestamp": stamp, "type":"event_msg", "payload":{"type":"task_started"}});
        for id in 0..12 {
            let path = home.join("sessions").join(format!("rollout-{id}.jsonl"));
            fs::write(&path, format!("{record}\n{record}\n")).unwrap();
            let file = File::options().write(true).open(path).unwrap();
            file.set_modified(SystemTime::now() - Duration::from_secs(86400))
                .unwrap();
        }
        let mut monitor = CodexMonitor::with_home(home.clone());
        assert_eq!(monitor.sample()["agents_today"], json!(12));
        assert_eq!(monitor.sample()["agents_today"], json!(12));
        fs::remove_dir_all(home).unwrap();
    }

    #[test]
    fn daily_usage_uses_midnight_baseline_and_accumulates_resets() {
        let observations = VecDeque::from([
            QuotaObservation {
                at: 90,
                used_pct: 30.0,
                reset_at: 300,
                window_minutes: 300,
            },
            QuotaObservation {
                at: 110,
                used_pct: 37.0,
                reset_at: 300,
                window_minutes: 300,
            },
            QuotaObservation {
                at: 120,
                used_pct: 4.0,
                reset_at: 500,
                window_minutes: 300,
            },
            QuotaObservation {
                at: 130,
                used_pct: 9.0,
                reset_at: 500,
                window_minutes: 300,
            },
        ]);
        let (used, partial) = daily_quota_usage(&observations, Some(100), false);
        assert_eq!(used, Some(16.0));
        assert!(!partial);
    }

    #[test]
    fn daily_usage_without_baseline_reports_only_known_lower_bound() {
        let observations = VecDeque::from([
            QuotaObservation {
                at: 110,
                used_pct: 70.0,
                reset_at: 500,
                window_minutes: 300,
            },
            QuotaObservation {
                at: 120,
                used_pct: 75.0,
                reset_at: 500,
                window_minutes: 300,
            },
        ]);
        let (used, partial) = daily_quota_usage(&observations, Some(100), false);
        assert_eq!(used, Some(5.0));
        assert!(partial);
    }

    #[test]
    fn daily_usage_tolerates_small_reset_deadline_jitter() {
        let observations = VecDeque::from([
            QuotaObservation {
                at: 90,
                used_pct: 12.0,
                reset_at: 20_000,
                window_minutes: 10_080,
            },
            QuotaObservation {
                at: 110,
                used_pct: 18.0,
                reset_at: 20_035,
                window_minutes: 10_080,
            },
        ]);
        let (used, partial) = daily_quota_usage(&observations, Some(100), false);
        assert_eq!(used, Some(6.0));
        assert!(!partial);
    }

    #[test]
    fn parses_quota_and_task_state_without_retaining_message_content() {
        let home = temp_home("quota");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let mut session = Session::default();
        let context = br#"{"type":"turn_context","payload":{"model":"gpt-test","effort":"high"}}"#;
        process_line(&mut monitor, &mut session, context, 100);
        let quota = br#"{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"plan_type":"plus","primary":{"used_percent":25.0,"window_minutes":300,"resets_at":2000},"secondary":{"used_percent":5.0,"window_minutes":10080,"resets_at":3000}}}}"#;
        process_line(&mut monitor, &mut session, quota, 100);
        let started = br#"{"type":"event_msg","payload":{"type":"task_started"}}"#;
        process_line(&mut monitor, &mut session, started, 100);
        let private = br#"{"type":"response_item","payload":{"type":"message","content":"do not retain this prompt"}}"#;
        process_line(&mut monitor, &mut session, private, 100);
        assert!(session.running);
        assert_eq!(session.model.as_deref(), Some("gpt-test"));
        assert_eq!(session.effort.as_deref(), Some("high"));
        assert_eq!(monitor.plan.as_deref(), Some("plus"));
        assert_eq!(monitor.primary.as_ref().unwrap().used_pct, 25.0);
        assert!(!monitor.primary.as_ref().unwrap().estimated_reset);
        assert_eq!(monitor.history.back().unwrap().1, 75.0);
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn stale_abort_for_previous_turn_does_not_close_current_turn() {
        let home = temp_home("turn-id");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let mut session = Session::default();
        for line in [
            br#"{"type":"event_msg","timestamp":"2026-12-10T12:00:00Z","payload":{"type":"task_started","turn_id":"turn-new"}}"#.as_slice(),
            br#"{"type":"event_msg","timestamp":"2026-12-10T12:00:01Z","payload":{"type":"turn_aborted","turn_id":"turn-old"}}"#.as_slice(),
        ] {
            process_line(&mut monitor, &mut session, line, 2_000_000_000);
        }
        assert!(session.running);
        assert_eq!(session.turn_id.as_deref(), Some("turn-new"));
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn retains_partial_jsonl_record_until_newline() {
        let home = temp_home("partial");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let mut session = Session::default();
        process_bytes(
            &mut monitor,
            "id",
            &mut session,
            b"{\"type\":\"turn_context\",\"payload\":{\"model\":\"m\",",
            100,
        );
        assert!(session.model.is_none());
        process_bytes(
            &mut monitor,
            "id",
            &mut session,
            b"\"effort\":\"low\"}}\n",
            100,
        );
        assert_eq!(session.model.as_deref(), Some("m"));
        assert_eq!(session.effort.as_deref(), Some("low"));
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn quota_replay_ignores_older_snapshots_and_sorts_history() {
        let home = temp_home("quota-order");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let mut session = Session::default();
        for (timestamp, used) in [("2026-12-10T12:00:00Z", 40), ("2026-12-10T10:00:00Z", 20)] {
            let line = format!(
                r#"{{"type":"event_msg","timestamp":"{timestamp}","payload":{{"type":"token_count","rate_limits":{{"limit_id":"codex","plan_type":"plus","primary":{{"used_percent":{used},"window_minutes":300,"resets_at":2000000000}}}}}}}}"#
            );
            process_line(&mut monitor, &mut session, line.as_bytes(), 2_000_000_000);
        }
        assert_eq!(monitor.primary.as_ref().unwrap().used_pct, 40.0);
        assert_eq!(
            monitor.quota_observed_at,
            parse_timestamp("2026-12-10T12:00:00Z")
        );
        assert_eq!(
            monitor
                .history
                .iter()
                .map(|(at, _)| *at)
                .collect::<Vec<_>>(),
            vec![
                parse_timestamp("2026-12-10T10:00:00Z").unwrap(),
                parse_timestamp("2026-12-10T12:00:00Z").unwrap(),
            ]
        );
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn expired_quota_is_estimated_full_and_reset_deadline_advances() {
        let mut window = QuotaWindow {
            used_pct: 83.0,
            reset_at: 1_000,
            window_minutes: 300,
            estimated_reset: false,
        };

        refresh_expired_window(&mut window, 1_001);
        assert_eq!(window.used_pct, 0.0);
        assert_eq!(window.reset_at, 19_000);
        assert!(window.estimated_reset);

        // Continued monitoring across multiple windows retains the estimate
        // while moving the displayed deadline to the next predicted reset.
        refresh_expired_window(&mut window, 37_000);
        assert_eq!(window.used_pct, 0.0);
        assert_eq!(window.reset_at, 55_000);
        assert!(window.estimated_reset);
    }

    #[test]
    fn newer_window_wins_over_stale_log_and_real_observation_clears_estimate() {
        let home = temp_home("quota-window-order");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let make_limits = |used_pct, reset_at| RateLimits {
            limit_id: Some("codex".to_owned()),
            plan_type: Some("plus".to_owned()),
            primary: Some(RawQuotaWindow {
                used_percent: Some(used_pct),
                window_minutes: Some(10_080),
                resets_at: Some(reset_at),
            }),
            secondary: None,
        };

        // Yesterday's weekly snapshot is at 17% used, with its reset due Dec 18.
        update_rate_limits(
            &mut monitor,
            &make_limits(17.0, 1_797_552_000),
            1_797_002_415,
        );
        // The account reports an early reset today, advancing the reset date to Dec 19.
        update_rate_limits(
            &mut monitor,
            &make_limits(0.0, 1_797_638_400),
            1_797_068_058,
        );
        assert_eq!(monitor.primary.as_ref().unwrap().used_pct, 0.0);
        assert_eq!(monitor.primary.as_ref().unwrap().reset_at, 1_797_638_400);
        assert_eq!(monitor.history.back().unwrap().1, 100.0);
        assert!(monitor.secondary.is_none());

        // A replayed observation from the previous cycle cannot roll back
        // current state once that cycle's reset deadline has passed.
        update_rate_limits(
            &mut monitor,
            &make_limits(17.0, 1_797_552_000),
            1_797_552_001,
        );
        assert_eq!(monitor.primary.as_ref().unwrap().used_pct, 0.0);
        assert_eq!(monitor.primary.as_ref().unwrap().reset_at, 1_797_638_400);

        // A genuine new-cycle snapshot is accepted and clears the estimate.
        if let Some(window) = monitor.primary.as_mut() {
            window.estimated_reset = true;
        }
        update_rate_limits(
            &mut monitor,
            &make_limits(4.0, 1_797_500_000),
            1_797_100_000,
        );
        assert_eq!(monitor.primary.as_ref().unwrap().used_pct, 4.0);
        assert_eq!(monitor.primary.as_ref().unwrap().reset_at, 1_797_500_000);
        assert!(!monitor.primary.as_ref().unwrap().estimated_reset);
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn estimates_only_uncached_input_and_deduplicates_daily_usage() {
        let home = temp_home("cost");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let timestamp = Local::now().to_rfc3339();
        let line = format!(
            r#"{{"type":"token_usage_record","timestamp":"{timestamp}","payload":{{"response_id":"response-1","model":"gpt-6.2-astra","usage":{{"input_tokens":1000,"cached_input_tokens":400,"output_tokens":100}}}}}}"#
        );
        let mut session = Session::default();
        process_line(&mut monitor, &mut session, line.as_bytes(), unix_now());
        process_line(&mut monitor, &mut session, line.as_bytes(), unix_now());
        assert!((monitor.cost_today_usd.unwrap() - 0.00896).abs() < 0.0000001);
        assert!(!monitor.cost_partial);
        monitor.roll_cost_date(Local::now().date_naive() - chrono::Days::new(1));
        assert!(monitor.cost_today_usd.is_none());
        assert!(monitor.cost_response_ids.is_empty());
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn recovers_active_turn_before_the_normal_startup_tail() {
        let home = temp_home("turn-recovery");
        let path = home.join("sessions/2026/12/10/rollout-2026-12-10T12-00-00-12345678-aaaa-bbbb-cccc-123456789abc.jsonl");
        let mut bytes = format!(
            "{{\"type\":\"event_msg\",\"timestamp\":\"{}\",\"payload\":{{\"type\":\"task_started\",\"turn_id\":\"turn-1\"}}}}\n",
            Local::now().to_rfc3339()
        )
        .into_bytes();
        for _ in 0..8000 {
            bytes.extend_from_slice(b"{\"type\":\"world_state\",\"payload\":{}}\n");
        }
        fs::write(&path, &bytes).unwrap();
        let mut session = Session::default();
        recover_turn_state(&path, bytes.len() as u64, &mut session);
        assert!(session.running);
        assert_eq!(session.turn_id.as_deref(), Some("turn-1"));
        assert!(session_is_running(
            &Session {
                last_file_modified: unix_now(),
                ..session
            },
            unix_now()
        ));
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn sample_includes_active_foreground_chat() {
        let home = temp_home("active-chat");
        let id = "12345678-aaaa-bbbb-cccc-123456789abc";
        let session_path = home
            .join("sessions/2026/12/10")
            .join(format!("rollout-2026-12-10T12-00-00-{id}.jsonl"));
        let now = Local::now().to_rfc3339();
        fs::write(
            &session_path,
            format!(
                "{{\"type\":\"turn_context\",\"payload\":{{\"model\":\"gpt-6.2-sol\",\"effort\":\"medium\"}}}}\n{{\"type\":\"event_msg\",\"timestamp\":\"{now}\",\"payload\":{{\"type\":\"task_started\",\"turn_id\":\"turn-1\"}}}}\n"
            ),
        )
        .unwrap();
        fs::write(
            home.join("session_index.jsonl"),
            format!(
                "{{\"id\":\"{id}\",\"thread_name\":\"RAW PROMPT DO NOT EXPOSE\",\"updated_at\":\"{now}\"}}\n"
            ),
        )
        .unwrap();
        let mut monitor = CodexMonitor::with_home(home.clone());
        let value = monitor.sample();
        assert_eq!(value["status"], "Codex active");
        assert_eq!(value["agents"].as_array().unwrap().len(), 1);
        assert_eq!(value["agents"][0]["id"], id);
        assert_eq!(value["agents"][0]["title"], "Chat · 12345678");
        assert_eq!(value["agents"][0]["model"], "gpt-6.2-sol");
        assert!(!value.to_string().contains("RAW PROMPT DO NOT EXPOSE"));
        let _ = fs::remove_dir_all(home);
    }
}
