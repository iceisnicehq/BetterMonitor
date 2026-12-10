# BetterMonitor for Windows

BetterMonitor puts system performance and local coding-agent usage in the Windows notification area. Keep it in the tray, place a compact strip on the taskbar, or drag a floating monitor to your preferred position.

**[Download the latest portable Windows x64 release](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-win-x64.zip)** · [All releases and checksums](https://github.com/iceisnicehq/BetterMonitor/releases)

![Compact Windows taskbar strip with sample system and agent readings](https://raw.githubusercontent.com/iceisnicehq/BetterMonitor/v0.2.0/docs/images/taskbar-strip.png)

[Settings preview](https://github.com/iceisnicehq/BetterMonitor/blob/v0.2.0/docs/images/settings.png) · [Agent dashboard preview with sample data](https://github.com/iceisnicehq/BetterMonitor/blob/v0.2.0/docs/images/agents.png)

## Install or update

1. Download **BetterMonitor-win-x64.zip** from Releases.
2. Extract **all** the files into a folder you can keep. The two executables belong together.
3. Run **BetterMonitor.exe**. On the first launch, Settings opens and the BetterMonitor icon appears in the notification area. Windows may put the icon under the **^** overflow arrow.
4. Choose a placement in **Appearance**, select the providers you want in **Agents**, then save. Codex is enabled initially.

Requires Windows 10 or 11 x64 with .NET Framework 4.8. The app runs under your Windows account. The Rust worker runs in the background.

To update, quit the old copy before starting the new one. In **v0.1.0**, right-click the taskbar strip and choose **Exit**. In **v0.2.0**, use the notification icon's **Exit** command or **Quit BetterMonitor** in Settings. If the old strip is inaccessible, use Task Manager to end **BetterMonitor.exe**. You can unzip an update into a fresh folder and keep your saved preferences.

## Everyday controls

| What you want | Where to find it |
|---|---|
| Open the dashboard | Click the BetterMonitor notification icon. |
| Change settings or quit | Right-click the notification icon. Closing the Settings window leaves the monitor running. |
| Choose where it appears | In **Appearance**, choose tray only, taskbar, or floating. Unlock the strip before dragging it. |
| Open Task Manager | Double-click the system readings on the strip. |
| Change what is visible | Toggle network, CPU, memory, GPU, disk, agent indicators, usage history, and estimated cost in **Appearance**. Adjust strip size from 80% to 150%. |
| Change interaction and update speed | Adjust the sampling interval, hover behavior, hover delay, and animation settings. |
| Choose agents or custom data locations | In **Agents**, enable providers individually. Leave them all off for system-only monitoring. |

Taskbar placement uses the primary horizontal taskbar. As an overlay it shares space with pinned apps and other utilities. Floating and tray-only modes work independently of that space.

## Notifications

Open **Settings → Alerts**. The initial memory threshold is **95%**. Set a threshold for memory, CPU, GPU, or disk, choose how long a reading must stay high, and set a cooldown between alerts. Set a threshold to **0** to disable that alert. Use the test notification to check Windows delivery.

Alerts continue in tray-only mode. After an alert, usage must fall at least three percentage points below its threshold (down to zero for a low threshold) before the next episode can notify. Windows notification settings and Do Not Disturb can affect banner visibility.

## Agent data

| Provider | Local data and coverage |
|---|---|
| **Codex** | Reads rollout events in `CODEX_HOME` or `%USERPROFILE%\.codex`. Shows reported plan, remaining quota, reset dates and countdowns, recent history, and active local chats with model and reasoning effort. Resolves chat names from the read-only local state database, with a nickname or short ID as fallback. |
| **Claude Code** | Reads project JSONL under `%USERPROFILE%\.claude\projects`. Assistant records supply token counts and model information. A fresh local Claude Desktop usage-history file can also supply five-hour and weekly allowance percentages for the default data location. |
| **GitHub Copilot CLI** | Reads `%USERPROFILE%\.copilot\session-state\<session>\events.jsonl`. Totals come from observed session shutdowns and are attributed to the day of the shutdown. An unfinished session may still have unreported tokens. |
| **Cursor** | Reads agent transcripts under `%USERPROFILE%\.cursor\projects`. Metered replies can supply token counts. Transcript formats without usage fields have no measured total. |
| **OpenCode** | Reads observed assistant-message token counts from its local SQLite database. Supports v1 and v2 layouts and uses the v2 table on an upgraded database. Forks can contain copied messages. Select the directory containing `opencode.db` when using a custom data root. |

Available readings depend on the provider and version. Local token activity and account-wide quota measure different things. A quota snapshot can lag changes on another device. A silent Codex turn ages out of the active count after six minutes. BetterMonitor keeps up to 120 recent Codex allowance observations.

The additional providers show local usage where measured. A partial reading covers the records processed so far. OpenCode can show recent activity without an exact running-agent count. BetterMonitor does not request provider credentials.

The Codex dollar amount estimates observed tokens at standard API rates for GPT-6.2 Astra and Sol. A partial estimate can omit older events or unpriced models. Subscription billing follows your plan. [OpenAI API pricing](https://developers.openai.com/api/docs/pricing)

System upload and download readings use bytes per second. Memory uses physical RAM, disk percentage measures activity, and GPU readings depend on counters exposed by the Windows display driver.

## Storage and removal

Preferences and positioning files live under `%LOCALAPPDATA%\BetterMonitor`. The app reads local provider data. To remove it, quit and delete the extracted folder. Delete the BetterMonitor preferences folder if you also want to remove its settings.

## Build

Install the stable x64 MSVC Rust toolchain, Visual Studio C++ Build Tools, and a Windows SDK. The build uses Windows' .NET Framework compiler and WPF libraries.

```powershell
.\build.ps1 -Test
.\dist\BetterMonitor.exe
```

The ZIP is written to `dist\BetterMonitor-win-x64.zip`. Use `-OutputDirectory` to build into another directory. For a one-shot collector check, run `.\dist\bettermonitor-engine.exe --once`; its JSON can include local chat titles.

## Credits

* **TrafficMonitor** inspired the two-row Windows system readout and configurable resource alerts. [zhongyang219/TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor)
* **CodeNotch** inspired the compact agent allowance ring and glanceable status display. [vinzdg/codenotch](https://github.com/vinzdg/codenotch)
* **Vorssaint Utils** informed the five-provider scope, local activity tracking, usage history, and compact dashboard design. [vorssaint/vorssaint-utils](https://github.com/vorssaint/vorssaint-utils)
* **ClaudeUsageTray** documented the Windows installer and Store locations for Claude Desktop's usage-history file. [jcyrio/ClaudeUsageTray](https://github.com/jcyrio/ClaudeUsageTray)
* **Simple Icons** supplied the OpenAI indicator artwork. Attribution and asset license details are in [NOTICE.md](NOTICE.md).
