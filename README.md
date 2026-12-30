# Ring Alarm

A Windows x64 tray alarm clock with a local MCP server. The portable build uses .NET Framework 4.8. It needs no administrator rights, network connection or development tools to run.

## First run

1. Extract the zip into a permanent folder or use the project’s `dist` directory. Keep `RingAlarm.exe` and `RingAlarm.Mcp.exe` together. For a native Blood build also keep `ring.dll` there.
2. Open **RingAlarm.exe**. Select **Add alarm**, set a time and repeat pattern, check the preview and save. Existing alarms have Edit and On/Off controls. Edit also offers Delete.
3. In **Settings**, choose the alert window, sound or both. If headphones are your Windows default, select the separate output for the physical speakers, such as **Speakers (Realtek(R) Audio)**. Test it with headphones connected at a comfortable volume. The test lasts up to five seconds. Save the setting.
4. To change the alarm sound, pick one of the built-in sounds in **Settings** or select **Browse…** for your own file (MP3, WAV, M4A, AAC, WMA or FLAC, up to 100 MB). It applies to all alarms and loops until you respond. Ring Alarm keeps its own copy, so you can move or delete the original. If the copy cannot be played, the classic beep plays instead.
5. Optionally enable **Start in the system tray when I sign in**. Closing the window keeps the app running. Click the tray icon to reopen it. Right-click for quick actions, sound-only controls or Quit.

Windows default follows your current output and can route alarms to headphones. Fallback to the default when a selected device disappears is optional and starts off. Some wired jacks physically disable internal speakers. Ring Alarm needs an independently available output and respects Windows mute and volume settings.

## Connect an agent

Leave the desktop app running. In Settings, enable **Local AI access** and copy the MCP command. Configure the agent to launch that executable over stdio. The tray app handles scheduling even after the agent exits. The local tools are `alarm_create`, `alarm_list` and `alarm_get`. Access is shared with processes in the same Windows logon session. Disable it to prevent agent reads and writes.

See [MCP setup](mcp/README.md) in the source tree or **MCP.md** in the zip for JSON and TOML examples. No client settings are changed automatically.

## Timing and storage

- Keep Windows awake and signed in. The app cannot ring while the PC is off or asleep. At startup or resume, alarms up to ten minutes late ring once. Older occurrences are marked missed. A locked desktop may hide the on-screen alert.
- Snooze lasts five minutes. Dismiss stops that occurrence. An unanswered alert stops after five minutes. Weekly alarms repeat at the selected local time. One-time alarms keep their original instant.
- Data is local to `%LOCALAPPDATA%\RingAlarm`. The app keeps a previous-state backup beside the JSON file. For upgrades, quit before replacing the binaries. To remove the app, turn off startup, remove the MCP client entry, quit and delete the extracted folder. Data stays until you remove it separately.

## Build from the source tree

Use Windows x64, Blood 0.0.26, Node.js 24 and the .NET Framework 4.8 compiler. Run these commands from the repository root.

| Command | Purpose |
| --- | --- |
| `node build.js` | Build both portable executables and the zip under `dist` |
| `node build.js --test` | Also check scheduling, isolated state, visual alerts, restart, stdio MCP and named pipes |
| `node build.js --native --test` | Attempt a native Blood DLL build with LLVM and the MSVC Windows SDK |

The desktop, Windows integrations, persistence and MCP are C#. The weekday, grace period and timer deadline rules are defined in `engine/main.blood`. The default build runs `blood check` and uses `tools/portable.js` to translate that file’s limited integer syntax into C# compiled into the app. It also translates the assertions for the portable test run. This small source translator supports only the constructs used in that file. The optional native path uses Blood’s C exports and requires working Clang and lld-link. Native compilation could not be verified in the development sandbox because Clang returned “permission denied” even for its version check.

Tests create isolated files and screenshots under `.build`. They use their own pipe name and disable sound. Verify audible routing with the chosen headset, actual sign-in behavior and sleep/resume on the target computer before relying on the app for time-critical reminders.
