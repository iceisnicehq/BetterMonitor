"""Verify the shipped engine against private, temporary provider profiles."""

import datetime as dt
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile


def jsonl(path, *records):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("".join(json.dumps(row) + "\n" for row in records), encoding="utf-8")


def run(engine, env):
    frame = subprocess.check_output([engine, "--once"], env=env, timeout=30)
    assert b"private-fixture-content" not in frame
    return json.loads(frame)


def test(engine, root):
    now = dt.datetime.now(dt.timezone.utc)
    stamp = now.isoformat()
    ms = int(now.timestamp() * 1000)
    env = dict(os.environ, CODEX_HOME=str(root / "codex"), BETTERMONITOR_PROVIDERS="codex,claude,cursor,copilot,opencode")
    for key in ("claude", "cursor", "copilot", "opencode"):
        env["BETTERMONITOR_" + key.upper() + "_ROOT"] = str(root / key)

    claude = {"type": "assistant", "timestamp": stamp, "message": {
        "id": "claude-1", "model": "claude-sonnet", "stop_reason": "end_turn",
        "content": [{"text": "private-fixture-content"}],
        "usage": {"input_tokens": 20, "output_tokens": 5, "cache_read_input_tokens": 3},
    }}
    jsonl(root / "claude" / "project" / "abc.jsonl", claude, claude)
    jsonl(root / "cursor" / "project" / "agent-transcripts" / "cursor1.jsonl",
          {"role": "assistant", "timestamp": stamp, "message": {"id": "c1", "model": "composer",
           "usage": {"input_tokens": 11, "output_tokens": 2}, "content": [{"text": "private-fixture-content"}]}})
    jsonl(root / "copilot" / "session-1" / "events.jsonl", {"id": "shutdown-1", "type": "session.shutdown",
          "timestamp": stamp, "data": {"modelMetrics": {"model-a": {"usage": {"inputTokens": 100, "outputTokens": 9}}}}})

    (root / "opencode").mkdir()
    db = sqlite3.connect(root / "opencode" / "opencode.db")
    db.execute("CREATE TABLE message (id TEXT PRIMARY KEY, session_id TEXT, time_created INTEGER, time_updated INTEGER, data TEXT)")
    data = {"role": "assistant", "modelID": "oc-test", "tokens": {"input": 30, "output": 7, "cache": {"read": 4, "write": 1}},
            "time": {"created": ms, "completed": ms}, "content": "private-fixture-content"}
    db.execute("INSERT INTO message VALUES (?,?,?,?,?)", ("m1", "s1", ms, ms, json.dumps(data)))
    db.commit()
    expected = {"claude": 28, "cursor": 13, "copilot": 109, "opencode": 42}
    rows = {r["id"]: r for r in run(engine, env)["providers"]}
    assert {key: rows[key]["tokens_today"] for key in expected} == expected, rows

    # Upgraded OpenCode databases can contain both layouts. The v2 rows win.
    db.execute("CREATE TABLE session_v2 (id TEXT PRIMARY KEY, directory TEXT, parent_id TEXT, time_created INTEGER, time_updated INTEGER)")
    db.execute("CREATE TABLE session_message (id TEXT PRIMARY KEY, session_id TEXT, type TEXT, time_created INTEGER, time_updated INTEGER, data TEXT)")
    db.execute("INSERT INTO session_v2 VALUES ('s2', 'sample', NULL, ?, ?)", (ms, ms))
    data["tokens"]["output"] = 20
    data["model"] = {"id": "oc-v2"}
    db.execute("INSERT INTO session_message VALUES ('m2','s2','assistant',?,?,?)", (ms, ms, json.dumps(data)))
    db.commit()
    db.close()
    rows = {r["id"]: r for r in run(engine, env)["providers"]}
    assert rows["opencode"]["tokens_today"] == 55, rows["opencode"]

    env["BETTERMONITOR_PROVIDERS"] = ""
    frame = run(engine, env)
    assert not frame["codex"]["agents"]
    assert all(not row["available"] and row["tokens_today"] is None for row in frame["providers"])
    print("Provider fixtures passed for all four additional agents, OpenCode v2, and system-only mode.")


if __name__ == "__main__":
    executable = Path(sys.argv[1] if len(sys.argv) > 1 else "dist/bettermonitor-engine.exe").resolve()
    with tempfile.TemporaryDirectory() as work:
        test(executable, Path(work))
