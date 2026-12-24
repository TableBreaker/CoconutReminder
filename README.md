<p align="center">
  <strong>English</strong> | <a href="README.zh-CN.md">简体中文</a>
</p>

# CoconutReminder

**Put AI Agent task progress right on your Windows desktop.** Let agents update the same floating bubble as they start builds, run tests, or wait for your confirmation. When multiple repositories run in parallel, you can see at a glance what is still running and what needs your attention. Once finished, agents write outcomes and failure reasons into the archive.

**Each release ships with an Agent Skill and CLI scripts, plus a local HTTP API.** Any agent that can run local commands or make HTTP requests can connect. You can also add tasks manually.

**Get Started** — Extract the Windows x64 release ZIP and double-click `CoconutReminder.exe`. The self-contained .NET 10 runtime is bundled, and the app keeps receiving updates when minimized to the system tray. Both English and Simplified Chinese are built in (auto-detected from Windows, switchable live in Settings or the tray menu).

| Task Board | Add Task | Archive Drawer |
| :---: | :---: | :---: |
| [![Board showing 5 sample tasks across running, blocked, and queued states](docs/screenshots/en/board.png)](docs/screenshots/en/board.png) | [![Add task dialog expanded to show tags, details, and links](docs/screenshots/en/new-task.png)](docs/screenshots/en/new-task.png) | [![Archive drawer showing duration, outcome, and failure reason](docs/screenshots/en/archive.png)](docs/screenshots/en/archive.png) |

Screenshots use sample projects and tasks. Click any image to view full size.

## Quick Start for AI Agents

| Agent Capability | Recommended Option | How to Begin |
| --- | --- | --- |
| Supports local Skills | Load `coconut-reminder` | Configure once, then sync with natural language |
| Can execute Windows commands | Call `taskhub.cmd` | Pass `-Json` for structured output in scripts and automation |
| Can reach the local API | Call the HTTP API directly | Send JSON with any HTTP client; no Skill or SDK required |

By default the board listens on `127.0.0.1:17890` only. If your agent runs remotely, call the script or API via a local runner (`127.0.0.1` on a remote host points to the remote host itself).

### Connect via Skill

- **From a release package**: Copy the `integrations` folder into your client's skills directory and rename it to `coconut-reminder`. Keep `SKILL.md`, `taskhub.cmd`, and `taskhub.ps1` together in the same folder.
- **From source**: Create a `coconut-reminder` folder in your client's skills directory and copy `integrations/coconut-reminder/SKILL.md`, `scripts/taskhub.cmd`, and `scripts/taskhub.ps1` into it.

Launch CoconutReminder, load the skill in your client, and send a prompt like:

> Run this project's test suite and track progress in CoconutReminder. Create a bubble when starting, update progress after each test group, mark it blocked if you need my confirmation, and archive it with the actual outcome and failure reason when done.

#### Enable Automatically via `AGENTS.md`

CoconutReminder does not scan agent sessions on its own. To sync multi-step work automatically without reminding the agent each time, add the rule below to your global instructions file (such as global `AGENTS.md`, `GEMINI.md`, `CLAUDE.md`, or your client's global Rules):

```markdown
## CoconutReminder Default Task Sync

For multi-step work, repository development/investigations, builds/tests, or longer tasks, follow the `coconut-reminder` skill to create a bubble via the local API, update progress at key milestones, and archive on done/failed/cancelled (skip pure Q&A or trivial single-step actions). If the local CoconutReminder service is offline or unreachable, briefly note that syncing was skipped and continue the main task without installing or starting the service.
```

To enable it for a single repository only, place the same snippet in that repository's root `AGENTS.md`.

### Verify via CLI

Open PowerShell in the extracted release folder and run each line below. From source, replace `.\integrations\taskhub.cmd` with `.\scripts\taskhub.cmd`. When working from another repository, pass the absolute path to `taskhub.cmd`.

```powershell
$cli = (Resolve-Path '.\integrations\taskhub.cmd').Path
& $cli health -Json
```

Verify `ok` is `true` and the port matches the tray menu. Then run a sample task to watch the bubble transition from running to blocked, back to running, and into the archive:

```powershell
$id = 'demo-' + [guid]::NewGuid().ToString('N')
& $cli start web "Build homepage assets" -Id $id -Source agent -Json
& $cli update $id -Progress 72 -Detail "Bundling static assets" -Json
& $cli update $id -Status blocked -Detail "Waiting for preview approval" -Json
& $cli update $id -Status running -Progress 90 -Detail "Generating preview" -Json
& $cli done $id -Detail "Build complete" -Json
```

Use `fail` instead of `done` on failure, or `cancel` when aborted. Use `-Kind` and `-Url` to attach tags and links, and `list` to query active tasks:

```powershell
$reviewId = 'review-' + [guid]::NewGuid().ToString('N')
& $cli start web "Review merge request" -Id $reviewId -Kind mr_merge -Url "https://example.com/web/-/merge_requests/42" -Source agent -Json
& $cli suspend $reviewId -Json
& $cli list -State active -Kind mr_merge -Json
& $cli resume $reviewId -Json
& $cli done $reviewId -Detail "Review complete" -Json
```

**Use a fresh ID for each independent run.** Reusing an archived ID and returning it to active resets the timer, clears old progress, detail, PID, and TTL settings, and preserves tags, links, and position by default. Each ID stores a single record.

### Call the HTTP API Directly

Check `GET /api/health`, create a bubble with `POST /api/tasks`, update progress via `PATCH /api/tasks/{id}`, and archive via `POST /api/tasks/{id}/complete`. See [Local HTTP API](#local-http-api) below for field details and PowerShell, curl, and Python examples.

## Daily Usage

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

| Method & Path | Description |
| --- | --- |
| `GET /api/health` | Health check returning `{ ok, port, activeCount, archivedCount, version }` |
| `GET /api/tasks?state=active\|archived\|all&repo=...&kind=...` | List tasks (`repo` accepts short key, alias, or local path) |
| `GET /api/tasks/{id}` | Get a single task |
| `POST /api/tasks` | Create a new task or upsert idempotently by `id` |
| `PATCH /api/tasks/{id}` | Partially update task fields; setting a terminal `status` archives automatically |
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

### Task Creation Fields

Only `name` is required for `POST /api/tasks`. All other fields are optional:

| Fields | Purpose |
| --- | --- |
| `id`, `repo` | Task ID and project key or path. ID is auto-generated if omitted; project defaults to `other` |
| `status`, `progress` | Status: `running`, `queued`, or `blocked` (default `running`). Progress: `0` to `100` |
| `isSuspended` | Send `true` to suspend or `false` to resume on POST or PATCH. Omit to preserve the setting. Suspended tasks remain `active` and accept status and progress updates. The response includes the suspension start time in `suspendedAt`. |
| `kind`, `url` | Tag key (default `general`) and associated HTTP/HTTPS URL |
| `detail`, `source` | Detail text and task source |
| `pid`, `ttlSeconds` | Monitored process ID and heartbeat timeout in seconds (set TTL only when sending heartbeats) |

Suspending a task pauses PID and heartbeat checks. Resuming resets the heartbeat timeout and checks the original PID again. Total elapsed time includes time spent suspended.

### PowerShell

```powershell
$body = @{
    id       = "web-build"
    repo     = "D:\workspace\web-app"
    name     = "Bundle frontend release"
    progress = 45
    detail   = "Minifying Vite bundle"
    source   = "build-script"
} | ConvertTo-Json -Compress

Invoke-RestMethod -Uri "http://127.0.0.1:17890/api/tasks" -Method Post `
    -ContentType "application/json; charset=utf-8" `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($body))
```

### curl

```bash
curl -s http://127.0.0.1:17890/api/health

# Configure a pinned project dynamically
curl -s -X POST http://127.0.0.1:17890/api/repos \
  -H "Content-Type: application/json" \
  -d '{"key":"api-server","displayName":"API Server","color":"#849B85","aliases":["D:\\workspace\\api-server"],"pinned":true}'

# Push a task (subpaths automatically resolve to api-server)
curl -s -X POST http://127.0.0.1:17890/api/tasks \
  -H "Content-Type: application/json" \
  -d '{"id":"api-mig","repo":"D:\\workspace\\api-server\\src","name":"Run database migration","progress":60}'

curl -s -X POST http://127.0.0.1:17890/api/tasks/api-mig/complete \
  -H "Content-Type: application/json" \
  -d '{"status":"done","detail":"Completed in 1m 24s"}'
```

### Python

```python
import urllib.request, json

def post(path, data):
    req = urllib.request.Request(
        f"http://127.0.0.1:17890{path}",
        data=json.dumps(data).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(req) as resp:
        return json.loads(resp.read().decode("utf-8"))

post("/api/tasks", {"id": "docs-1", "repo": "docs", "name": "Generate API reference", "progress": 50})
post("/api/tasks/docs-1/complete", {"status": "done", "detail": "0 broken links"})
```

## Development & Publishing

Install the .NET 10 SDK on Windows and run from the repository root in PowerShell:

```powershell
dotnet build CoconutReminder.sln -c Release
dotnet test CoconutReminder.sln -c Release
.\scripts\publish.ps1
```

Output is written to `publish/CoconutReminder-v<version>-win-x64/` alongside a matching ZIP archive containing the EXE, READMEs, screenshots, examples, and Agent integration tools.

To refresh bundled docs/scripts without rebuilding the EXE, run `.\scripts\publish.ps1 -PackageOnly` while the app keeps running. Before a full publish, exit the target instance from the tray (or pass `-StopRunning` to force-stop the matching executable).

### Architecture

| Module | Responsibility |
| --- | --- |
| `App` | Single-instance guard, system tray, auto-start, local API, startup recovery, and graceful exit; defers window creation on tray-only login |
| `MainWindow`, `ProjectFilters` | Window bounds and DPI, project filters, overlay toggles, store subscriptions, and UI thread marshaling |
| `BubbleBoard`, `FramePacer` | Bubble display, hover cards, and positioning. The board updates on each WPF frame independently of the physics rate and pauses when hidden, minimized, or empty. |
| `BubblePhysicsEngine`, `BubblePhysicsWorld` | [Box2D.NET](THIRD-PARTY-NOTICES.md) simulates bubble drift and collisions at 60 Hz, with brief increases to 240 Hz for fast collisions. |
| `ArchiveDrawer` | Archive snapshots, debounced search, paged rendering, and clear-all confirmation |
| `ManualTaskPanel`, `SettingsPanel` | Task input, tag/project forms, live color preview, MR preset, and live language switcher |
| `LocalizationService` | Embedded English / Simplified Chinese dictionary with system detection and runtime resource updates |
| `TaskStore`, `TagStore`, `RepoStore` | Single source of truth for tasks, tags, and project configurations |
| `PersistenceService`, `LegacyMigrationService` | Atomic disk persistence and legacy data migration |

Progress and heartbeat updates apply in memory immediately, while disk writes coalesce within ~300 ms. Additions, status transitions, deletions, and graceful exits flush pending saves. Process PIDs and TTLs are checked every 10 seconds.
