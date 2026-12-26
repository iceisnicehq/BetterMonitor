"""Exercise Codex title screening against a disposable SQLite database."""
import datetime as dt
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile


def test(engine, root):
    stamp = dt.datetime.now(dt.timezone.utc).isoformat()
    sessions = root / "sessions"
    sessions.mkdir()
    # name, title, first message, expected display name (None means fallback)
    rows = [
        (None, "Private note…", "private note contents", None),
        (None, "Приватная запись…", "приватная запись с подробностями", None),
        (None, "Private\u00a0note...", "PRIVATE note contents", None),
        ("\ufeffПРИВАТНАЯ\u200bзапись", "Safe fallback", "Приватная запись", "Safe fallback"),
        (None, "Private\u202fnote", "private\t note", None),
        (None, "Secrets...end", "Secrets and the rest", None),
        (None, "Café", "Cafe\u0301 details", None),
        (None, "PRIVATE", "ＰＲＩＶＡＴＥ text", None),
        (None, "Public project", None, None),
        ("Renamed thread", "Private note", "Private note", "Renamed thread"),
        (None, "Настройки монитора", "Сделай новый интерфейс", "Настройки монитора"),
        (None, "Normal title", "Unrelated message", "Normal title"),
    ]
    db = sqlite3.connect(root / "state_5.sqlite")
    try:
        db.execute("CREATE TABLE threads(id TEXT PRIMARY KEY, name TEXT, title TEXT, "
                   "first_user_message TEXT, model TEXT, reasoning_effort TEXT)")
        expected = {}
        for n, (name, title, first, safe) in enumerate(rows):
            key = f"{n:08d}-aaaa-bbbb-cccc-123456789abc"
            expected[key] = safe or f"Chat · {key[:8]}"
            db.execute("INSERT INTO threads VALUES(?,?,?,?,?,?)",
                       (key, name, title, first, "fixture-model", "high"))
            event = {"timestamp": stamp, "type": "event_msg", "payload": {"type": "task_started"}}
            (sessions / f"rollout-{key}.jsonl").write_text(json.dumps(event) + "\n", encoding="utf-8")
        db.commit()
    finally:
        db.close()

    env = dict(os.environ, CODEX_HOME=str(root), BETTERMONITOR_CODEX_ROOT=str(root),
               BETTERMONITOR_PROVIDERS="codex")
    data = json.loads(subprocess.check_output([engine, "--once"], env=env, timeout=30))
    agents = data["codex"]["agents"]
    actual = {agent["id"]: agent["title"] for agent in agents}
    mismatches = [i for i, key in enumerate(expected) if actual.get(key) != expected[key]]
    assert not mismatches, f"Incorrectly screened fixture rows {mismatches}"
    assert len(agents) == len(expected)
    assert all(item["model"] == "fixture-model" and item["effort"] == "high" for item in agents)


if __name__ == "__main__":
    executable = Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(prefix="bettermonitor-titles-") as work:
        test(executable, Path(work))
    print("Codex metadata title screening passed on synthetic SQLite and JSONL files.")
