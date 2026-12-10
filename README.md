# BetterMonitor

A compact Windows taskbar monitor for system performance and OpenAI Codex. The two-row strip is an overlay beside the notification area on the primary horizontal taskbar. Explorer does not reserve space for it. Use the positioning controls if your pinned apps extend into its area.

## Run

Download the [portable Windows x64 ZIP](https://github.com/iceisnicehq/BetterMonitor/raw/refs/heads/main/portable/BetterMonitor-win-x64.zip), extract both executables into the same folder and launch **BetterMonitor.exe**. The UI starts its Rust collector in the background. Windows 10/11 x64 with .NET Framework 4.8 is required. The app runs under your Windows account.

* **Hover over the system readings** for upload and download speed, CPU, memory, GPU and disk activity. Double-click the readings to open Task Manager.
* **Hover over the Codex ring** for quota windows, local reset dates and countdowns, recent remaining allowance, and active chats with their model and reasoning effort.
* **Right-click the strip** for positioning controls and Exit. Shift + mouse wheel also moves the strip sideways. Its offset is saved in `%LOCALAPPDATA%\BetterMonitor\offset.txt`. If you already display TrafficMonitor or CodeNotch in this area, turn off their taskbar displays to free the space.

The ring shows the primary Codex window's **remaining allowance**. A dash means the reading is unavailable. The agent count includes active main and delegated turns on this PC. Hover displays use chat titles and agent metadata. Dates and countdowns use your Windows time zone.

## Data sources

The Rust collector reads local Codex metadata under `CODEX_HOME` or `%USERPROFILE%\.codex`. Quota snapshots come from the agent's own records and may lag account activity on another device. Network speeds are measured in bytes per second. Disk percentage measures activity. GPU availability depends on the Windows GPU performance counters exposed by the driver.

The collector follows Codex turn-start and completion events. A turn left open and silent ages out after six minutes, so long pauses and unclean exits can affect the count. The UI can fill in missing chat titles, model names and reasoning effort from the local read-only Codex state database. Recent quota history keeps up to 120 observed points. A plan with a single quota window supplies only that window.

The dollar amount estimates today's observed usage at standard API rates for GPT-6.2 Astra and Sol. A partial estimate can cover just the recent part of a large transcript or omit unpriced models. Your subscription bills according to its own terms. [OpenAI API pricing](https://developers.openai.com/api/docs/pricing)

## Build from source

Install the stable x64 MSVC Rust toolchain, Visual Studio C++ Build Tools, and a Windows SDK. The build uses the .NET Framework compiler and WPF libraries included with Windows.

```powershell
.\build.ps1 -Test
.\dist\BetterMonitor.exe
```

The build produces `dist\BetterMonitor-win-x64.zip`. For a one-shot data check, run `.\dist\bettermonitor-engine.exe --once` in a terminal. Its JSON includes your local chat titles.
