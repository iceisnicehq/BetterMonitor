use super::jsonl::{self, Event, JsonlProvider};
use serde::Deserialize;
use serde_json::Value;
use std::path::PathBuf;

pub struct Provider(JsonlProvider);
impl Provider {
    pub fn new(root: PathBuf) -> Self {
        Self(JsonlProvider::new("cursor", "Cursor", root))
    }
    pub fn sample(&mut self) -> Value {
        self.0.sample(parse)
    }
}

#[derive(Deserialize)]
struct Record {
    role: Option<String>,
    #[serde(rename = "type")]
    kind: Option<String>,
    timestamp: Option<jsonl::TimeValue>,
    date: Option<jsonl::TimeValue>,
    id: Option<String>,
    message: Option<Message>,
}
#[derive(Deserialize)]
struct Message {
    id: Option<String>,
    model: Option<String>,
    timestamp: Option<jsonl::TimeValue>,
    usage: Option<Usage>,
}
#[derive(Deserialize)]
struct Usage {
    input_tokens: Option<u64>,
    output_tokens: Option<u64>,
    cache_read_input_tokens: Option<u64>,
    cache_creation_input_tokens: Option<u64>,
    model: Option<String>,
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
        let mut n = 0u64;
        let mut found = false;
        for x in a.into_iter().flatten() {
            n = n.saturating_add(x);
            found = true
        }
        found.then_some(n)
    });
    let kind = v.kind.as_deref();
    Event {
        tokens,
        model: usage
            .and_then(|u| u.model.clone())
            .or_else(|| msg.as_ref().and_then(|m| m.model.clone())),
        at: jsonl::timestamp(
            v.timestamp
                .as_ref()
                .or(v.date.as_ref())
                .or_else(|| msg.as_ref().and_then(|m| m.timestamp.as_ref())),
        ),
        id: msg.as_ref().and_then(|m| m.id.clone()).or(v.id),
        active: if kind == Some("turn_ended") {
            Some(false)
        } else if v.role.as_deref() == Some("assistant") {
            Some(true)
        } else {
            None
        },
        cumulative: true,
    }
}

#[cfg(test)]
mod tests {
    use super::parse;
    #[test]
    fn reads_transcript_usage_when_present_and_leaves_other_transcripts_unknown() {
        let with=br#"{"role":"assistant","date":"2026-12-10T12:00:00Z","message":{"id":"m1","model":"composer-2","usage":{"input_tokens":12,"output_tokens":5},"content":[{"text":"SECRET"}]}}"#;
        assert_eq!(parse(with).tokens, Some(17));
        let without = br#"{"role":"assistant","message":{"content":[{"text":"secret"}]}}"#;
        assert_eq!(parse(without).tokens, None);
    }
}
