mod codex;
mod providers;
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
const PROVIDER_STARTUP_DEADLINE: Duration = Duration::from_secs(5);

fn main() {
    let arg = std::env::args()
        .nth(1)
        .unwrap_or_else(|| "--stream".to_owned());
    match arg.as_str() {
        "--version" | "-V" | "-v" => println!("bettermonitor-engine {}", env!("CARGO_PKG_VERSION")),
        "--once" | "--snapshot" => run_once(),
        "--stream" => run_stream(),
        "--agents-stream" => run_agents_stream(),
        _ => {
            eprintln!("Usage: bettermonitor-engine [--stream|--agents-stream|--once|--snapshot|--version]");
            std::process::exit(2);
        }
    }
}

fn initial_snapshot(enabled: bool) -> (Value, Vec<Value>) {
    let codex = json!({
        "status": if enabled { "Reading Codex sessions" } else { "Codex disabled" },
        "plan": null, "primary": null, "secondary": null,
        "history": [], "agents": [], "cost_today_usd": null,
        "cost_partial": false, "observed_at": null,
    });
    (codex, providers::empty_rows())
}

/// Keeps potentially slow filesystem scans off the system sample loop.
fn start_provider_worker(
    config: providers::Config,
) -> (Arc<Mutex<(Value, Vec<Value>)>>, Arc<AtomicBool>) {
    let (initial_codex, initial_providers) = initial_snapshot(config.codex_enabled());
    let latest = Arc::new(Mutex::new((initial_codex, initial_providers)));
    let ready = Arc::new(AtomicBool::new(false));
    let worker_latest = Arc::clone(&latest);
    let worker_ready = Arc::clone(&ready);
    let interval = config.interval;
    let _ = thread::Builder::new()
        .name("provider-sampler".to_owned())
        .spawn(move || {
            let mut monitor = providers::Monitor::new(config);
            loop {
                let snapshot = monitor.sample();
                if let Ok(mut current) = worker_latest.lock() {
                    *current = snapshot;
                }
                worker_ready.store(true, Ordering::Release);
                thread::sleep(interval);
            }
        });
    (latest, ready)
}

fn read_latest(latest: &Arc<Mutex<(Value, Vec<Value>)>>) -> (Value, Vec<Value>) {
    latest
        .lock()
        .map(|value| value.clone())
        .unwrap_or_else(|_| initial_snapshot(false))
}

fn make_frame(system: &mut system::SystemMonitor, snapshot: (Value, Vec<Value>)) -> Value {
    json!({ "system": system.sample(), "codex": snapshot.0, "providers": snapshot.1 })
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
    let config = providers::Config::from_env();
    let (latest, ready) = start_provider_worker(config);
    let deadline = Instant::now() + PROVIDER_STARTUP_DEADLINE;
    while !ready.load(Ordering::Acquire) && Instant::now() < deadline {
        thread::sleep(Duration::from_millis(25));
    }
    let frame = make_frame(&mut system, read_latest(&latest));
    let stdout = io::stdout();
    let mut out = io::BufWriter::new(stdout.lock());
    if let Err(error) = write_frame(&mut out, &frame) {
        if error.kind() != io::ErrorKind::BrokenPipe {
            eprintln!("Could not write snapshot: {error}");
        }
    }
}

fn run_stream() {
    let config = providers::Config::from_env();
    let interval = config.interval;
    let (latest, _) = start_provider_worker(config);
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
        let frame = make_frame(&mut system, read_latest(&latest));
        if let Err(error) = write_frame(&mut out, &frame) {
            if error.kind() != io::ErrorKind::BrokenPipe {
                eprintln!("Could not write stream frame: {error}");
            }
            break;
        }
        next += interval;
        let now = Instant::now();
        if next > now {
            thread::sleep(next - now);
        } else {
            next = now;
        }
    }
}

/// Stream agent readings for the TrafficMonitor plugin without starting any
/// system counters. The plugin owns system sampling through TrafficMonitor.
fn run_agents_stream() {
    let config = providers::Config::from_env();
    let interval = config.interval;
    let (latest, _) = start_provider_worker(config);
    let stdin_closed = Arc::new(AtomicBool::new(false));
    let closed = Arc::clone(&stdin_closed);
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

    let mut out = io::BufWriter::new(io::stdout().lock());
    let mut next = Instant::now();
    loop {
        if stdin_closed.load(Ordering::Acquire) {
            break;
        }
        let snapshot = read_latest(&latest);
        let frame = json!({ "system": {}, "codex": snapshot.0, "providers": snapshot.1 });
        if let Err(error) = write_frame(&mut out, &frame) {
            if error.kind() != io::ErrorKind::BrokenPipe {
                eprintln!("Could not write agent stream frame: {error}");
            }
            break;
        }
        next += interval;
        let now = Instant::now();
        if next > now {
            thread::sleep(next - now);
        } else {
            next = now;
        }
    }
}
