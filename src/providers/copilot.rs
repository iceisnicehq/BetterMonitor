use super::jsonl::{self, Event, JsonlProvider};
use serde::Deserialize;
use serde_json::Value;
use std::path::PathBuf;

pub struct Provider(JsonlProvider);
impl Provider {
    pub fn new(root: PathBuf) -> Self {
        Self(JsonlProvider::new("copilot", "GitHub Copilot CLI", root))
    }
    pub fn sample(&mut self) -> Value {
        self.0.sample(parse)
    }
}

#[derive(Deserialize)]
struct Record {
    #[serde(rename = "type")]
    kind: Option<String>,
    timestamp: Option<jsonl::TimeValue>,
    #[serde(rename = "eventId")]
    event_id: Option<String>,
    id: Option<String>,
    data: Option<Data>,
}
#[derive(Deserialize)]
struct Data {
    timestamp: Option<jsonl::TimeValue>,
    #[serde(rename = "sessionId")]
    session_id: Option<String>,
    #[serde(rename = "modelMetrics")]
    model_metrics: Option<std::collections::HashMap<String, Metric>>,
}
#[derive(Deserialize)]
struct Metric {
    usage: Option<Usage>,
}
#[derive(Deserialize)]
struct Usage {
    #[serde(rename = "inputTokens")]
    input: Option<u64>,
    #[serde(rename = "outputTokens")]
    output: Option<u64>,
}

fn parse(raw: &[u8]) -> Event {
    let Ok(v) = serde_json::from_slice::<Record>(raw) else {
        return Event::default();
    };
    let shutdown = v.kind.as_deref() == Some("session.shutdown");
    let mut total = 0u64;
    let mut found = false;
    let mut model = None;
    let mut models = 0;
    if shutdown {
        if let Some(metrics) = v.data.as_ref().and_then(|d| d.model_metrics.as_ref()) {
            for (name, metric) in metrics {
                if let Some(u) = metric.usage.as_ref() {
                    let nums = [u.input, u.output];
                    if nums.iter().any(Option::is_some) {
                        total = nums.into_iter().flatten().fold(total, u64::saturating_add);
                        found = true;
                        models += 1;
                        model = Some(name.clone());
                    }
                }
            }
        }
    }
    if models != 1 {
        model = None;
    }
    Event {
        tokens: found.then_some(total),
        model,
        at: jsonl::timestamp(
            v.timestamp
                .as_ref()
                .or_else(|| v.data.as_ref().and_then(|d| d.timestamp.as_ref())),
        ),
        id: if shutdown {
            v.data.and_then(|d| d.session_id)
        } else {
            v.event_id.or(v.id)
        },
        active: if shutdown
            || v.kind.as_deref() == Some("session.abort")
            || v.kind.as_deref() == Some("assistant.turn_end")
        {
            Some(false)
        } else if v.kind.as_deref() == Some("assistant.turn_start")
            || v.kind.as_deref() == Some("user.message")
        {
            Some(true)
        } else {
            None
        },
        cumulative: shutdown,
    }
}

#[cfg(test)]
mod tests {
    use super::{parse, JsonlProvider};
    use chrono::Local;
    use std::fs;
    #[test]
    fn sums_disjoint_input_output_and_uses_shutdown_session_snapshot() {
        let line=br#"{"type":"session.shutdown","timestamp":"2026-12-10T12:00:00Z","data":{"sessionId":"s1","modelMetrics":{"gpt-5.4":{"usage":{"inputTokens":10,"outputTokens":4,"cacheReadTokens":2,"cacheWriteTokens":1,"reasoningTokens":1}}},"conversation":"SECRET"}}"#;
        let e = parse(line);
        assert_eq!(e.tokens, Some(14));
        assert_eq!(e.model.as_deref(), Some("gpt-5.4"));
        assert_eq!(e.active, Some(false));
        assert!(e.cumulative);
        assert_eq!(e.id.as_deref(), Some("s1"));
    }

    #[test]
    fn resumed_session_shutdown_snapshots_use_latest_cumulative_total() {
        let root = std::env::temp_dir().join(format!(
            "bm-copilot-{}-{}",
            std::process::id(),
            Local::now().timestamp_nanos_opt().unwrap_or_default()
        ));
        let dir = root.join("session");
        fs::create_dir_all(&dir).unwrap();
        let date = Local::now().to_rfc3339();
        let first=format!("{{\"type\":\"session.shutdown\",\"timestamp\":\"{date}\",\"data\":{{\"sessionId\":\"s1\",\"modelMetrics\":{{\"gpt-5.4\":{{\"usage\":{{\"inputTokens\":70,\"outputTokens\":30}}}}}}}}}}\n");
        let second=format!("{{\"type\":\"session.shutdown\",\"timestamp\":\"{date}\",\"data\":{{\"sessionId\":\"s1\",\"modelMetrics\":{{\"gpt-5.4\":{{\"usage\":{{\"inputTokens\":80,\"outputTokens\":40}}}}}}}}}}\n");
        fs::write(dir.join("events.jsonl"), format!("{first}{second}")).unwrap();
        let mut provider = JsonlProvider::new("copilot", "GitHub Copilot CLI", root.clone());
        let row = provider.sample(parse);
        assert_eq!(row["tokens_today"], 120);
        let _ = fs::remove_dir_all(root);
    }

    #[test]
    fn shutdown_totals_subtract_yesterdays_baseline_and_merge_missing_session_ids() {
        use chrono::Duration;
        let root = std::env::temp_dir().join(format!(
            "bm-copilot-baseline-{}-{}",
            std::process::id(),
            Local::now().timestamp_nanos_opt().unwrap_or_default()
        ));
        let dir = root.join("session");
        fs::create_dir_all(&dir).unwrap();
        let yesterday = (Local::now() - Duration::days(1)).to_rfc3339();
        let today = Local::now().to_rfc3339();
        let records = format!(
            "{{\"type\":\"session.shutdown\",\"timestamp\":\"{yesterday}\",\"data\":{{\"sessionId\":\"s1\",\"modelMetrics\":{{\"gpt-5.4\":{{\"usage\":{{\"inputTokens\":70,\"outputTokens\":30}}}}}}}}}}\n{{\"type\":\"session.shutdown\",\"timestamp\":\"{today}\",\"data\":{{\"sessionId\":\"s1\",\"modelMetrics\":{{\"gpt-5.4\":{{\"usage\":{{\"inputTokens\":80,\"outputTokens\":20}}}}}}}}}}\n{{\"type\":\"session.shutdown\",\"timestamp\":\"{today}\",\"data\":{{\"modelMetrics\":{{\"gpt-5.4\":{{\"usage\":{{\"inputTokens\":90,\"outputTokens\":30}}}}}}}}}}\n"
        );
        fs::write(dir.join("events.jsonl"), records).unwrap();
        let mut provider = JsonlProvider::new("copilot", "GitHub Copilot CLI", root.clone());
        let row = provider.sample(parse);
        assert_eq!(row["tokens_today"], 20);
        let _ = fs::remove_dir_all(root);
    }

    #[test]
    fn same_day_shutdown_snapshots_without_consistent_session_ids_are_cumulative() {
        let root = std::env::temp_dir().join(format!(
            "bm-copilot-missing-id-{}-{}",
            std::process::id(),
            Local::now().timestamp_nanos_opt().unwrap_or_default()
        ));
        let dir = root.join("session");
        fs::create_dir_all(&dir).unwrap();
        let today = Local::now().to_rfc3339();
        let records = format!(
            "{{\"type\":\"session.shutdown\",\"timestamp\":\"{today}\",\"data\":{{\"sessionId\":\"s1\",\"modelMetrics\":{{\"gpt-5.4\":{{\"usage\":{{\"inputTokens\":70,\"outputTokens\":30}}}}}}}}}}\n{{\"type\":\"session.shutdown\",\"timestamp\":\"{today}\",\"data\":{{\"modelMetrics\":{{\"gpt-5.4\":{{\"usage\":{{\"inputTokens\":90,\"outputTokens\":30}}}}}}}}}}\n"
        );
        fs::write(dir.join("events.jsonl"), records).unwrap();
        let mut provider = JsonlProvider::new("copilot", "GitHub Copilot CLI", root.clone());
        let row = provider.sample(parse);
        assert_eq!(row["tokens_today"], 120);
        let _ = fs::remove_dir_all(root);
    }
}
