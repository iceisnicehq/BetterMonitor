mod codex;
mod system;

use serde_json::{json, Value};
use std::{
    io::{self, BufRead, Write},
    sync::{
        atomic::{AtomicBool, Ordering},
        Arc, Mutex,
    },
    thread,
    time::{Duration, Instant},
};

const SAMPLE_INTERVAL: Duration = Duration::from_secs(1);
const CODEX_INTERVAL: Duration = Duration::from_secs(2);
const CODEX_STARTUP_DEADLINE: Duration = Duration::from_secs(5);

fn main() {
    let arg = std::env::args()
        .nth(1)
        .unwrap_or_else(|| "--stream".to_owned());
    match arg.as_str() {
        "--version" | "-V" | "-v" => println!("bettermonitor-engine {}", env!("CARGO_PKG_VERSION")),
        "--once" | "--snapshot" => run_once(),
        "--stream" => run_stream(),
        _ => {
            eprintln!("Usage: bettermonitor-engine [--stream|--once|--snapshot|--version]");
            std::process::exit(2);
        }
    }
}

fn initial_codex_snapshot() -> Value {
    json!({
        "status": "Reading Codex sessions",
        "plan": null,
        "primary": null,
        "secondary": null,
        "history": [],
        "agents": [],
        "cost_today_usd": null,
        "cost_partial": false,
        "observed_at": null,
    })
}

/// Keeps potentially slow filesystem scans off the one-second system sample
/// loop. Consumers always receive the most recent complete snapshot.
fn start_codex_worker() -> (Arc<Mutex<Value>>, Arc<AtomicBool>) {
    let latest = Arc::new(Mutex::new(initial_codex_snapshot()));
    let ready = Arc::new(AtomicBool::new(false));
    let worker_latest = Arc::clone(&latest);
    let worker_ready = Arc::clone(&ready);
    let _ = thread::Builder::new()
        .name("codex-sampler".to_owned())
        .spawn(move || {
            let mut monitor = codex::CodexMonitor::new();
            loop {
                let snapshot = monitor.sample();
                if let Ok(mut current) = worker_latest.lock() {
                    *current = snapshot;
                }
                worker_ready.store(true, Ordering::Release);
                thread::sleep(CODEX_INTERVAL);
            }
        });
    (latest, ready)
}

fn read_latest_codex(latest: &Arc<Mutex<Value>>) -> Value {
    latest
        .lock()
        .map(|value| value.clone())
        .unwrap_or_else(|_| initial_codex_snapshot())
}

fn make_frame(system: &mut system::SystemMonitor, codex: Value) -> Value {
    json!({ "system": system.sample(), "codex": codex })
}

fn write_frame(out: &mut impl Write, frame: &Value) -> io::Result<()> {
    serde_json::to_writer(&mut *out, frame)?;
    out.write_all(b"\n")?;
    out.flush()
}

fn warm_system(system: &mut system::SystemMonitor) {
    // Prime CPU deltas and PDH counters, then allow rate counters to accrue.
    let _ = system.sample();
    thread::sleep(SAMPLE_INTERVAL);
}

fn run_once() {
    let mut system = system::SystemMonitor::new();
    warm_system(&mut system);
    let (latest, ready) = start_codex_worker();
    let deadline = Instant::now() + CODEX_STARTUP_DEADLINE;
    while !ready.load(Ordering::Acquire) && Instant::now() < deadline {
        thread::sleep(Duration::from_millis(25));
    }
    let frame = make_frame(&mut system, read_latest_codex(&latest));
    let stdout = io::stdout();
    let mut out = io::BufWriter::new(stdout.lock());
    if let Err(error) = write_frame(&mut out, &frame) {
        if error.kind() != io::ErrorKind::BrokenPipe {
            eprintln!("Could not write snapshot: {error}");
        }
    }
}

fn run_stream() {
    let (latest, _) = start_codex_worker();
    let stdin_closed = Arc::new(AtomicBool::new(false));
    let closed = Arc::clone(&stdin_closed);
    // The WPF launcher closes the pipe when it exits. Watching stdin also
    // prevents an orphaned stream process if its owner forgets to kill it.
    let _ = thread::Builder::new()
        .name("stdin-watch".to_owned())
        .spawn(move || {
            let stdin = io::stdin();
            let mut input = stdin.lock();
            let mut line = String::new();
            loop {
                line.clear();
                match input.read_line(&mut line) {
                    Ok(0) | Err(_) => {
                        closed.store(true, Ordering::Release);
                        break;
                    }
                    Ok(_) => {}
                }
            }
        });

    let mut system = system::SystemMonitor::new();
    let mut out = io::BufWriter::new(io::stdout().lock());
    let mut next = Instant::now();
    loop {
        if stdin_closed.load(Ordering::Acquire) {
            break;
        }
        let frame = make_frame(&mut system, read_latest_codex(&latest));
        if let Err(error) = write_frame(&mut out, &frame) {
            if error.kind() != io::ErrorKind::BrokenPipe {
                eprintln!("Could not write stream frame: {error}");
            }
            break;
        }
        next += SAMPLE_INTERVAL;
        let now = Instant::now();
        if next > now {
            thread::sleep(next - now);
        } else {
            next = now;
        }
    }
}
