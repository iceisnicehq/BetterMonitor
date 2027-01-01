# BetterMonitor Agents for TrafficMonitor

TrafficMonitor draws the Windows taskbar readings. BetterMonitor adds a native **Agent status** item with a quota ring, the percentage remaining and the number of active agents. Hover to see when your allowance resets. Click the pet to message or call your ChatGPT Dot. The taskbar item draws directly onto TrafficMonitor's surface and follows its font and text color.

## Download

| Choose this if… | Portable Windows x64 download |
|---|---|
| You already have TrafficMonitor and want to keep your setup | [Plugin only](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-TrafficMonitor-x64.zip) |
| You want a ready-to-run copy with the taskbar layout configured | [TrafficMonitor with the plugin](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-win-x64.zip) |
| You use regular TrafficMonitor and want red CPU and green GPU temperatures | [Temperature plugin](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-Temperatures-x64.zip) |

The first two downloads include the same agent plugin. The complete package uses the official **TrafficMonitor V1.86 x64 Lite** binary and includes its skins and translations. The agent helper uses .NET Framework 4.8. The Dot conversation and voice controls also need the [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), which is already present on most Windows 11 installations. [Release notes and SHA-256 files](https://github.com/iceisnicehq/BetterMonitor/releases)

The bundled TrafficMonitor executable also requires Microsoft's Visual C++ v14 runtime. If Windows reports a missing runtime DLL, install the x64 package. [Download the Microsoft runtime](https://aka.ms/vc14/vc_redist.x64.exe)

## Install

**Existing TrafficMonitor V1.86 x64 (standard or Lite)**

1. From TrafficMonitor's tray menu, choose **Exit**.
2. Extract **BetterMonitor-TrafficMonitor-x64.zip**. Copy its **plugins** folder into the folder containing your existing **TrafficMonitor.exe**. Merge folders and replace older BetterMonitor files if prompted. The DLL should end up at `plugins\BetterMonitorAgents.dll`, with the helper executables, WebView2 DLLs and terms together in `plugins\BetterMonitor\`. Leave any existing temperature plugin and INI files in place.
3. Start **TrafficMonitor.exe**. In the taskbar window's **Display settings**, enable **Agent status** and place it after the system readings. The separate quota and count items are also available if you prefer a different arrangement.

**New portable copy**

1. Extract the complete ZIP into a writable folder such as Downloads. Open the extracted folder before launching.
2. Exit any other running TrafficMonitor copy, then run **TrafficMonitor\TrafficMonitor.exe**. TrafficMonitor permits one instance per Windows session.
3. The portable preset places the readings on the left of a centered Windows 11 taskbar. Upload/download, CPU/RAM, GPU/disk and agent status sit in four columns on the transparent taskbar, in **11 pt Segoe UI**. GPU and disk availability depend on the device's Windows counters.

If upgrading from standalone BetterMonitor v0.2, exit it using its tray menu. In v0.1, right-click its strip and choose **Exit**. TrafficMonitor starts and stops the new agent helper automatically.

## Settings and hardware

Right-click TrafficMonitor’s tray icon and open **Plug-in Manage → BetterMonitor → Options**. Use **Ctrl + F** to find a setting, or select a page in the sidebar. Changes across pages stay in one draft until you press **Save**. **Cancel** discards that draft. The window uses the Windows 11 Mica backdrop where available and a dark fallback elsewhere.

![BetterMonitor settings with sample taskbar readings](docs/images/windows-settings.png)

Hover over a system reading for current network rates, daily traffic, CPU frequency, RAM used and available sensor readings. TrafficMonitor supplies the counters. Windows supplies total and available physical memory. The panel omits unsupported sensors. It does not need HWiNFO. TrafficMonitor Lite lacks the temperature sensors included in the standard edition.

![Hardware hover panel with illustrative readings](docs/images/hardware-popup.png)

Under **Hardware**, choose whether to show network traffic, temperatures and usage bars. Taskbar clicks, double-click actions and system notifications remain under TrafficMonitor’s control.

**Hardware → Recover sensor errors** is on by default. After a GPU driver update, TrafficMonitor V1.86 can get stuck on an error from its sensor thread. BetterMonitor recognizes the single-OK dialogs **Error getting hardware monitoring data!** and **Index was outside the bounds of the array.** It dismisses the first error so the reader can try again. A repeat within 15 seconds can trigger one orderly restart, after a short delay. BetterMonitor waits for settings, drafts, calls, and pending replies. If you already chose Exit, it clears the stranded dialog and leaves TrafficMonitor closed.

With the matching V1.86 plugin and helper, the sensor thread can handle these two messages before they take keyboard focus. On automatic restart, the plugin guards the main and taskbar windows against activation for the first three seconds. Recovery continues during fullscreen play. BetterMonitor does not send input to other applications or change Windows security or sound settings. Windows and graphics drivers can still display their own alerts.

The existing helper starts the same installed executable at its current permission level. An already elevated helper can restart the monitor without another administrator prompt. Installation and a manual restart may still need approval. The restarted monitor needs five minutes of healthy GPU readings before it can automatically restart again. Other dialogs are left alone. BetterMonitor never resets a driver or force-quits a process.

**Hardware → Compact tray tooltip** is on by default for TrafficMonitor V1.86. Hover over the existing TrafficMonitor icon in the Windows notification area. The arrows show upload and download, and each available temperature appears next to its device’s usage. For example, `GPU 13% · 38°C` fits on one line. Missing sensors are omitted.

The [Windows tray tooltip](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ns-shellapi-notifyicondataw#members) has room for 127 characters plus its terminator. [TrafficMonitor V1.86](https://github.com/zhongyang219/TrafficMonitor/blob/V1.86/TrafficMonitor/TrafficMonitorDlg.cpp#L645-L678) can exceed that limit with separate temperature labels. BetterMonitor updates just the tray text after TrafficMonitor refreshes it. Menu entries, history labels, alerts and the taskbar popup are independent. Switch this option off and save to restore the host text on its next refresh. Other host versions retain their original tooltip.

If the old white traffic tooltip appears behind the new panel, clear **TrafficMonitor → Options → Taskbar Window Settings → Show mouse tooltip**. This option is off in the portable preset. The main window has a separate tooltip setting. To return to the original tooltip, turn off **Hardware popup** in BetterMonitor and enable **Show mouse tooltip** in TrafficMonitor’s taskbar settings.

## Taskbar activity

The allowance ring drains from the top down both sides, keeping the last colored segment below the pet. At zero only the neutral track remains. The percentage turns red below your low allowance threshold (15% by default). The activity sweep is independent of the allowance.

While agents run, the count appears beside a small rotating pattern of dots. A dash (–) means idle. A question mark means the count is unavailable. The same indicator appears in **Agent status** and **Active agents**. Turning off **Animations** keeps the count and removes the spinner. The working GIF timer is independent of the spinner.

## Codex allowance notifications

Open **Plug-in Manage → BetterMonitor → Options → Usage and alerts**. Set **Low allowance threshold** from 1% to 99% remaining. The taskbar percentage turns red below that level. **Low allowance alert** is on by default and can be turned off separately.

A confirmed reading at or below the threshold triggers one Windows notification for the primary Codex allowance period, including the remaining percentage and local reset time. The helper saves the last notified reset timestamp in `quota-alert-reset.txt` alongside its settings so restarting TrafficMonitor does not repeat the alert. Missing, expired and estimated readings do not trigger alerts.

Click **Test** to send a sample without changing your allowance or consuming the next alert. Windows notification settings and Do Not Disturb can silence banners. The notification icon is temporary. Click **Save** to apply your settings.

## Custom agent icons

Open **Plug-in Manage → BetterMonitor → Options → Agent icon**. Browse for an **Idle icon**, check its preview and save. Use a tightly cropped transparent PNG for a personal Dot. The taskbar pet uses your local files. The Dot panel can show the animation from your ChatGPT account independently. Leave **Working icon** blank to use the same image with a breathing glow, or select a different image or clip for active chats.

- Keep your file in a permanent local folder. With **Reload icon when source files change** enabled, replacing it at the same path updates the taskbar automatically. Clear both paths and save to restore the built-in Codex mark.
- Set size to **0** for automatic sizing. In two-row Agent status, the built-in mark’s ring extends one pixel above and below the text when space allows. Custom pets use a larger ring inside the same slot. TrafficMonitor limits the icon to the available row height. You can hide the quota ring, change animation speed and pick the glow color, intensity and radius. The live **Activity preview** shows the working icon at two sizes with a sample 85% allowance. It reacts before you save and works even when no agent is running. The halo uses up to 4 DIP of available space on either side. Use 4 DIP for both side padding and the icon-to-text gap to see its full width. Set intensity to zero to disable just the glow.
- **White sweep while agents run** moves a white highlight clockwise around the quota ring. The colored arc still shows the remaining allowance. The sweep signals activity and does not estimate task completion. Hide the ring to keep only the glow.
- **Animations** controls motion. **Follow Windows animation settings** is off by default so remote sessions can still animate. Turn it on to honor reduced motion.
- PNG, JPEG, BMP, GIF and simple filled SVG paths and shapes work directly. For WebP, APNG, MP4, MOV, M4V, AVI, MKV or WebM, install [FFmpeg](https://ffmpeg.org/download.html) on PATH or put ffmpeg.exe beside BetterMonitor.exe. Animated WebP needs the webp_anim demuxer. No FFmpeg binary is bundled.
- The helper decodes at most six seconds of each clip into 64 × 64 transparent frames at 10 fps. Audio is ignored. Use local files up to 32 MB. TrafficMonitor controls redraw frequency.

### Pet and ring

Open **Ring and motion → Pet and ring**. The live preview shows the selected layout and opacity for your custom icon, GIF or sprite sheet. Transparent backgrounds work best.

- **Depth effect** (default) lets the top of the pet overlap the ring and draws the lower arc over the pet. The effect uses the image’s transparency and position, so it works without subject detection.
- **Ring in front** frames the pet inside the full circle.
- **Fit pet inside** scales the entire image to fit inside the inner edge.
- **Pet in front** lets the full image cover the ring.

**Pet ring opacity** ranges from 10% to 100%, with a default of 68%. The white activity sweep can brighten the translucent arc. These settings leave the built-in Codex mark unchanged.

### GIF playlists

Under **Agent icon → Image, clip or pack**, add GIFs to the idle and working lists separately. Select multiple files at once. The primary file counts toward the limit of 12 per list. Keep the files in their selected locations.

Enable **Shuffle** for a random order without repeats until the list is exhausted. Turn it off to play in list order. Each clip finishes before the next begins while the state stays the same. A change between working and idle switches lists immediately, except for packs with a dedicated finished animation.

Choose **Continuous loop** for uninterrupted working animation. Timed replay waits between clips, and Once at start advances on the next working session.

### Working animation

Under **Ring and motion → Working animation**, choose how your working GIF, clip or sprite row plays. **Timed replay** plays it once when work starts, holds the first idle frame, then repeats after a pause of 1–5 minutes (default 3). The pause starts after the clip finishes. More agents joining an active session do not restart it.

**Once at start** waits for the next session. **Off** holds the idle pose throughout work. **Continuous loop** restores uninterrupted playback. If there is no idle image, the first working frame serves as the resting pose. A static working image stays visible unless you choose Off.

**Replay** restarts only the preview. The glow, white sweep and regular idle animation keep their own behavior.

### Import a single sprite sheet

1. Open **Plug-in Manage → BetterMonitor → Options → Agent icon** and choose **Sprite sheet**.
2. Click **Browse** and choose one local PNG, JPEG, BMP, static GIF or static WebP. Only WebP requires FFmpeg. Use an evenly spaced grid with no margins or gutters.
3. Set **Columns** and **Rows** to the size of the full grid. Each can be 1–60, with up to 600 cells total. The sheet dimensions must divide evenly.
4. Choose a **Row** for Idle, Working, Waiting, Finished and Error. Row 1 is at the top. Rows can be shared. **Use idle** reuses the idle animation and its frame count.
5. Watch the live previews. Select **All** or a frame count for each row. For example, choose **6** to play only the first six cells of an eight-column row. Adjust **Animation speed** below the previews and click **Save**.

Working plays while agents are active. Waiting means the monitor is waiting for activity data. Finished plays for two seconds after the last agent stops. Error uses the last good sheet if reloading fails. Keep the image at the selected path. **Reload icon when source files change** picks up replacements with the same layout.

Switch back to **Image, clip or pack** to use the previous icon setup. Both modes retain their settings. No manifest is needed for the sprite sheet editor.

### Character packs

Select a local `character.json` or zip it with its media at the archive root and use the extension `.bmdot` or `.zip`. Packs contain data only, up to 10 files and 32 MB unpacked. This example combines a still, a GIF and a four-frame sprite sheet.

```json
{
  "version": 1,
  "name": "My Dot",
  "states": {
    "idle": "idle.png",
    "working": "working.gif",
    "finished": { "file": "smile.png", "columns": 4, "rows": 1 }
  }
}
```

Only `idle` is required. `working` runs when the active count is positive. `finished` appears for two seconds when it reaches zero. `waiting` means the activity count is unknown. `error` is used from the last good pack if reloading fails. Missing states use the idle image. A separate working override takes priority. Sprite sheets use equal cells in row order, up to 60 cells. Glow settings are saved in plugin options independently of the pack.

## Optional CPU and GPU temperatures

[Download the number-only temperature plugin](https://github.com/iceisnicehq/BetterMonitor/releases/latest/download/BetterMonitor-Temperatures-x64.zip) for **regular TrafficMonitor V1.86 x64**. It uses TrafficMonitor's own LibreHardwareMonitor sensors. HWiNFO can stay closed. The Lite edition lacks these sensors.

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

## Talk to your Dot

Click **Agent status**, the quota, or the count. Your local GIF stays on the taskbar and provides the starting frame for the animation into Dot. Use **Ctrl + Alt + .** to toggle it when the shortcut is available. Right-click still opens TrafficMonitor’s menu.

1. On first use, select the up arrow and sign in to [ChatGPT Dot](https://chatgpt.com/dots) inside the panel. Select **Back to Dot** if you land on a different page. Your ChatGPT account needs access to [Dots](https://learn.chatgpt.com/docs/dots/channels).
2. Click the taskbar item and start typing. The compact panel gives the message box keyboard focus. Press **Enter** to send or **Shift + Enter** for a new line. Select **+** for attachments or the microphone for dictation. The conversation remains available if a site control changes or if a web draft needs your attention.
3. Hide the conversation by clicking outside, pressing **Esc**, selecting **×**, or clicking the taskbar item again. Three animated dots show a pending reply. A short acknowledgment such as “Got it” appears briefly. A later result from the same request gets its own 18-second preview. Select the preview to reopen the conversation. To keep message text off your desktop, disable **Show reply text**.
4. Use the phone to start a voice call. Approve microphone access in the panel if prompted. Hiding the panel keeps the call running. The floating call bar shows elapsed time and has mute and hang-up controls. Select the timer to return. **Use the red handset to end the call.** Exiting TrafficMonitor also closes the session.
5. Use the up and down arrows to expand or shrink the conversation. The chart button opens **Show statistics** above Dot. Click the Dot menu or outside the panel to dismiss statistics. The panel fits below Dot when a top taskbar leaves no room above.

Open **Plug-in Manage → BetterMonitor → Options → ChatGPT Dot** to choose the starting size, avatar, reply privacy, shortcut, transparency and blur. Turn off **Use ChatGPT’s Dot avatar when available** for your local animation in the compact view. The allowance ring and local GIF playlists stay independent of the conversation.

If the embedded chat asks for verification, complete it inside the panel. BetterMonitor pauses automatic loads until the conversation is available again. A check can still appear when the site requires one. If it interrupts a send, check the thread before sending the preserved draft again. BetterMonitor never retries it for you.

### Memory and privacy

The compact view uses WPF. Typing a draft or hovering over the pet can prepare the conversation in the background. Calls, attachments, dictation and expanded chat use the signed-in ChatGPT site in a separate, normal-user WebView2 process. There is no API key to configure. The site controls availability, call limits and network access. Changes to its layout or language can affect compact controls and reply detection. If a button is unavailable, expand the conversation and use ChatGPT’s own controls.

Choose how to load chat under **Plug-in Manage → BetterMonitor → Options → ChatGPT Dot → Conversation loading**.

- **Prepare chat on hover** is on by default. Once you've opened the embedded chat at least once, pause over the taskbar agent item for **200 ms** to start loading the conversation without opening a window. The compact avatar and expand arrow also prepare chat. A quick pass over the taskbar or hovering over hardware readings does nothing to Dot. Turn this off to keep taskbar hover local.
- **Reduce memory while reading** is on by default. After **15 seconds** without input in an idle, expanded chat, BetterMonitor asks WebView2 to use less RAM. Moving the pointer in the panel, typing, scrolling or clicking restores the normal target. The first interaction can take a little longer.
- **Keep conversation ready** defaults to **15 seconds**. The timeout starts when you leave a taskbar preload or dismiss the conversation. Reopening within the timeout reuses the loaded page. Choose a timeout from 5 seconds to 5 minutes. An empty compact panel without a browser can exit sooner.
- **Always ready** is off by default. It loads the conversation at startup and keeps the idle page suspended between opens. It uses additional memory and overrides both the reading mode and the timeout. Switching it off restores your preferences.

WebView2's [low-memory target](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.memoryusagetargetlevel) lets the page continue running. BetterMonitor checks the page again before releasing a timed chat. With the reading option off, Always ready on, or an older runtime, BetterMonitor uses [suspension](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.trysuspendasync) for a hidden, idle page. Changes between these modes wait for an idle page. Calls, dictation, drafts and pending replies can keep the session active.

After a send, BetterMonitor watches that conversation for up to **three minutes** so an acknowledgment cannot hide a later answer. This can keep the hidden page alive past the ordinary cache timeout. When supported and enabled, the idle page uses WebView2’s low-memory mode during that wait. A new send replaces the previous watch. Switching conversations ends it.

An idle, hidden conversation can return unused resident memory to Windows. Committed memory can remain higher, and active chat can use substantially more RAM. There is no fixed memory cap. BetterMonitor does not save a separate copy of the transcript. A cold start still depends on the network.

The browser profile is local to `%LOCALAPPDATA%\BetterMonitor\DotWebView`. A separate `DotAppearance.json` holds the display name and small idle animation frames for the native view. The plugin does not put chat contents, audio, account links or credentials into the taskbar’s shared memory. Reply previews are transient. To remove the local session and avatar, exit TrafficMonitor and delete those two items only. Leave `settings.json` in place to keep your preferences.

## Reset time and full statistics

Hover over **Agent status** and the quota ring stretches around your pet, percentage and agent count. Your personal reset clock slides out to the right. The countdown uses **days:hours:minutes**, so **06:12:12** means 6 days, 12 hours and 12 minutes. The date uses an English month and your local time. If there is no room at the end of the taskbar, the reset appears above or below the item.

The colored edge drains from right to left as you use your allowance. While agents run, the whole outline pulses. Your GIF keeps playing from its current frame. In **Depth effect** mode the pet peeks over the top and the lower edge stays inside the pill. Move away to shrink it back into the ring. The readings stay click-through. If Windows raises the taskbar over the pill, BetterMonitor restores the pill on the next hover check without taking focus. TrafficMonitor draws the pet whenever the pill cannot take over.

![Expanded quota ring with the reset clock and sample readings](docs/images/usage-strip.png)

### Upcoming Codex resets

Enable **Plug-in Manage → BetterMonitor → Options → Usage and alerts → Show upcoming Codex resets** and save. This optional feature requires the **Codex** provider.

**Reset announcement pill** is on by default once you enable the feed. A new scheduled reset expands a small pill above your pet. It shows the local time on the second line. **Reset at** gives an exact time, **Reset by** a deadline and **Reset around** an estimate. Untimed posts and tentative hints stay in the hover view.

![Example of a two-line reset announcement with a sample local time](docs/images/reset-announcement.png)

Hover over or click the pill to dismiss it. Hovering over your pet also dismisses it, and clicking the pet still opens Dot. Acknowledgment survives a restart. BetterMonitor saves only the last dismissed UTC minute in `reset-announcement.txt` beside your settings. A corrected time can appear again. A withdrawn or expired announcement clears automatically.

Use **Preview announcement → Preview** to try a sample time offline. The preview leaves real announcements unread. Turn off **Reset announcement pill** to keep just the hover view and statistics.

During an active watch, a second countdown appears to the right of your personal clock. Both show **days:hours:minutes** above a local date and time. The hover strip stays click-through. If no deadline is known, the extra section shows **Expected** or **Possible** above **Time TBD**.

![Example of a personal countdown alongside a public reset deadline](docs/images/usage-news.png)

Data: [codex-reset.com](https://codex-reset.com/). The example pairs a public announcement with sample personal readings. Click the pet, then **Show statistics**, to see the announcement under **Allowance**. Select the credit to visit the tracker or **Tibo’s post** to read the original on X. A **By** time means a deadline, **Around** marks an approximate time, and a hint is tentative. Dates use the PC’s local time zone. A notice never changes the personal percentage, countdown or alerts. When no current post qualifies, the pill returns to its usual width.

With the switch on, the companion checks the [public forecast](https://codex-reset.com/developers) at startup and every ten minutes in the background. It uses no browser, API key, account details, cookies, chat text or usage data for this request. The tracker sees the connection IP address and a BetterMonitor version identifier. The source may delay the next check if it rate-limits requests. If the feed is unreachable or stale, the personal countdown keeps working.

### Full statistics

Click the pet, then the chart button, for full statistics and the scrollable chat list. You can adjust the working glow, white sweep and hover delay independently.

![Codex statistics with sample quota and scrollable active chats](docs/images/codex-popup.png)

### Glass and motion

Turn on **Frosted glass** under **BetterMonitor → Options → Taskbar**. The glass starts black beside the pet and clears toward the far edge. The taskbar strip opens to the right. A panel above the taskbar clears toward the top. The rim bends the desktop behind it while the numbers, chat and controls stay sharp.

**Glass edge brightness** adjusts the reflections and clarity around the rim. It starts at **60%** and the taskbar preview updates as you drag the slider. Choose **0%** for a subdued rim. The setting applies to the taskbar, hardware, statistics, Dot and floating pills.

**Transparency** controls how much of the desktop shows at the far end. **Blur strength** softens the interior. The **ChatGPT Dot** page controls the conversation, reply previews and call controls separately from the taskbar. Set transparency to zero for a solid background. Turn off **Animations** for the same glass without the opening motion.

![The hardware panel before and after the glass update, rendered on the same sample desktop](docs/images/glass-comparison.png)

BetterMonitor takes one in-memory sample when a panel opens, reuses it as the outline moves and discards it on dismissal. The refracted image refreshes on the next opening. The effect runs locally without a screen recording or a WebView. The design follows [Vorssaint’s notch shading](https://github.com/vorssaint/vorssaint-utils/blob/21781eed37f3344795974cf7c8a3cfc9eccc7e5a/Sources/Vorssaint/UI/Notch/NotchComponents.swift#L622-L675) and [glass transition timing](https://github.com/vorssaint/vorssaint-utils/blob/21781eed37f3344795974cf7c8a3cfc9eccc7e5a/Sources/Vorssaint/Services/Notch/NotchSupport.swift#L3169-L3203). [Apple’s explanation of lensing](https://developer.apple.com/videos/play/wwdc2025/219/) and [Kube’s refraction study](https://kube.io/blog/liquid-glass-css-svg/) informed the edge profile.

### Agent providers

Codex is the default provider. Scroll inside **Active chats** to see longer lists. The allowance, reset time and chat count stay visible. Other providers appear during active work if you have enabled them. To show recorded usage from an idle provider, turn on **Include usage from idle providers** in the plugin options. This also covers providers whose local files report usage after a session closes.

| Provider | What the local data supplies |
|---|---|
| **Codex** | Plan, recorded quota windows, local reset dates and countdowns, allowance history, and active chats with model and reasoning effort. Reads `CODEX_HOME` or `%USERPROFILE%\.codex`. |
| **Claude Code** | Token counts and model from project JSONL. With default paths, fresh Claude Desktop history can also supply five-hour and weekly allowance. |
| **GitHub Copilot CLI** | Model usage from local session shutdowns. Totals are attributed to the shutdown date. |
| **Cursor** | Token counts when an agent transcript includes dated, metered replies. |
| **OpenCode** | Observed assistant-message tokens from its local SQLite database. Supports the v1 and v2 layouts. |

Vorssaint's pinned [CodexReader.swift](https://github.com/vorssaint/vorssaint-utils/blob/fe2010cc7c76bad6fcaab035b37355da989f7553/Sources/Vorssaint/Services/AgentUsage/Harness/CodexReader.swift) uses task start and finish events to track open turns and rate-limit events to update allowance windows.

The ring shows the **remaining** percentage in the primary Codex window. With **Refresh Codex limits** enabled, the plugin asks the local Codex app server for account limits when session records are stale. This can contact OpenAI through Codex. Disable it for local logs only. A newer reading takes precedence, including an early reset. When a known deadline passes without fresh data, the panel labels the 100% reading as an estimate until Codex confirms the allowance. Missing quota data appears as dashes. [Codex account limits](https://learn.chatgpt.com/docs/app-server)

**Agents run today** counts distinct Codex chats and subagents with activity since local midnight. Multiple turns in one chat count once. **Used today** tracks changes in the primary allowance, including usage across resets. The daily figures come from local session records. A trailing `+` marks a minimum count and `≈` marks an estimated percentage when records are incomplete.

A chat left open and silent can age out of the active count. The collector watches log growth even when Windows delays a file’s modification time. It checks older archives in batches, so a resumed chat in a large archive can take longer to appear after startup. If the collector goes missing or exits, the helper reconnects automatically, with up to 30 seconds between attempts.

The collector screens chat titles against the first user message, including differences in case, spacing and Unicode representation. When it cannot distinguish a title from prompt text, the panel uses an agent nickname or short chat ID.

The host can store its settings beside its executable in a writable portable installation. BetterMonitor's provider preferences live in `%LOCALAPPDATA%\BetterMonitor`. [TrafficMonitor's configuration guide](https://github.com/zhongyang219/TrafficMonitor/blob/V1.86/README_en-us.md)

## Build on Windows

Install the x64 MSVC Rust toolchain, Visual Studio C++ Build Tools, and the Windows SDK with the x64 DirectX shader compiler (`fxc.exe`). The build embeds the compiled glass shader in `BetterMonitor.exe`. The plugin links its C++ runtime statically. The helper uses the .NET Framework compiler and WPF libraries supplied with Windows. The build renders the BetterMonitor vector mark into ten Windows icon sizes. The build downloads the pinned Microsoft.Web.WebView2 SDK from NuGet and checks its SHA-256 before extraction.

```powershell
.\build.ps1 -Test
.\tools\build-plugin.ps1 -Temperatures -Test
.\tools\test-dot.ps1
py -3.11 tests/metadata-fixtures.py dist/v0.15.15/bettermonitor-engine.exe
py -3.11 tests/provider-fixtures.py dist/v0.15.15/bettermonitor-engine.exe
py -3.11 tests/quota-refresh.py dist/v0.15.15/bettermonitor-engine.exe
py -3.11 tools/package-trafficmonitor.py --addon dist/v0.15.15/BetterMonitor-TrafficMonitor-x64.zip --out dist/v0.15.15/BetterMonitor-win-x64.zip
```

`test-dot.ps1` exercises the embedded controls with a disposable WebView2 profile and a local test page. It uses no ChatGPT account, microphone or actual conversation. The packaging script accepts Python 3.11 or newer. It checks the SHA-256 of the pinned upstream ZIP. Pass `--host PATH` to supply a local copy. The plugin-only build does not require the host download.

## Credits

* **TrafficMonitor** by Zhong Yang supplies the application, taskbar UI, system monitoring, alerts and plugin ABI. The bundled host is the upstream release. Its original license is included. [TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) · [V1.86 release](https://github.com/zhongyang219/TrafficMonitor/releases/tag/V1.86)
* [**ChatGPT Dot Orb**](https://github.com/canyrtcn/chatgpt-dot-orb) by canyrtcn and contributors informed the isolated web session and voice controls. [OpenAI’s Dot channels guide](https://learn.chatgpt.com/docs/dots/channels) describes the menu bar interaction that inspired this Windows panel.
* **Vorssaint Utils** informed local agent detection and the popup's allowance and live-chat layout. **CodeNotch** inspired the remaining-allowance ring. [Vorssaint's agent view](https://github.com/vorssaint/vorssaint-utils/blob/fe2010cc7c76bad6fcaab035b37355da989f7553/Sources/Vorssaint/UI/Notch/NotchAgentsView.swift) · [CodeNotch](https://github.com/vinzdg/codenotch)
* **LobeHub Icons** supplied the Codex artwork. **Simple Icons** supplied the OpenAI mark used by the legacy standalone UI. **ClaudeUsageTray** documented Claude Desktop's Windows history locations. [Codex artwork](https://lobehub.com/icons/codex) · [ClaudeUsageTray](https://github.com/jcyrio/ClaudeUsageTray) · [Licenses](NOTICE.md)
