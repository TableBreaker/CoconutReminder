<p align="center">
  <strong>English</strong> | <a href="README.zh-CN.md">简体中文</a>
</p>

# CoconutReminder

**See local Orca sessions on your Windows desktop.** The Orca plugin sends state changes to the board. Each active session gets a bubble with its project, agent, title, and elapsed time since first observed. You can also add tasks manually.

**Get Started** — Extract the Windows x64 release ZIP and double-click `CoconutReminder.exe`. The self-contained .NET 10 runtime is bundled, and the app keeps receiving updates when minimized to the system tray. Both English and Simplified Chinese are built in (auto-detected from Windows, switchable live in Settings or the tray menu).

| Task Board | Add Task | Archive Drawer |
| :---: | :---: | :---: |
| [![Board showing 5 sample tasks across running, blocked, and queued states](docs/screenshots/en/board.png)](docs/screenshots/en/board.png) | [![Add task dialog expanded to show tags, details, and links](docs/screenshots/en/new-task.png)](docs/screenshots/en/new-task.png) | [![Archive drawer showing duration, outcome, and failure reason](docs/screenshots/en/archive.png)](docs/screenshots/en/archive.png) |

Screenshots use sample projects and tasks. Click any image to view full size.

## View Orca sessions

Start Orca locally and make sure PowerShell can find `orca.exe`. Install the bundled plugin from the extracted release or the source root. Tested on Orca 1.4.321.

```powershell
$plugin = (Resolve-Path .\integrations\orca).Path
orca plugin install $plugin --environment local
```

On first install, Orca lists the requested access and the approval command. Review the source before running the command with `--approve`. This Node worker runs with your user account's access. It requests `agent:read` and forwards only a pane key, state, and timestamp through a Windows named pipe. No changes to agent rules, skills, or hooks are required.

Start `CoconutReminder.exe`. The app uses the local CLI to look up session IDs, titles, and projects on startup, when the plugin reconnects, and when a new active pane appears. Known sessions receive plugin events directly. There is no scheduled CLI polling.

- A `working` session appears immediately. Both `blocked` and `waiting` show a waiting state. The same bubble stays in place when work resumes.
- A `done` session disappears. Session bubbles stay in memory, generate no notifications, and never enter the task archive. Elapsed time starts over after a restart.
- A failed lookup or missing row leaves the last known state intact. Without the plugin, the startup snapshot receives no live updates. Only one board instance can receive events at a time.
- Check `local.coconut-reminder` with `orca plugin list --environment local`. An idle worker wakes on the next event. Remove it with `orca plugin uninstall local.coconut-reminder --environment local`. Manual tasks work independently of the plugin.

If you used an earlier version, you can remove the old `coconut-reminder` skill and reporting instructions. External task registration has been removed.

## Manual tasks and daily usage

1. **Add tasks.** Click **+ Add Task** on the empty board or **+** in the top bar, type a task name, and press Enter. Project is optional (defaults to `other`). Expand **More Options** to set initial status, tag, details, and an HTTP/HTTPS link.
2. **Track progress.** Click a project pill to filter and drag bubbles to arrange them. Hover a bubble to view details, open its link, or mark it complete/failed. Dashed rings indicate blocked tasks; smaller bubbles indicate queued tasks.
3. **Suspend a long wait.** Hover a bubble and click **Suspend**, or select **Start suspended** under **More Options** when adding a task. The bubble shrinks and drifts slowly around the board with a pause icon. Hover to see the full title, link, and time suspended. Click **Resume** to show the latest progress or archive the task directly. Suspension persists across restarts.
4. **Review archive.** Click **Archived** at the bottom to search by name, project, source, or detail. Loads 20 items per batch and keeps up to 500 records. Press Esc to dismiss the clear confirmation, and press Esc again to close the drawer.

> **Clear All** removes every archived record, including items not matching the current search filter. Check the total count before confirming.

### Window, Tray & Language

From left to right, the top bar contains Always on Top, Settings, Add Task, Minimize to Tray, Maximize/Restore, and Exit. Drag the header to move, drag edges to resize, and double-click the header to toggle maximize.

- **Auto-hide at top edge** is on by default. Drag the window near the top of the work area and release it. Move the pointer away to collapse the window into a thin horizontal strip. Hover over the strip to reopen it, or drag the window down to undock. Windows Snap layouts keep the window open even when it touches the top edge. The sides and bottom do not trigger auto-hide. The window stays open while adding a task, changing settings, or browsing the archive. You can turn off auto-hide in the tray menu.
- **Minimize (−)** hides the window to the system tray while keeping the local API active. Left-click the tray icon to toggle the window.
- **Exit (×)** closes the app and stops the local API. You can also right-click the tray icon and choose **Exit**.
- **Start on Login** is off by default. When enabled from the tray menu, Windows launches the app silently into the tray. The tray menu also provides **Copy API URL**, **Open Config Folder**, and **Language** switching.
- **Language** defaults to **System** (English or Simplified Chinese based on Windows UI language) and can be switched live without restarting from either the Settings panel or the tray menu.

### Projects & Tags

Open **Settings** to configure project colors, directory aliases, and pinned filter pills. When adding a task, you can enter either a short name or a local path; matching aliases map to that project, otherwise the leaf directory name is used.

Fresh installations start with an empty tag list. Create tags such as `release` or `review`, or click **Use MR Preset** on the Tags tab to prefill a Merge Request highlight tag. Upgrades preserve existing tags.

## Upgrading, Backup & Troubleshooting

- **Upgrade (ZIP)**: Exit the previous version from the system tray, extract the new version, and launch it. Only one instance is allowed per data directory; launching a new copy while an old one is running simply activates the old window. If Start on Login is enabled, launching the new release automatically migrates the startup registry path.
- **Upgrade (from cloned repo)**: Run `.\scripts\update-release.ps1` to download the latest GitHub Release into the fixed `publish\current\` directory, stop the old instance, keep your auto-start path unchanged, and relaunch the app (no .NET SDK or `gh` CLI required).
- **Backup**: Right-click the tray icon → **Open Config Folder**, exit the app, and copy the directory. Default location is `%LocalAppData%\CoconutReminder` (override with `--data-dir` or `COCONUT_REMINDER_DATA_DIR`).
- **Uninstall**: Disable Start on Login, exit the app, and delete the extracted folder. The default data directory is preserved.
- **API Offline**: Manual task entry still works. Right-click the tray icon for error details. On port conflicts, exit and launch `.\CoconutReminder.exe --port 17891`, passing `-Port 17891` to CLI calls.
- **Isolated Trial**: Run `.\CoconutReminder.exe --data-dir ".\demo-data" --port 17892` to use an isolated data directory and port. Custom data directory instances do not modify the default login startup entry.

| File | Description |
| --- | --- |
| `repos.json` | Local project configs (`key` / `displayName` / `color` / `aliases` / `pinned`), initialized empty on first launch; see [`examples/repos.example.json`](examples/repos.example.json) |
| `tags.json` | Local custom tag configs (`key` / `label` / `color` / `highlightRing`); see [`examples/tags.example.json`](examples/tags.example.json) |
| `tasks.json` | Active tasks (including normalized `normX`/`normY` positions) and archive history |
| `window-state.json` | Window physical/DIP bounds, DPI, topmost and edge docking settings, selected project filter, language preference, and auto-start preference |

Enabling Start on Login writes `CoconutReminder` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` for the current user (no administrator privileges required).

## Local HTTP API

Listens on `http://127.0.0.1:17890` by default. Port priority from highest to lowest: `--port`, `COCONUT_REMINDER_PORT`, `COCONUT_PORT`, `REPO_BUBBLES_PORT`. Other local processes can read and write tasks, so never store secrets in task fields.

The task API and `taskhub` scripts manage existing tasks only. Add new tasks from the board. Orca sessions count toward board and tray totals and stay out of the API.

| Method & Path | Description |
| --- | --- |
| `GET /api/health` | Health check returning `{ ok, port, activeCount, archivedCount, version }` |
| `GET /api/tasks?state=active\|archived\|all&repo=...&kind=...` | List tasks (`repo` accepts short key, alias, or local path) |
| `GET /api/tasks/{id}` | Get a single task |
| `PATCH /api/tasks/{id}` | Update an existing task. A terminal `status` archives it. The API cannot reactivate archived tasks. |
| `POST /api/tasks/{id}/complete` | Complete and archive (`status`: `done` / `failed` / `cancelled`) |
| `DELETE /api/tasks/{id}` | Delete a task |
| `POST /api/archive/clear` | Clear all archived records immediately (caller confirms first) |
| `GET /api/repos` | List all configured projects `{ repos: [...] }` |
| `POST /api/repos` | Create or update a project by `key` (validates `key` and `#RGB`/`#RRGGBB` color) |
| `PUT /api/repos` | Replace the entire project list `{ repos: [...] }` |
| `DELETE /api/repos/{key}` | Delete a project configuration by `key` |
| `GET /api/tags` | List all custom tags `{ tags: [...] }` |
| `POST /api/tags` | Create or update a tag (`key` / `label` / `color` / `highlightRing`) |
| `PUT /api/tags` | Replace the entire tag list `{ tags: [...] }` |
| `DELETE /api/tags/{key}` | Delete a custom tag by `key` |

### List existing tasks

```powershell
Invoke-RestMethod -Uri 'http://127.0.0.1:17890/api/tasks?state=active'
```

## Development & Publishing

Install the .NET 10 SDK on Windows and run from the repository root in PowerShell:

```powershell
dotnet build CoconutReminder.sln -c Release
dotnet test CoconutReminder.sln -c Release
orca plugin validate .\integrations\orca
orca plugin test .\integrations\orca
.\scripts\publish.ps1
```

Output is written to `publish/CoconutReminder-v<version>-win-x64/` alongside a matching ZIP archive containing the EXE, READMEs, screenshots, examples, and task management scripts.

To refresh bundled docs/scripts without rebuilding the EXE, run `.\scripts\publish.ps1 -PackageOnly` while the app keeps running. Before a full publish, exit the target instance from the tray (or pass `-StopRunning` to force-stop the matching executable).

### Architecture

| Module | Responsibility |
| --- | --- |
| `App` | Single-instance guard, system tray, auto-start, local API, startup recovery, and graceful exit; defers window creation on tray-only login |
| `OrcaPluginSource`, `OrcaCliSource`, `AgentSessions` | Receive state changes through `IAgentSource`, look up session metadata on demand, and update read-only, in-memory bubbles. |
| `MainWindow`, `ProjectFilters` | Window bounds and DPI, project filters, overlay toggles, store subscriptions, and UI thread marshaling |
| `BubbleBoard`, `FramePacer` | Bubble display, hover cards, and positioning. The board updates on each WPF frame independently of the physics rate and pauses when hidden, minimized, or empty. |
| `BubblePhysicsEngine`, `BubblePhysicsWorld` | [Box2D.NET](THIRD-PARTY-NOTICES.md) simulates bubble drift and collisions at 60 Hz, with brief increases to 240 Hz for fast collisions. |
| `ArchiveDrawer` | Archive snapshots, debounced search, paged rendering, and clear-all confirmation |
| `ManualTaskPanel`, `SettingsPanel` | Task input, tag/project forms, live color preview, MR preset, and live language switcher |
| `LocalizationService` | Embedded English / Simplified Chinese dictionary with system detection and runtime resource updates |
| `TaskStore`, `TagStore`, `RepoStore` | Single source of truth for tasks, tags, and project configurations |
| `PersistenceService`, `LegacyMigrationService` | Atomic disk persistence and legacy data migration |

Progress and heartbeat updates apply in memory immediately, while disk writes coalesce within ~300 ms. Additions, status transitions, deletions, and graceful exits flush pending saves. Process PIDs and TTLs are checked every 10 seconds.
