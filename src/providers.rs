//! Read-only local usage providers. This module never retains or returns chat text.

mod claude;
mod copilot;
mod cursor;
mod jsonl;
mod opencode;

use crate::codex::CodexMonitor;
use serde_json::{json, Value};
use std::collections::HashSet;
use std::path::PathBuf;
use std::time::Duration;

const PROVIDERS: [&str; 4] = ["claude", "copilot", "cursor", "opencode"];

#[derive(Clone)]
pub struct Config {
    enabled: HashSet<String>,
    pub interval: Duration,
    roots: Roots,
}

#[derive(Clone)]
struct Roots {
    claude: PathBuf,
    copilot: PathBuf,
    cursor: PathBuf,
    opencode: PathBuf,
}

impl Config {
    pub fn from_env() -> Self {
        let home = std::env::var_os("USERPROFILE")
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from("."));
        let enabled = std::env::var("BETTERMONITOR_PROVIDERS")
            .ok()
            .map(|s| {
                s.split(',')
                    .map(|x| x.trim().to_ascii_lowercase())
                    .filter(|x| !x.is_empty())
                    .collect()
            })
            .unwrap_or_else(|| ["codex".to_owned()].into_iter().collect());
        let millis = std::env::var("BETTERMONITOR_INTERVAL_MS")
            .ok()
            .and_then(|s| s.parse::<u64>().ok())
            .filter(|n| (1000..=10000).contains(n))
            .unwrap_or(2000);
        Self {
            enabled,
            interval: Duration::from_millis(millis),
            roots: Roots {
                claude: root("CLAUDE", home.join(".claude").join("projects")),
                copilot: root("COPILOT", home.join(".copilot").join("session-state")),
                cursor: root("CURSOR", home.join(".cursor").join("projects")),
                opencode: root(
                    "OPENCODE",
                    std::env::var_os("XDG_DATA_HOME")
                        .map(PathBuf::from)
                        .unwrap_or_else(|| home.join(".local").join("share"))
                        .join("opencode"),
                ),
            },
        }
    }

    pub fn codex_enabled(&self) -> bool {
        self.enabled.contains("codex")
    }
}

fn root(name: &str, fallback: PathBuf) -> PathBuf {
    std::env::var_os(format!("BETTERMONITOR_{name}_ROOT"))
        .map(PathBuf::from)
        .unwrap_or(fallback)
}

pub fn empty_rows() -> Vec<Value> {
    PROVIDERS
        .iter()
        .map(|id| {
            json!({
                "id": id, "name": name(id), "available": false,
                "status": "Reading local usage", "tokens_today": null,
                "active_count": null, "model": null,
            })
        })
        .collect()
}

fn name(id: &str) -> &'static str {
    match id {
        "claude" => "Claude Code",
        "copilot" => "GitHub Copilot CLI",
        "cursor" => "Cursor",
        _ => "OpenCode",
    }
}

pub struct Monitor {
    config: Config,
    codex: Option<CodexMonitor>,
    claude: Option<claude::Provider>,
    copilot: Option<copilot::Provider>,
    cursor: Option<cursor::Provider>,
    opencode: Option<opencode::Provider>,
}

impl Monitor {
    pub fn new(config: Config) -> Self {
        let on = |id: &str| config.enabled.contains(id);
        Self {
            codex: on("codex").then(CodexMonitor::new),
            claude: on("claude").then(|| claude::Provider::new(config.roots.claude.clone())),
            copilot: on("copilot").then(|| copilot::Provider::new(config.roots.copilot.clone())),
            cursor: on("cursor").then(|| cursor::Provider::new(config.roots.cursor.clone())),
            opencode: on("opencode")
                .then(|| opencode::Provider::new(config.roots.opencode.clone())),
            config,
        }
    }

    pub fn sample(&mut self) -> (Value, Vec<Value>) {
        let codex = self.codex.as_mut().map(CodexMonitor::sample).unwrap_or_else(|| json!({
            "status": "Codex disabled", "plan": null, "primary": null, "secondary": null,
            "history": [], "agents": [], "cost_today_usd": null, "cost_partial": false, "observed_at": null
        }));
        let mut rows = Vec::new();
        for id in PROVIDERS {
            let row = if !self.config.enabled.contains(id) {
                disabled(id)
            } else {
                match id {
                    "claude" => self
                        .claude
                        .as_mut()
                        .map(|p| p.sample())
                        .unwrap_or_else(|| disabled(id)),
                    "copilot" => self
                        .copilot
                        .as_mut()
                        .map(|p| p.sample())
                        .unwrap_or_else(|| disabled(id)),
                    "cursor" => self
                        .cursor
                        .as_mut()
                        .map(|p| p.sample())
                        .unwrap_or_else(|| disabled(id)),
                    _ => self
                        .opencode
                        .as_mut()
                        .map(|p| p.sample())
                        .unwrap_or_else(|| disabled(id)),
                }
            };
            rows.push(row);
        }
        (codex, rows)
    }
}

fn disabled(id: &str) -> Value {
    json!({"id":id,"name":name(id),"available":false,"status":"Disabled","tokens_today":null,"active_count":null,"model":null})
}
