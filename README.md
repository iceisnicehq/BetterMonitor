# BetterMonitor Agents for TrafficMonitor

TrafficMonitor draws the Windows taskbar readings. BetterMonitor adds a native **Agent status** item with a quota ring, the percentage remaining and the number of active agents. Hover over the item to see usage details. The taskbar item draws directly onto TrafficMonitor's surface and follows its font and text color.

## Download

| Choose this if… | Portable Windows x64 download |
|---|---|
| You already have TrafficMonitor and want to keep your setup | [Plugin only](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-TrafficMonitor-x64.zip) |
| You want a ready-to-run copy with the taskbar layout configured | [TrafficMonitor with the plugin](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-win-x64.zip) |

Both downloads include the same plugin. The complete package uses the official **TrafficMonitor V1.86 x64 Lite** binary and includes its skins and translations. The agent helper uses .NET Framework 4.8. [Release notes and SHA-256 files](https://github.com/iceisnicehq/BetterMonitor/releases)

The bundled TrafficMonitor Lite x64 host imports `mfc140u.dll`, `MSVCP140.dll`, and `VCRUNTIME140_1.dll`, so the complete package requires Microsoft's x64 Visual C++ v14 Redistributable; [install the latest x64 package](https://aka.ms/vc14/vc_redist.x64.exe) if it is not already present.

## Install

**Existing TrafficMonitor V1.86 x64 (standard or Lite)**

1. From TrafficMonitor's tray menu, choose **Exit**.
2. Extract the plugin-only ZIP, then copy its **plugins** folder into the folder containing your existing **TrafficMonitor.exe**. Merge the folders. The DLL should end up at `plugins\BetterMonitorAgents.dll`, with its two helper executables in `plugins\BetterMonitor\`.
3. Start **TrafficMonitor.exe**. In the taskbar window's **Display settings**, enable **Agent status** and place it after the system readings. The separate quota and count items are also available if you prefer a different arrangement.

**New portable copy**

1. Extract the complete ZIP into a writable folder such as Downloads. Open the extracted folder before launching.
2. Exit any other running TrafficMonitor copy, then run **TrafficMonitor\TrafficMonitor.exe**. TrafficMonitor permits one instance per Windows session.
3. The included preset uses the native notification icon and a transparent two-row taskbar display with **11 pt Segoe UI**. Upload/download, CPU/RAM, GPU/disk and agent status sit in four columns. GPU and disk availability depends on the device's Windows counters.

If upgrading from standalone BetterMonitor v0.2, exit it using its tray menu. In v0.1, right-click its strip and choose **Exit**. TrafficMonitor starts and stops the new agent helper automatically.

## Font, spacing and behavior

| Setting | Where to change it |
|---|---|
| Text size and typeface across the strip | TrafficMonitor **Options → Taskbar Window Settings → Choose Font**. |
| Background | Enable **Background transparent** in the same page. |
| Space between columns or rows | Set TrafficMonitor's **Item spacing** and **Vertical Margin**. |
| Which items appear and their order | Open TrafficMonitor's taskbar **Display settings**. With the six system readings enabled, putting **Agent status** last gives the ring the full two-row height. |
| Padding around the agent item, icon-to-text gap, or an agent-only font size | Open **BetterMonitor** in TrafficMonitor's **Plug-in Manage** dialog and choose its options. Font size **0** inherits the host font. The plugin also supports its own hover delay and activity animation settings. |
| Memory notifications and double-click actions | Use TrafficMonitor's own options. The complete package presets the RAM threshold to **95%** and the system-stat double-click action to **Task Manager**. |

TrafficMonitor controls the taskbar window's placement, size and notification icon. Use its tray **Exit** command to close the application. Remove the plugin by quitting TrafficMonitor and deleting only `plugins\BetterMonitorAgents.dll` and `plugins\BetterMonitor\`.

## Agent hover

Codex is selected on first use. Choose any combination of the five providers and, if needed, their local data folders in the plugin options. Hovering over agent status opens the agent details panel. Click the agent item to pin or dismiss it. The helper collects agent data while TrafficMonitor collects the system readings.

| Provider | What the local data supplies |
|---|---|
| **Codex** | Plan, recorded quota windows, local reset dates and countdowns, allowance history, and active chats with model and reasoning effort. Reads `CODEX_HOME` or `%USERPROFILE%\.codex`. |
| **Claude Code** | Token counts and model from project JSONL. With default paths, fresh Claude Desktop history can also supply five-hour and weekly allowance. |
| **GitHub Copilot CLI** | Model usage from local session shutdowns. Totals are attributed to the shutdown date. |
| **Cursor** | Token counts when an agent transcript includes dated, metered replies. |
| **OpenCode** | Observed assistant-message tokens from its local SQLite database. Supports the v1 and v2 layouts. |

Vorssaint's pinned [CodexReader.swift](https://github.com/vorssaint/vorssaint-utils/blob/fe2010cc7c76bad6fcaab035b37355da989f7553/Sources/Vorssaint/Services/AgentUsage/Harness/CodexReader.swift) uses task start and finish events to track open turns and rate-limit events to update allowance windows.

The ring represents the primary Codex window's **remaining** percentage. Missing or expired readings appear as dashes. A chat left open and silent can age out of the active count. The Codex cost estimate uses observed tokens at standard API rates for supported models, and may be partial. Chat titles are screened before display. When a safe title is unavailable, the panel uses an agent nickname or short chat ID.

The host can store its settings beside its executable in a writable portable installation. BetterMonitor's provider preferences live in `%LOCALAPPDATA%\BetterMonitor`. [TrafficMonitor's configuration guide](https://github.com/zhongyang219/TrafficMonitor/blob/V1.86/README_en-us.md)

## Build on Windows

Install the x64 MSVC Rust toolchain, Visual Studio C++ Build Tools, and a Windows SDK. The plugin links its C++ runtime statically. The helper uses the .NET Framework compiler and WPF libraries supplied with Windows.

```powershell
.\build.ps1 -Test
py -3.11 tools/package-trafficmonitor.py --addon dist/v0.3.0/BetterMonitor-TrafficMonitor-x64.zip --out dist/v0.3.0/BetterMonitor-win-x64.zip
```

The packaging script accepts Python 3.11 or newer. It checks the SHA-256 of the pinned upstream ZIP. Pass `--host PATH` to supply a local copy. The plugin-only build does not require the host download.

## Credits

* **TrafficMonitor** by Zhong Yang supplies the application, taskbar UI, system monitoring, alerts and plugin ABI. The bundled host is the upstream release. Its original license is included. [TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) · [V1.86 release](https://github.com/zhongyang219/TrafficMonitor/releases/tag/V1.86)
* **Vorssaint Utils** informed local agent activity and quota tracking. **CodeNotch** inspired the remaining-allowance ring. [Vorssaint Utils](https://github.com/vorssaint/vorssaint-utils) · [CodeNotch](https://github.com/vinzdg/codenotch)
* **ClaudeUsageTray** documented Claude Desktop's Windows history locations. **Simple Icons** supplied the OpenAI mark. [ClaudeUsageTray](https://github.com/jcyrio/ClaudeUsageTray) · [Asset and license details](NOTICE.md)
