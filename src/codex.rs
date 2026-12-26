//! Read-only Codex Desktop session and quota monitor.
//!
//! This module deliberately reads only metadata fields from Codex's JSONL
//! session files. Message bodies, prompt text, tool arguments, and model output
//! are never copied into monitor state or returned to the caller.

use chrono::{DateTime, Local, TimeZone};
use serde::Deserialize;
use serde_json::{json, Value};
#[cfg(test)]
use std::collections::VecDeque;
use std::collections::{BTreeMap, HashMap, HashSet};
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
// Check a bounded number of long-archived tails on each discovery pass.
// An observed size change always takes priority over these first-look probes.
const ARCHIVE_PROBES_PER_PASS: usize = 32;
const STARTUP_TAIL_BYTES: u64 = 512 * 1024;
const TURN_RECOVERY_TAIL_BYTES: u64 = 8 * 1024 * 1024;
const MAX_BYTES_PER_FILE_SAMPLE: u64 = 1024 * 1024;
const MAX_HISTORY: usize = 120;
const MAX_DAILY_COLD_FILES: usize = 64;
const MAX_RECORD_BYTES: usize = 2 * 1024 * 1024;

#[derive(Clone, Debug, Default)]
struct QuotaWindow {
    used_pct: f64,
    reset_at: i64,
    window_minutes: i64,
    estimated_reset: bool,
}

#[derive(Copy, Clone)]
struct RolloutStamp {
    modified: SystemTime,
    size: u64,
    checked: bool,
}

#[derive(Clone, Debug, Default)]
struct Cursor {
    offset: u64,
    pending: Vec<u8>,
    discarding_oversized: bool,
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
    file_stamp: Option<SystemTime>,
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
    daily_ids: HashSet<String>,
    primary: Option<QuotaWindow>,
    secondary: Option<QuotaWindow>,
    plan: Option<String>,
    // Keep RFC3339 subsecond order internally; the public protocol uses Unix seconds.
    quota_observed_at: Option<(i64, u32)>,
    quota_observations: BTreeMap<(i64, u32), QuotaObservation>,
    cost_today_usd: Option<f64>,
    cost_partial: bool,
    cost_response_ids: HashSet<String>,
    cost_date: Option<chrono::NaiveDate>,
    daily_scan_partial: bool,
    last_discovery: Option<SystemTime>,
    history_file_stamps: HashMap<PathBuf, RolloutStamp>,
    tail_activity: HashMap<PathBuf, i64>,
    metadata_cache: HashMap<String, ThreadMeta>,
    last_metadata_lookup: Option<SystemTime>,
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
            daily_ids: HashSet::new(),
            primary: None,
            secondary: None,
            plan: None,
            quota_observed_at: None,
            quota_observations: BTreeMap::new(),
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
        // Keep only IDs after a rollout is archived. Discard these at local midnight.
        let daily_ids = &mut self.daily_ids;
        let mut agents_today_partial = !self.sessions_root.is_dir() || today_start.is_none();
        for (path, &at) in &self.tail_activity {
            if today_start.is_some_and(|start| at >= start && at <= now) {
                if let Some(id) = session_id_from_path(path) {
                    daily_ids.insert(id);
                }
            }
        }
        agents_today_partial |= self.history_file_stamps.iter().any(|(path, stamp)| {
            now.saturating_sub(system_seconds(stamp.modified)) < 2 * 86400
                && DateTime::<Local>::from(stamp.modified).date_naive() == today
                && session_id_from_path(path)
                    .is_some_and(|id| !self.sessions.contains_key(&id) && !daily_ids.contains(&id))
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
            self.quota_observations.values(),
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
            "history": self.history().into_iter().map(|(at, remaining)| json!({"at": at, "remaining": remaining})).collect::<Vec<_>>(),
            "agents": agents,
            "cost_today_usd": self.cost_today_usd,
            "cost_partial": self.cost_partial,
            "agents_today": self.sessions_root.is_dir().then_some(self.daily_ids.len()),
            "agents_today_partial": agents_today_partial,
            "used_today_pct": used_today_pct,
            "usage_today_partial": usage_today_partial,
            "observed_at": self.quota_observed_at.map(|stamp| stamp.0),
            "status": status,
        })
    }

    fn history(&self) -> Vec<(i64, f64)> {
        // The graph uses second-sized buckets. Keep the final reading in
        // each bucket, including when files are discovered out of order.
        let mut points = Vec::new();
        for observation in self.quota_observations.values().rev() {
            if points.last().is_some_and(|&(at, _)| at == observation.at) {
                continue;
            }
            points.push((observation.at, 100.0 - observation.used_pct));
            if points.len() == MAX_HISTORY {
                break;
            }
        }
        points.reverse();
        points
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
        let resumed = self.collect_quota_history(&files, now);
        let now_seconds = system_seconds(now);
        let today = Local::now().date_naive();
        let mut cold_files = 0;
        let mut daily_cold_files = 0;
        let mut present_ids = HashSet::new();
        self.daily_scan_partial = false;
        for (path, modified, len) in files {
            let recent_write = now.duration_since(modified).unwrap_or_default() <= STARTUP_WINDOW;
            let written_today = DateTime::<Local>::from(modified).date_naive() == today;
            if !recent_write {
                cold_files += 1;
                if written_today {
                    daily_cold_files += 1;
                }
            }
            let cold_candidate = !recent_write && cold_files <= COLD_HISTORY_FILES;
            let daily_candidate = written_today && daily_cold_files <= MAX_DAILY_COLD_FILES;
            self.daily_scan_partial |=
                written_today && (len > STARTUP_TAIL_BYTES || (!recent_write && !daily_candidate));
            let recent_startup = recent_write
                || resumed.contains(&path)
                || self.tail_activity.get(&path).is_some_and(|at| {
                    *at > 0
                        && *at <= now_seconds
                        && now_seconds.saturating_sub(*at) <= ACTIVE_WINDOW.as_secs() as i64
                });
            let Some(id) = session_id_from_path(&path) else {
                continue;
            };
            // Prefer the newest path when both sides of a move are visible.
            if present_ids.contains(&id) {
                continue;
            }
            let modified_seconds = system_seconds(modified);
            if let Some(session) = self.sessions.get_mut(&id) {
                if session.path == path {
                    session.last_file_modified = modified_seconds;
                    session.needs_read |=
                        session.file_len != len || session.file_stamp != Some(modified);
                    present_ids.insert(id);
                    continue;
                }
            } else if !recent_startup && !cold_candidate && !daily_candidate {
                continue;
            }
            present_ids.insert(id.clone());
            let mut session = Session {
                path,
                last_file_modified: modified_seconds,
                file_stamp: Some(modified),
                file_len: len,
                ..Session::default()
            };
            if let Ok(mut file) = File::open(&session.path) {
                read_initial_session(
                    self,
                    &id,
                    &mut session,
                    &mut file,
                    written_today,
                    recent_startup || cold_candidate,
                );
            }
            session.needs_read = session.cursor.offset < len;
            self.sessions.insert(id, session);
        }
        self.sessions.retain(|id, _| present_ids.contains(id));
        self.metadata_cache.retain(|id, _| present_ids.contains(id));
    }

    fn collect_quota_history(
        &mut self,
        files: &[(PathBuf, SystemTime, u64)],
        now: SystemTime,
    ) -> HashSet<PathBuf> {
        let now_seconds = system_seconds(now);
        let mut budget = ARCHIVE_PROBES_PER_PASS;
        let mut previous = std::mem::take(&mut self.history_file_stamps);
        let mut resumed = HashSet::new();
        for (path, modified, size) in files {
            let old = previous.remove(path);
            let changed = old.is_some_and(|s| s.size != *size || s.modified != *modified);
            let mut checked = !changed && old.is_some_and(|s| s.checked);
            let archived = now.duration_since(*modified).unwrap_or_default() > QUOTA_HISTORY_WINDOW;
            if !checked && (changed || !archived || budget > 0) {
                if archived && !changed {
                    budget -= 1;
                }
                let progress = read_quota_history_tail(
                    self,
                    path,
                    *size,
                    system_seconds(*modified),
                    now_seconds,
                );
                checked = progress.is_some();
                if changed
                    || progress.is_some_and(|at| {
                        at > 0
                            && at <= now_seconds
                            && now_seconds.saturating_sub(at) <= ACTIVE_WINDOW.as_secs() as i64
                    })
                {
                    resumed.insert(path.clone());
                }
            }
            self.history_file_stamps.insert(
                path.clone(),
                RolloutStamp {
                    modified: *modified,
                    size: *size,
                    checked,
                },
            );
        }
        self.tail_activity
            .retain(|path, _| self.history_file_stamps.contains_key(path));
        resumed
    }

    fn read_session_updates(&mut self, now: i64) {
        // Keep only active or recently changed files hot. The discovery pass
        // still notices an old session when it is resumed and marks it dirty.
        let ids = self
            .sessions
            .iter()
            .filter(|(_, s)| {
                s.needs_read
                    || session_is_running(s, now)
                    || now.abs_diff(s.last_file_modified) <= ACTIVE_WINDOW.as_secs()
            })
            .map(|(id, _)| id.clone())
            .collect::<Vec<_>>();
        for id in ids {
            let Some(mut session) = self.sessions.remove(&id) else {
                continue;
            };
            match File::open(&session.path) {
                Ok(mut file) => {
                    if let Ok(meta) = file.metadata() {
                        let len = meta.len();
                        let stamp = meta.modified().ok();
                        let replaced = len == session.cursor.offset
                            && session.file_stamp.is_some()
                            && stamp.is_some()
                            && stamp != session.file_stamp;
                        if len < session.cursor.offset || replaced {
                            // A rewritten file can be exactly the same length as the previous one.
                            // Reset the cursor and turn together, keeping today's evidence.
                            session = Session {
                                path: session.path,
                                activity_at: session.activity_at,
                                file_len: len,
                                file_stamp: stamp,
                                last_file_modified: stamp.map(system_seconds).unwrap_or(now),
                                ..Session::default()
                            };
                            // Windows may publish a delayed write timestamp when a writer closes.
                            // Keep that rescan bounded, even for gigabyte-sized rollouts.
                            read_initial_session(self, &id, &mut session, &mut file, true, true);
                        }
                        let remaining = len.saturating_sub(session.cursor.offset);
                        if remaining > 0
                            && file.seek(SeekFrom::Start(session.cursor.offset)).is_ok()
                        {
                            let take = remaining.min(MAX_BYTES_PER_FILE_SAMPLE) as usize;
                            let mut bytes = vec![0; take];
                            if let Ok(read) = file.read(&mut bytes) {
                                bytes.truncate(read);
                                session.cursor.offset += read as u64;
                                process_bytes(self, &id, &mut session, &bytes, now);
                            }
                        }
                        if let Some(modified) = stamp {
                            session.last_file_modified = system_seconds(modified);
                            session.file_stamp = stamp;
                        }
                        session.file_len = len;
                        session.needs_read = session.cursor.offset < len;
                    }
                }
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
                    session = Session {
                        path: session.path,
                        activity_at: session.activity_at,
                        ..Session::default()
                    };
                    self.metadata_cache.remove(&id);
                }
                // A sharing violation is transient. Retry without dropping a live turn.
                Err(_) => session.needs_read = true,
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

fn read_initial_session(
    monitor: &mut CodexMonitor,
    id: &str,
    session: &mut Session,
    file: &mut File,
    written_today: bool,
    recover_turn: bool,
) {
    let path = session.path.clone();
    let len = session.file_len;
    let start = len.saturating_sub(STARTUP_TAIL_BYTES);
    if start > 0 {
        read_session_header(monitor, &path, session);
    }
    // Read one byte of overlap. An exact line boundary keeps the first record,
    // a mid-record boundary discards data through the next newline.
    let begin = start.saturating_sub(1);
    let mut tail = Vec::new();
    if file.seek(SeekFrom::Start(begin)).is_err()
        || file.take(len - begin).read_to_end(&mut tail).is_err()
    {
        return;
    }
    session.cursor.offset = begin + tail.len() as u64;
    session.cursor.discarding_oversized = start > 0;
    process_bytes(monitor, id, session, &tail, session.last_file_modified);
    if start == 0 {
        return;
    }
    if written_today && session.activity_at.is_none() {
        recover_daily_activity(&path, len, session);
    }
    if recover_turn {
        recover_turn_state(&path, len, session);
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
    now: i64,
) -> Option<i64> {
    let mut file = File::open(path).ok()?;
    let mut tail = Vec::new();
    let mut start = file_len.saturating_sub(QUOTA_HISTORY_TAIL_BYTES);
    file.seek(SeekFrom::Start(start)).ok()?;
    (&mut file)
        .take(file_len - start)
        .read_to_end(&mut tail)
        .ok()?;
    // A single tool response may fill the entire short tail. Widen it only
    // when the first boundary would leave no complete record to inspect.
    if start > 0 && !tail.strip_suffix(b"\n").unwrap_or(&tail).contains(&b'\n') {
        start = file_len.saturating_sub(STARTUP_TAIL_BYTES);
        tail.clear();
        file.seek(SeekFrom::Start(start)).ok()?;
        file.take(file_len - start).read_to_end(&mut tail).ok()?;
    }
    let bytes = if start == 0 {
        tail.as_slice()
    } else if let Some(newline) = tail.iter().position(|byte| *byte == b'\n') {
        &tail[newline + 1..]
    } else {
        return Some(0);
    };
    let mut latest = 0;
    for line in bytes.split(|byte| *byte == b'\n') {
        let Ok(record) = serde_json::from_slice::<Record>(line) else {
            continue;
        };
        let stamp = record.timestamp.as_deref().and_then(event_timestamp);
        if let Some((at, _)) = stamp {
            if at <= now {
                latest = latest.max(at);
            }
        }
        if record.kind.as_deref() != Some("event_msg") {
            continue;
        }
        let Some(payload) = record.payload else {
            continue;
        };
        // Only a task or usage record counts toward today's distinct sessions.
        if matches!(
            payload.kind.as_deref(),
            Some("task_started" | "token_count")
        ) {
            if let Some((at, _)) = stamp {
                if at <= now && now.saturating_sub(at) < 2 * 86400 {
                    monitor
                        .tail_activity
                        .entry(path.to_owned())
                        .and_modify(|previous| *previous = (*previous).max(at))
                        .or_insert(at);
                }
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
            let at = stamp.unwrap_or((fallback_at, 0));
            if now.saturating_sub(at.0) <= QUOTA_HISTORY_WINDOW.as_secs() as i64 {
                update_rate_limits(monitor, rate_limits, at);
            }
        }
    }
    Some(latest)
}

fn process_bytes(
    monitor: &mut CodexMonitor,
    _id: &str,
    session: &mut Session,
    bytes: &[u8],
    now: i64,
) {
    let mut pending = std::mem::take(&mut session.cursor.pending);
    let data = if pending.is_empty() {
        bytes
    } else {
        pending.extend_from_slice(bytes);
        pending.as_slice()
    };
    let mut records = data.split_inclusive(|byte| *byte == b'\n');
    if session.cursor.discarding_oversized {
        if !records.next().is_some_and(|prefix| prefix.ends_with(b"\n")) {
            return;
        }
        session.cursor.discarding_oversized = false;
    }
    for line in records {
        if let Some(record) = line.strip_suffix(b"\n") {
            if record.len() <= MAX_RECORD_BYTES {
                process_line(monitor, session, record, now);
            }
        } else if line.len() <= MAX_RECORD_BYTES {
            session.cursor.pending = line.to_vec();
        } else {
            session.cursor.discarding_oversized = true;
        }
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
    let timestamp = record
        .timestamp
        .as_deref()
        .and_then(event_timestamp)
        .unwrap_or((now, 0));
    let event_at = timestamp.0;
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
        }
        "event_msg" => {
            if let Some(event_type) = payload.kind.as_deref() {
                process_event(monitor, session, event_type, payload, timestamp);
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
    timestamp: (i64, u32),
) {
    let event_at = timestamp.0;
    match event_type {
        "task_started" => {
            session.running = true;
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
                    update_rate_limits(monitor, rate_limits, timestamp);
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
    let mut state: Option<(bool, Option<String>, Option<i64>)> = None;
    for line in bytes.split(|byte| *byte == b'\n') {
        let Ok(record) = serde_json::from_slice::<Record>(line) else {
            continue;
        };
        let Some(payload) = record.payload else {
            continue;
        };
        let timestamp = record.timestamp.as_deref().and_then(parse_timestamp);
        // Long turns can start before the normal cursor tail. Apply structural
        // progress just as the live reader would, including tool events.
        if let Some((true, _, at)) = state.as_mut() {
            *at = (*at).max(timestamp);
        }
        if record.kind.as_deref() != Some("event_msg") {
            continue;
        }
        let Some(kind) = payload.kind.as_deref() else {
            continue;
        };
        match kind {
            "task_started" => {
                state = Some((true, payload.turn_id, timestamp));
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
                state = Some((false, None, timestamp));
            }
            _ => {}
        }
    }
    if let Some((running, turn_id, timestamp)) = state {
        if timestamp.map_or(session.last_event_at > 0, |at| session.last_event_at > at) {
            return;
        }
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

fn update_rate_limits(monitor: &mut CodexMonitor, rate_limits: &RateLimits, stamp: (i64, u32)) {
    // A bad system clock must not let one future record outrank all subsequent
    // real readings. Allow a small clock difference between local writers.
    if stamp.0 > unix_now().saturating_add(ACTIVE_WINDOW.as_secs() as i64) {
        return;
    }
    let primary = parse_window(rate_limits.primary.as_ref()).filter(|w| w.reset_at > stamp.0);
    let secondary = parse_window(rate_limits.secondary.as_ref()).filter(|w| w.reset_at > stamp.0);
    if primary.is_none() && secondary.is_none() {
        return;
    }

    if let Some(window) = primary.as_ref() {
        // Replayed tails and the live cursor can cover the same event. Resolve
        // exact ties consistently, preferring the new cycle then its high-water mark.
        if let Some(old) = monitor.quota_observations.get(&stamp) {
            if window.reset_at < old.reset_at
                || (window.reset_at == old.reset_at && window.used_pct < old.used_pct)
            {
                return;
            }
        }
        let newest = monitor
            .quota_observations
            .last_key_value()
            .map_or(stamp.0, |(key, _)| key.0.max(stamp.0));
        let cutoff = newest.saturating_sub(QUOTA_HISTORY_WINDOW.as_secs() as i64);
        if stamp.0 >= cutoff {
            monitor.quota_observations.insert(
                stamp,
                QuotaObservation {
                    at: stamp.0,
                    used_pct: window.used_pct,
                    reset_at: window.reset_at,
                    window_minutes: window.window_minutes,
                },
            );
            while monitor
                .quota_observations
                .first_key_value()
                .is_some_and(|(key, _)| key.0 < cutoff)
            {
                monitor.quota_observations.pop_first();
            }
        }
    }

    if monitor
        .quota_observed_at
        .is_some_and(|previous| stamp < previous)
    {
        return;
    }
    if monitor.quota_observed_at == Some(stamp) && primary.is_none() && monitor.primary.is_some() {
        return;
    }
    if let Some(plan) = rate_limits.plan_type.as_deref() {
        monitor.plan = Some(plan.to_owned());
    }
    // A newer full snapshot replaces both windows, including a removed one.
    monitor.primary = primary;
    monitor.secondary = secondary;
    monitor.quota_observed_at = Some(stamp);
}

fn daily_quota_usage<'a>(
    observations: impl IntoIterator<Item = &'a QuotaObservation>,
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
    // The Windows consumers use DateTimeOffset.FromUnixTimeSeconds.
    const MAX_UNIX_SECONDS: i64 = 253_402_300_799;
    if !(0.0..=100.0).contains(&used_pct)
        || !(1..=MAX_UNIX_SECONDS / 60).contains(&window_minutes)
        || !(1..=MAX_UNIX_SECONDS).contains(&reset_at)
    {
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
    let active_window = ACTIVE_WINDOW.as_secs();
    session.running
        && ((session.last_event_at > 0 && now.abs_diff(session.last_event_at) <= active_window)
            || (session.last_file_modified > 0
                && now.abs_diff(session.last_file_modified) <= active_window))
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

fn event_timestamp(raw: &str) -> Option<(i64, u32)> {
    DateTime::parse_from_rfc3339(raw)
        .ok()
        .map(|value| (value.timestamp(), value.timestamp_subsec_nanos()))
}

fn parse_timestamp(raw: &str) -> Option<i64> {
    event_timestamp(raw).map(|stamp| stamp.0)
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
            self.daily_ids.clear();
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
        let value = monitor.sample();
        assert_eq!(value["agents_today"], json!(12));
        assert_eq!(value["agents"].as_array().unwrap().len(), 12);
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
        assert_eq!(monitor.history().last().unwrap().1, 75.0);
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
    fn oversized_partial_record_is_discarded_through_its_newline() {
        let home = temp_home("oversized-record");
        let mut monitor = CodexMonitor::with_home(home.clone());
        let mut session = Session::default();
        let oversized = vec![b'x'; MAX_RECORD_BYTES + 1];
        process_bytes(&mut monitor, "id", &mut session, &oversized, 100);
        assert!(session.cursor.pending.is_empty());
        assert_eq!(session.cursor.pending.capacity(), 0);
        assert!(session.cursor.discarding_oversized);
        process_bytes(
            &mut monitor,
            "id",
            &mut session,
            b"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n",
            100,
        );
        assert!(!session.running);
        process_bytes(
            &mut monitor,
            "id",
            &mut session,
            b"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n",
            101,
        );
        assert!(session.running);
        assert!(!session.cursor.discarding_oversized);
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn recovery_does_not_replace_newer_progress_with_old_task_start() {
        let home = temp_home("turn-recovery-progress");
        let path = home.join("sessions/2026/12/10/session.jsonl");
        fs::write(
            &path,
            b"{\"type\":\"event_msg\",\"timestamp\":\"2026-12-10T12:00:00Z\",\"payload\":{\"type\":\"task_started\",\"turn_id\":\"turn-old\"}}\n",
        )
        .unwrap();
        let recent = unix_now();
        let mut session = Session {
            running: true,
            turn_id: Some("turn-current".to_owned()),
            last_event_at: recent,
            ..Session::default()
        };
        recover_turn_state(&path, fs::metadata(&path).unwrap().len(), &mut session);
        assert!(session.running);
        assert_eq!(session.turn_id.as_deref(), Some("turn-current"));
        assert_eq!(session.last_event_at, recent);
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn removed_or_truncated_session_cannot_remain_running() {
        let home = temp_home("removed-session");
        let path = home.join("sessions/2026/12/10/session.jsonl");
        fs::write(&path, b"long enough old content for truncation").unwrap();
        let mut monitor = CodexMonitor::with_home(home.clone());
        monitor.sessions.insert(
            "session".to_owned(),
            Session {
                path: path.clone(),
                cursor: Cursor {
                    offset: 100,
                    pending: Vec::new(),
                    discarding_oversized: false,
                },
                running: true,
                turn_id: Some("old-turn".to_owned()),
                last_event_at: unix_now(),
                activity_at: Some(unix_now()),
                ..Session::default()
            },
        );
        monitor.read_session_updates(unix_now());
        assert!(!monitor.sessions["session"].running);
        assert!(monitor.sessions["session"].activity_at.is_some());

        monitor.sessions.get_mut("session").unwrap().running = true;
        monitor.sessions.get_mut("session").unwrap().turn_id = Some("old-turn".to_owned());
        fs::remove_file(&path).unwrap();
        monitor.read_session_updates(unix_now());
        assert!(!monitor.sessions["session"].running);
        assert!(monitor.sessions["session"].turn_id.is_none());
        let _ = fs::remove_dir_all(home);
    }

    #[test]
    fn old_untracked_files_resume_even_when_windows_keeps_the_writer_timestamp() {
        let home = temp_home("stale-last-write");
        let folder = home.join("sessions");
        let now = Local::now().to_rfc3339();
        let start = format!(
            "{}\n",
            json!({"type":"event_msg","timestamp":now,"payload":{"type":"task_started"}})
        );
        let progress = format!(
            "{}\n",
            json!({"type":"response_item","timestamp":now,"payload":{"type":"function_call_output","output":"x".repeat(75_000)}})
        );
        let old = SystemTime::now() - Duration::from_secs(10 * 86400);
        for n in 0..COLD_HISTORY_FILES {
            let path = folder.join(format!("old-{n}.jsonl"));
            fs::write(&path, "{}\n").unwrap();
            File::options()
                .write(true)
                .open(path)
                .unwrap()
                .set_modified(SystemTime::now() - Duration::from_secs(60 * 60 * 48))
                .unwrap();
        }
        let live = folder.join("huge.jsonl");
        fs::write(&live, start.clone() + &progress).unwrap();
        File::options()
            .write(true)
            .open(&live)
            .unwrap()
            .set_modified(SystemTime::now() - Duration::from_secs(86400 * 3))
            .unwrap();
        let archived = folder.join("archived.jsonl");
        fs::write(&archived, &start).unwrap();
        File::options()
            .write(true)
            .open(&archived)
            .unwrap()
            .set_modified(old)
            .unwrap();
        let grow = folder.join("growing.jsonl");
        fs::write(&grow, "{}\n").unwrap();
        File::options()
            .write(true)
            .open(&grow)
            .unwrap()
            .set_modified(old)
            .unwrap();
        let mut monitor = CodexMonitor::with_home(home.clone());
        assert_eq!(monitor.sample()["agents"].as_array().unwrap().len(), 2);
        fs::write(&grow, start + &progress).unwrap();
        File::options()
            .write(true)
            .open(&grow)
            .unwrap()
            .set_modified(old)
            .unwrap();
        monitor.last_discovery = None;
        let sample = monitor.sample();
        assert_eq!(sample["agents"].as_array().unwrap().len(), 3);
        assert_eq!(sample["agents_today"], 3);
        fs::remove_dir_all(home).unwrap();
    }

    #[test]
    fn bounded_recovery_uses_recent_progress_after_an_old_start() {
        let home = temp_home("bounded-progress");
        let path = home.join("sessions/2026/12/10/session.jsonl");
        let old = Local::now() - chrono::Duration::days(1);
        let mut bytes = format!("{}\n",json!({"type":"event_msg","timestamp":old.to_rfc3339(),"payload":{"type":"task_started","turn_id":"A"}})).into_bytes();
        bytes.resize(bytes.len() + STARTUP_TAIL_BYTES as usize + 1, b' ');
        bytes.extend_from_slice(format!("\n{}\n",json!({"type":"event_msg","timestamp":Local::now().to_rfc3339(),"payload":{"type":"token_count"}})).as_bytes());
        fs::write(&path, bytes).unwrap();
        File::options()
            .write(true)
            .open(&path)
            .unwrap()
            .set_modified(SystemTime::now() - Duration::from_secs(86400))
            .unwrap();
        let mut monitor = CodexMonitor::with_home(home.clone());
        assert_eq!(monitor.sample()["agents"].as_array().unwrap().len(), 1);
        fs::remove_dir_all(home).unwrap();
    }

    #[test]
    fn moved_replaced_and_removed_rollouts_release_state_but_keep_todays_count() {
        let home = temp_home("replace");
        let path = home.join("sessions/2026/12/10/same.jsonl");
        let to = home.join("sessions/same.jsonl");
        let event = |name| {
            format!(
                "{}\n",
                json!({"type":"event_msg","timestamp":Local::now().to_rfc3339(),"payload":{"type":name}})
            )
        };
        let started = event("task_started");
        let ended = started.replace("task_started", "turn_aborted");
        assert_eq!(started.len(), ended.len());
        fs::write(&path, &started).unwrap();
        let mut monitor = CodexMonitor::with_home(home.clone());
        assert_eq!(monitor.sample()["agents_today"], 1);
        fs::rename(&path, &to).unwrap();
        monitor.last_discovery = None;
        assert_eq!(monitor.sample()["agents"].as_array().unwrap().len(), 1);
        assert_eq!(monitor.sessions["same"].path, to);
        fs::write(&to, &ended).unwrap();
        File::options()
            .write(true)
            .open(&to)
            .unwrap()
            .set_modified(SystemTime::now() - Duration::from_secs(5))
            .unwrap();
        assert_eq!(monitor.sample()["agents"], json!([]));
        fs::remove_file(to).unwrap();
        monitor.last_discovery = None;
        assert_eq!(monitor.sample()["agents_today"], 1);
        assert!(monitor.sessions.is_empty());
        monitor.roll_cost_date(Local::now().date_naive().succ_opt().unwrap());
        assert!(monitor.daily_ids.is_empty());
        fs::remove_dir_all(home).unwrap();
    }

    #[cfg(windows)]
    #[test]
    fn temporary_sharing_violation_does_not_forget_a_running_turn() {
        use std::os::windows::fs::OpenOptionsExt;
        let home = temp_home("sharing");
        let path = home.join("sessions/2026/12/10/session.jsonl");
        fs::write(&path, format!("{}\n",json!({"type":"event_msg","timestamp":Local::now().to_rfc3339(),"payload":{"type":"task_started"}}))).unwrap();
        let mut monitor = CodexMonitor::with_home(home.clone());
        assert_eq!(monitor.sample()["agents"].as_array().unwrap().len(), 1);
        let file = File::options()
            .read(true)
            .share_mode(0)
            .open(&path)
            .unwrap();
        assert_eq!(monitor.sample()["agents"].as_array().unwrap().len(), 1);
        drop(file);
        assert_eq!(monitor.sample()["agents"].as_array().unwrap().len(), 1);
        fs::remove_dir_all(home).unwrap();
    }

    #[test]
    fn future_dated_quota_cannot_pin_the_meter_ahead_of_valid_log_events() {
        let home = temp_home("future-clock");
        let file = home.join("sessions/2026/12/10/session.jsonl");
        let now = Local::now();
        let quota = |time: DateTime<Local>, used: i32| json!({"type":"event_msg","timestamp":time.to_rfc3339(),"payload":{"type":"token_count","rate_limits":{"primary":{"used_percent":used,"window_minutes":300,"resets_at":time.timestamp()+3600}}}});
        fs::write(
            &file,
            format!(
                "{}\n{}\n",
                quota(now + chrono::Duration::days(1), 99),
                quota(now, 6)
            ),
        )
        .unwrap();
        let mut monitor = CodexMonitor::with_home(home.clone());
        let value = monitor.sample();
        assert_eq!(value["primary"]["used_pct"], 6.0);
        assert_eq!(value["history"].as_array().unwrap().len(), 1);
        assert!(!session_is_running(
            &Session {
                running: true,
                last_event_at: now.timestamp() + 86400,
                ..Session::default()
            },
            now.timestamp()
        ));
        fs::remove_dir_all(home).unwrap();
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
            event_timestamp("2026-12-10T12:00:00Z")
        );
        assert_eq!(
            monitor
                .history()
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
    fn rejects_millisecond_resets_and_out_of_range_periods() {
        for (resets_at, window_minutes) in [(1_810_000_000_000, 300), (1_810_000_000, i64::MAX)] {
            let raw = RawQuotaWindow {
                used_percent: Some(20.0),
                window_minutes: Some(window_minutes),
                resets_at: Some(resets_at),
            };
            assert!(parse_window(Some(&raw)).is_none());
        }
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
            (1_797_002_415, 0),
        );
        // The account reports an early reset today, advancing the reset date to Dec 19.
        update_rate_limits(
            &mut monitor,
            &make_limits(0.0, 1_797_638_400),
            (1_797_068_058, 0),
        );
        assert_eq!(monitor.primary.as_ref().unwrap().used_pct, 0.0);
        assert_eq!(monitor.primary.as_ref().unwrap().reset_at, 1_797_638_400);
        assert_eq!(monitor.history().last().unwrap().1, 100.0);
        assert!(monitor.secondary.is_none());

        // A replayed observation from the previous cycle cannot roll back
        // current state once that cycle's reset deadline has passed.
        update_rate_limits(
            &mut monitor,
            &make_limits(17.0, 1_797_552_000),
            (1_797_552_001, 0),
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
            (1_797_100_000, 0),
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
