use super::jsonl::{self, Event, JsonlProvider};
use serde::Deserialize;
use serde_json::Value;
use std::path::PathBuf;

pub struct Provider(JsonlProvider);
impl Provider {
    pub fn new(root: PathBuf) -> Self {
        Self(JsonlProvider::new("claude", "Claude Code", root))
    }
    pub fn sample(&mut self) -> Value {
        let mut row = self.0.sample(parse);
        if std::env::var_os("BETTERMONITOR_CLAUDE_ROOT").is_none() {
            if let Some(label) = desktop_quota_label() {
                row["quota_label"] = Value::String(label);
            }
        }
        row
    }
}
#[derive(Deserialize)]
struct Record {
    #[serde(rename = "type")]
    kind: Option<String>,
    timestamp: Option<jsonl::TimeValue>,
    uuid: Option<String>,
    message: Option<Message>,
}
#[derive(Deserialize)]
struct Message {
    id: Option<String>,
    model: Option<String>,
    stop_reason: Option<String>,
    usage: Option<Usage>,
}
#[derive(Deserialize)]
struct Usage {
    input_tokens: Option<u64>,
    output_tokens: Option<u64>,
    cache_read_input_tokens: Option<u64>,
    cache_creation_input_tokens: Option<u64>,
}
fn parse(raw: &[u8]) -> Event {
    let Ok(v) = serde_json::from_slice::<Record>(raw) else {
        return Event::default();
    };
    let msg = v.message;
    let usage = msg.as_ref().and_then(|m| m.usage.as_ref());
    let fields = usage.map(|u| {
        [
            u.input_tokens,
            u.output_tokens,
            u.cache_read_input_tokens,
            u.cache_creation_input_tokens,
        ]
    });
    let tokens = fields.and_then(|a| {
        let mut total = 0u64;
        let mut found = false;
        for n in a.into_iter().flatten() {
            total = total.saturating_add(n);
            found = true
        }
        found.then_some(total)
    });
    let at = jsonl::timestamp(v.timestamp.as_ref());
    Event {
        tokens,
        model: msg.as_ref().and_then(|m| m.model.clone()),
        at,
        id: msg.as_ref().and_then(|m| m.id.clone()).or(v.uuid),
        active: if v.kind.as_deref() == Some("assistant") {
            match msg.as_ref().and_then(|m| m.stop_reason.as_deref()) {
                None | Some("tool_use") => Some(true),
                Some(
                    "end_turn" | "stop_sequence" | "refusal" | "max_tokens" | "interrupted"
                    | "user_cancelled",
                ) => Some(false),
                _ => None,
            }
        } else {
            None
        },
        cumulative: true,
    }
}

fn desktop_quota_label() -> Option<String> {
    #[cfg(windows)]
    {
        return desktop_quota::read();
    }
    #[cfg(not(windows))]
    {
        None
    }
}

#[cfg(windows)]
mod desktop_quota {
    use chrono::Local;
    use serde_json::Value;
    use std::{fs, path::PathBuf, time::UNIX_EPOCH};
    const MAX_BYTES: u64 = 4 * 1024 * 1024;
    pub(super) fn read() -> Option<String> {
        let mut paths = Vec::new();
        if let Some(appdata) = std::env::var_os("APPDATA") {
            paths.push(
                PathBuf::from(appdata)
                    .join("Claude")
                    .join("plan-usage-history.json"),
            );
        }
        if let Some(local) = std::env::var_os("LOCALAPPDATA") {
            let packages = PathBuf::from(local).join("Packages");
            if let Ok(entries) = fs::read_dir(packages) {
                for e in entries.flatten() {
                    if e.file_name().to_string_lossy().starts_with("Claude_") {
                        paths.push(
                            e.path()
                                .join("LocalCache/Roaming/Claude/plan-usage-history.json"),
                        );
                    }
                }
            }
        }
        let now = Local::now().timestamp_millis();
        let mut latest: Option<(i64, String)> = None;
        for path in paths {
            let Ok(meta) = fs::metadata(&path) else {
                continue;
            };
            if meta.len() > MAX_BYTES {
                continue;
            }
            let Ok(data) = fs::read(&path) else { continue };
            let Ok(v) = serde_json::from_slice::<Value>(&data) else {
                continue;
            };
            if let Some(sample) = latest_label(&v, now) {
                if latest
                    .as_ref()
                    .map(|(old, _)| sample.0 > *old)
                    .unwrap_or(true)
                {
                    latest = Some(sample);
                }
            }
            let _modified = meta.modified().unwrap_or(UNIX_EPOCH);
        }
        latest.map(|x| x.1)
    }
    fn percent(v: Option<&Value>) -> Option<i64> {
        let n = v?.as_f64()?;
        if !n.is_finite() {
            return None;
        }
        Some(n.round().clamp(0.0, 100.0) as i64)
    }

    fn latest_label(v: &Value, now: i64) -> Option<(i64, String)> {
        let version = v.get("version")?.as_i64()?;
        if version != 1 && version != 2 {
            return None;
        }
        let samples = v.get("samples")?.as_array()?;
        let mut latest = None;
        for sample in samples {
            let Some(t) = sample.get("t").and_then(Value::as_i64) else {
                continue;
            };
            if t <= 0 || now.saturating_sub(t) > 30 * 60 * 1000 || t > now + 5 * 60 * 1000 {
                continue;
            }
            let values = if version == 1 {
                sample
            } else {
                let Some(u) = sample.get("u") else { continue };
                u
            };
            let short = percent(values.get("fh"));
            let weekly = percent(values.get("sd"));
            if short.is_none() && weekly.is_none() {
                continue;
            }
            let mut labels = Vec::new();
            if let Some(p) = short {
                labels.push(format!("5h left {}%", 100 - p));
            }
            if let Some(p) = weekly {
                labels.push(format!("7d left {}%", 100 - p));
            }
            if latest.as_ref().map(|(old, _)| t > *old).unwrap_or(true) {
                latest = Some((t, labels.join(" · ")));
            }
        }
        latest
    }

    #[cfg(test)]
    mod tests {
        use super::*;
        #[test]
        fn parses_v1_and_v2_percentages_without_stale_values() {
            let now = Local::now().timestamp_millis();
            let v1 = serde_json::json!({"version":1,"samples":[{"t":now,"fh":25.4,"sd":60.0}]});
            let v2 =
                serde_json::json!({"version":2,"samples":[{"t":now,"u":{"fh":25.4,"sd":60.0}}]});
            for v in [v1, v2] {
                let (t, label) = latest_label(&v, now).unwrap();
                assert_eq!(t, now);
                assert_eq!(label, "5h left 75% · 7d left 40%");
                assert!(latest_label(&v, now + 31 * 60 * 1000).is_none());
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::parse;
    use super::JsonlProvider;
    use chrono::Local;
    use std::fs;
    #[test]
    fn reads_only_message_usage_and_metadata() {
        let value = br#"{"type":"assistant","timestamp":"2026-12-10T12:00:00Z","uuid":"u1","message":{"id":"m1","model":"claude-opus-4-1","usage":{"input_tokens":10,"output_tokens":4,"cache_read_input_tokens":2,"cache_creation_input_tokens":1},"content":[{"text":"SECRET PROMPT"}]}}"#;
        let e = parse(value);
        assert_eq!(e.tokens, Some(17));
        assert_eq!(e.model.as_deref(), Some("claude-opus-4-1"));
        assert_eq!(e.id.as_deref(), Some("m1"));
    }

    #[test]
    fn streamed_usage_updates_same_message_instead_of_double_counting() {
        let root = std::env::temp_dir().join(format!(
            "bm-claude-{}-{}",
            std::process::id(),
            Local::now().timestamp_nanos_opt().unwrap_or_default()
        ));
        fs::create_dir_all(&root).unwrap();
        let date = Local::now().to_rfc3339();
        let path = root.join("session.jsonl");
        fs::write(&path,format!("{{\"type\":\"assistant\",\"timestamp\":\"{date}\",\"message\":{{\"id\":\"request-1\",\"usage\":{{\"input_tokens\":10,\"output_tokens\":5}}}}}}\n{{\"type\":\"assistant\",\"timestamp\":\"{date}\",\"message\":{{\"id\":\"request-1\",\"usage\":{{\"input_tokens\":20,\"output_tokens\":15}}}}}}\n")).unwrap();
        let mut provider = JsonlProvider::new("claude", "Claude Code", root.clone());
        let row = provider.sample(parse);
        assert_eq!(row["tokens_today"], 35);
        let _ = fs::remove_dir_all(root);
    }
}
