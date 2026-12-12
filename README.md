# BetterMonitor Agents for TrafficMonitor

TrafficMonitor draws the Windows taskbar readings. BetterMonitor adds a native **Agent status** item with a quota ring, the percentage remaining and the number of active agents. Hover over the item to see usage details. The taskbar item draws directly onto TrafficMonitor's surface and follows its font and text color.

## Download

| Choose this if… | Portable Windows x64 download |
|---|---|
| You already have TrafficMonitor and want to keep your setup | [Plugin only](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-TrafficMonitor-x64.zip) |
| You want a ready-to-run copy with the taskbar layout configured | [TrafficMonitor with the plugin](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-win-x64.zip) |

Both downloads include the same plugin. The complete package uses the official **TrafficMonitor V1.86 x64 Lite** binary and includes its skins and translations. The agent helper uses .NET Framework 4.8. [Release notes and SHA-256 files](https://github.com/iceisnicehq/BetterMonitor/releases)

The bundled TrafficMonitor executable also requires Microsoft's Visual C++ v14 runtime. If Windows reports a missing runtime DLL, install the x64 package. [Download the Microsoft runtime](https://aka.ms/vc14/vc_redist.x64.exe)

## Install

**Existing TrafficMonitor V1.86 x64 (standard or Lite)**

1. From TrafficMonitor's tray menu, choose **Exit**.
2. Extract **BetterMonitor-TrafficMonitor-x64.zip**. Copy its **plugins** folder into the folder containing your existing **TrafficMonitor.exe**. Merge folders and replace older BetterMonitor files if prompted. The DLL should end up at `plugins\BetterMonitorAgents.dll`, with its two helper executables in `plugins\BetterMonitor\`.
3. Start **TrafficMonitor.exe**. In the taskbar window's **Display settings**, enable **Agent status** and place it after the system readings. The separate quota and count items are also available if you prefer a different arrangement.

**New portable copy**

1. Extract the complete ZIP into a writable folder such as Downloads. Open the extracted folder before launching.
2. Exit any other running TrafficMonitor copy, then run **TrafficMonitor\TrafficMonitor.exe**. TrafficMonitor permits one instance per Windows session.
3. The portable preset places the readings on the left of a centered Windows 11 taskbar. Upload/download, CPU/RAM, GPU/disk and agent status sit in four columns on the transparent taskbar, in **11 pt Segoe UI**. GPU and disk availability depend on the device's Windows counters.

If upgrading from standalone BetterMonitor v0.2, exit it using its tray menu. In v0.1, right-click its strip and choose **Exit**. TrafficMonitor starts and stops the new agent helper automatically.

## Optional CPU and GPU temperatures

[Download the number-only temperature plugin](https://github.com/iceisnicehq/BetterMonitor/raw/refs/heads/main/portable/BetterMonitor-Temperatures-x64.zip) for **regular TrafficMonitor V1.86 x64**. It uses TrafficMonitor's own LibreHardwareMonitor sensors. HWiNFO can stay closed. The Lite edition lacks these sensors.

1. Exit TrafficMonitor and merge the ZIP's `plugins` folder next to `TrafficMonitor.exe`. Start TrafficMonitor again.
2. In **Options → General Settings → Hardware Monitoring**, enable CPU and GPU. Select the CPU sensor you want TrafficMonitor to use.
3. In the taskbar **Display settings**, check **CPU °C (number)** followed by **GPU °C (number)**. Leave the built-in temperature items unchecked and **Horizontal arrange** off. Put the pair first, or place it just before **Agent status** if you have six other readings.

The upper number shows CPU temperature in AMD red (`#ED1C24`). The lower number shows GPU temperature in NVIDIA green (`#76B900`). Both are whole degrees Celsius. The plugin draws the colors even when TrafficMonitor uses a single text color. A missing sensor shows `--`. The plugin is independent of the agent add-on.

To build the DLL, run `./tools/build-plugin.ps1 -Temperatures -Test -OutputDirectory dist/temperatures`.

## Move the readings

Open the TrafficMonitor tray menu, choose **Options → Taskbar Window Settings**, then enable **Taskbar window appears to the left of the taskbar**. This changes the position of the whole strip. Use the taskbar window's **Display settings** to reorder individual readings.

On Windows 11, **Settings related to Windows11 → Window horizontal offset** lets you fine-tune the position. Negative values move the strip left. When Windows itself left-aligns the app icons, TrafficMonitor V1.86 keeps its anchor by the notification area and still applies the horizontal offset. If you also run CodeNotch, its separate taskbar indicator can be closed from CodeNotch.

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

![Codex popup with sample quota and scrollable active chats](docs/images/codex-popup.png)

Hover over the Codex mark to open the dark, rounded usage panel. Move onto the panel to read or scroll. Move away from both the panel and the item to close it. Plugin options control background translucency, animation and hover delay. The quota ring changes from green through amber to red as the remaining allowance falls. A moving highlight indicates that a chat is working.

Open **Plug-in Manage → BetterMonitor → Options** in TrafficMonitor. Enable **Frosted glass** and adjust **Transparency** (0–85%) and **Blur strength** (0–60 DIP). Save and reopen the popup. Higher transparency shows more of the desktop. Higher blur softens more detail. The effect uses an in-memory image of the area directly behind the popup when it opens. The image stays fixed during that hover and is released on close. Windows transparency and high-contrast settings take precedence.

Codex is the default provider. Scroll inside **Active chats** to see longer lists. The allowance, reset time and chat count stay visible. Other providers appear during active work if you have enabled them. To show recorded usage from an idle provider, turn on **Include usage from idle providers** in the plugin options. This also covers providers whose local files report usage after a session closes.

| Provider | What the local data supplies |
|---|---|
| **Codex** | Plan, recorded quota windows, local reset dates and countdowns, allowance history, and active chats with model and reasoning effort. Reads `CODEX_HOME` or `%USERPROFILE%\.codex`. |
| **Claude Code** | Token counts and model from project JSONL. With default paths, fresh Claude Desktop history can also supply five-hour and weekly allowance. |
| **GitHub Copilot CLI** | Model usage from local session shutdowns. Totals are attributed to the shutdown date. |
| **Cursor** | Token counts when an agent transcript includes dated, metered replies. |
| **OpenCode** | Observed assistant-message tokens from its local SQLite database. Supports the v1 and v2 layouts. |

Vorssaint's pinned [CodexReader.swift](https://github.com/vorssaint/vorssaint-utils/blob/fe2010cc7c76bad6fcaab035b37355da989f7553/Sources/Vorssaint/Services/AgentUsage/Harness/CodexReader.swift) uses task start and finish events to track open turns and rate-limit events to update allowance windows.

The ring shows the **remaining** percentage in the primary Codex window. With **Refresh limits through signed-in Codex** enabled, the plugin asks the local Codex app server for account limits when session records are stale. This can contact OpenAI through Codex. Disable it for local logs only. A newer reading takes precedence, including an early reset. When a known deadline passes without fresh data, the panel labels the 100% reading as an estimate until Codex confirms the allowance. Missing quota data appears as dashes. [Codex account limits](https://learn.chatgpt.com/docs/app-server)

**Agents run today** counts distinct Codex chats and subagents with activity since local midnight. Multiple turns in one chat count once. **Used today** tracks changes in the primary allowance, including usage across resets. The daily figures come from local session records. A trailing `+` marks a minimum count and `≈` marks an estimated percentage when records are incomplete.

A chat left open and silent can age out of the active count. Chat titles are screened before display. When a safe title is unavailable, the panel uses an agent nickname or short chat ID.

The host can store its settings beside its executable in a writable portable installation. BetterMonitor's provider preferences live in `%LOCALAPPDATA%\BetterMonitor`. [TrafficMonitor's configuration guide](https://github.com/zhongyang219/TrafficMonitor/blob/V1.86/README_en-us.md)

## Build on Windows

Install the x64 MSVC Rust toolchain, Visual Studio C++ Build Tools, and a Windows SDK. The plugin links its C++ runtime statically. The helper uses the .NET Framework compiler and WPF libraries supplied with Windows.

```powershell
.\build.ps1 -Test
py -3.11 tools/package-trafficmonitor.py --addon dist/v0.5.1/BetterMonitor-TrafficMonitor-x64.zip --out dist/v0.5.1/BetterMonitor-win-x64.zip
```

The packaging script accepts Python 3.11 or newer. It checks the SHA-256 of the pinned upstream ZIP. Pass `--host PATH` to supply a local copy. The plugin-only build does not require the host download.

## Credits

* **TrafficMonitor** by Zhong Yang supplies the application, taskbar UI, system monitoring, alerts and plugin ABI. The bundled host is the upstream release. Its original license is included. [TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) · [V1.86 release](https://github.com/zhongyang219/TrafficMonitor/releases/tag/V1.86)
* **Vorssaint Utils** informed local agent detection and the popup's allowance and live-chat layout. **CodeNotch** inspired the remaining-allowance ring. [Vorssaint's agent view](https://github.com/vorssaint/vorssaint-utils/blob/fe2010cc7c76bad6fcaab035b37355da989f7553/Sources/Vorssaint/UI/Notch/NotchAgentsView.swift) · [CodeNotch](https://github.com/vinzdg/codenotch)
* **LobeHub Icons** supplied the Codex artwork. **Simple Icons** supplied the OpenAI mark used by the legacy standalone UI. **ClaudeUsageTray** documented Claude Desktop's Windows history locations. [Codex artwork](https://lobehub.com/icons/codex) · [ClaudeUsageTray](https://github.com/jcyrio/ClaudeUsageTray) · [Licenses](NOTICE.md)
