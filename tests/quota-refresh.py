"""Exercise Codex quota refresh through the engine's live agent stream."""

import datetime as dt
import json
import os
from pathlib import Path
import queue
import subprocess
import sys
import tempfile
import threading
import time


def iso(epoch):
    return dt.datetime.fromtimestamp(epoch, dt.timezone.utc).isoformat()


def quota(when, used, reset, secondary="omit"):
    limits = {
        "limit_id": "codex",
        "plan_type": "plus",
        "primary": {
            "used_percent": used,
            "window_minutes": 10080,
            "resets_at": reset,
        },
    }
    if secondary != "omit":
        limits["secondary"] = secondary
    return {
        "type": "event_msg",
        "timestamp": iso(when),
        "payload": {"type": "token_count", "rate_limits": limits},
    }


def append_jsonl(path, *records):
    with path.open("a", encoding="utf-8", newline="\n") as stream:
        for record in records:
            stream.write(json.dumps(record, separators=(",", ":")) + "\n")


def read_frames(process, frames):
    try:
        for line in process.stdout:
            frames.put(json.loads(line))
    except (OSError, ValueError):
        pass


def same_second(engine, root):
    """One reading for the ring, the last graph point and today's usage."""
    now = int(time.time())
    midnight = int(dt.datetime.now().replace(hour=0, minute=0, second=0, microsecond=0).timestamp())
    ts = max(now - 3, midnight)
    reset = now + 86400
    for order in [(0.1, 0.9), (0.9, 0.1)]:
        home = root / ("forward" if order[0] < order[1] else "reverse")
        sessions = home / "sessions"
        sessions.mkdir(parents=True)
        append_jsonl(sessions / "turn.jsonl", quota(midnight - 60, 10, reset),
                     *(quota(ts + n, 11 if n < .5 else 14, reset) for n in order))
        env = dict(os.environ, CODEX_HOME=str(home), BETTERMONITOR_CODEX_ROOT=str(home),
                   BETTERMONITOR_PROVIDERS="codex")
        data = json.loads(subprocess.check_output([engine, "--once"], env=env, timeout=30))["codex"]
        observed = (data["primary"]["used_pct"], data["history"][-1]["remaining"],
                    data["used_today_pct"], data["observed_at"])
        assert observed == (14, 86, 4, ts), (order, observed)


def test(engine, root):
    now = int(time.time())
    codex_home = root / "codex"
    yesterday = dt.datetime.fromtimestamp(now - 86400, dt.timezone.utc)
    old_dir = codex_home / "sessions" / yesterday.strftime("%Y") / yesterday.strftime("%m") / yesterday.strftime("%d")
    old_dir.mkdir(parents=True)
    old_path = old_dir / "rollout-12345678-aaaa-bbbb-cccc-123456789abc.jsonl"

    env = dict(os.environ)
    env.update(
        CODEX_HOME=str(codex_home),
        BETTERMONITOR_PROVIDERS="codex",
        BETTERMONITOR_INTERVAL_MS="1000",
    )
    process = subprocess.Popen(
        [str(engine), "--agents-stream"],
        env=env,
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        bufsize=1,
    )
    frames = queue.Queue()
    reader = threading.Thread(target=read_frames, args=(process, frames), daemon=True)
    reader.start()
    last = None

    def wait_for(predicate, timeout, description):
        nonlocal last
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            try:
                last = frames.get(timeout=min(0.5, max(0.01, deadline - time.monotonic())))
            except queue.Empty:
                if process.poll() is not None:
                    error = process.stderr.read()
                    raise AssertionError(f"engine exited while waiting for {description}: {error}")
                continue
            if predicate(last["codex"]):
                return last["codex"]
        raise AssertionError(f"timed out waiting for {description}; latest frame was {last}")

    try:
        # With no quota record, absence must stay unknown rather than be guessed as full.
        empty = wait_for(lambda data: data["status"] != "Reading Codex sessions", 8, "initial snapshot")
        assert empty["primary"] is None, empty

        append_jsonl(
            old_path,
            quota(
                now - 86400,
                83,
                now + 86400,
                {"used_percent": 12, "window_minutes": 10080, "resets_at": now + 172800},
            ),
        )
        first = wait_for(
            lambda data: data["primary"] is not None and data["primary"]["used_pct"] == 83,
            8,
            "yesterday's quota",
        )
        assert first["primary"]["reset_at"] > int(time.time()), first
        assert first["secondary"] is not None, first

        today = dt.datetime.now(dt.timezone.utc)
        today_dir = codex_home / "sessions" / today.strftime("%Y") / today.strftime("%m") / today.strftime("%d")
        today_dir.mkdir(parents=True, exist_ok=True)
        live_path = today_dir / "rollout-87654321-bbbb-cccc-dddd-123456789abc.jsonl"
        early_reset_at = now + 20
        append_jsonl(
            live_path,
            {
                "type": "event_msg",
                "timestamp": iso(now),
                "payload": {"type": "task_started", "turn_id": "stream-test"},
            },
            quota(now, 0, early_reset_at),
        )
        refreshed = wait_for(
            lambda data: data["primary"] is not None
            and data["primary"]["reset_at"] == early_reset_at,
            12,
            "early reset from fresh session",
        )
        assert refreshed["primary"]["used_pct"] == 0, refreshed
        assert refreshed["primary"]["estimated_reset"] is False, refreshed
        assert refreshed["secondary"] is None, refreshed

        # A real debit in that same live session replaces the reset snapshot.
        append_jsonl(live_path, quota(now + 2, 22, early_reset_at))
        debited = wait_for(
            lambda data: data["primary"] is not None and data["primary"]["used_pct"] == 22,
            5,
            "live debit",
        )
        assert debited["secondary"] is None, debited

        # A replay from the expired previous cycle has a later record timestamp,
        # but its own reset deadline proves it stale. A subsequent live event
        # acts as a processing barrier and must remain the visible value.
        append_jsonl(
            live_path,
            quota(now + 3, 83, now + 1),
            quota(now + 4, 25, early_reset_at),
        )
        after_replay = wait_for(
            lambda data: data["primary"] is not None
            and data["observed_at"] == now + 4,
            5,
            "post-replay live event",
        )
        assert after_replay["primary"]["used_pct"] == 25, after_replay

        estimated = wait_for(
            lambda data: data["primary"] is not None and data["primary"]["estimated_reset"],
            max(12, early_reset_at - int(time.time()) + 8),
            "known deadline expiry",
        )
        assert estimated["primary"]["used_pct"] == 0, estimated
        assert estimated["primary"]["reset_at"] > int(time.time()), estimated

        observed_at = int(time.time())
        real_reset = observed_at + 3600
        append_jsonl(live_path, quota(observed_at, 9, real_reset))
        real = wait_for(
            lambda data: data["primary"] is not None
            and data["primary"]["used_pct"] == 9
            and data["observed_at"] == observed_at,
            5,
            "real observation after estimated reset",
        )
        assert real["primary"]["estimated_reset"] is False, real
        assert real["primary"]["reset_at"] == real_reset, real
        assert real["secondary"] is None, real
    finally:
        process.terminate()
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=5)


if __name__ == "__main__":
    executable = Path(sys.argv[1] if len(sys.argv) > 1 else "target/debug/bettermonitor-engine.exe").resolve()
    with tempfile.TemporaryDirectory(prefix="bettermonitor-quota-refresh-") as temp:
        same_second(executable, Path(temp))
        test(executable, Path(temp))
    print("Codex quota refresh stream regression passed.")
