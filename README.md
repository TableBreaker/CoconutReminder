<p align="center">
  <strong>English</strong> | <a href="README.zh-CN.md">简体中文</a>
</p>

# CoconutReminder

CoconutReminder shows local Orca sessions and personal tasks as bubbles on your Windows desktop. See which agents are working and which need your attention without switching between chats.

| Task board | Add a task | Archive |
| :---: | :---: | :---: |
| [![Session bubbles with agent icons, model names, reasoning effort, and hover details](docs/screenshots/en/board.png)](docs/screenshots/en/board.png) | [![Adding a tag, notes, and a link to a task](docs/screenshots/en/new-task.png)](docs/screenshots/en/new-task.png) | [![Elapsed times and results for archived tasks](docs/screenshots/en/archive.png)](docs/screenshots/en/archive.png) |

Screenshots use sample data. Click an image to enlarge it.

## Quick start

Extract the Windows x64 ZIP and double-click `CoconutReminder.exe`. You can manage personal tasks without Orca.

**Connect Orca (optional, one-time setup)**

1. In Orca, open **Settings → Plugins** and choose **Add plugin → From a folder…**.
2. Select `integrations\orca` in the folder you extracted. Review the source and permissions, click **Install**, and make sure **CoconutReminder** is enabled.

## Using the board

- **Follow sessions.** Each bubble shows the project and title. When available, the model and reasoning effort appear beside the agent icon. Smaller bubbles show just the icon or hide the row to keep the title readable. Hover for details.
- **Spot waiting sessions.** A dashed ring means the agent is waiting. The same bubble stays in place when work resumes and disappears without an archive entry when the turn ends.
- **Add a task.** Click **+** in the top bar, type a name, and press Enter. Open **More Options** to add a tag, notes, or a link.
- **Manage personal tasks.** Hover over a bubble to suspend, resume, complete, or mark the task as failed. Click **Archived** at the bottom to search past tasks.
- **Organize the board.** Click a project name to filter the board. Drag bubbles to rearrange them. Customize project colors and tags in **Settings**.
- **Keep the board handy.** Click the pin to keep the window on top, or drag it to the top of the screen to auto-hide it. Hover over the thin strip to bring it back. Sessions keep updating in the system tray.

## Manage tasks from the command line

Open PowerShell in the extracted folder. Keep the pipelines in these examples so PowerShell waits for the desktop executable and captures its exit code.

```powershell
$task = .\CoconutReminder.exe add "Check the build" --repo demo --kind review --json | ConvertFrom-Json
.\CoconutReminder.exe list --repo demo | Out-Host
.\CoconutReminder.exe update $task.id --progress 80 --detail "Checking logs" | Out-Host
.\CoconutReminder.exe done $task.id | Out-Host
.\CoconutReminder.exe --help | Out-Host
```

- `list` shows active tasks by default. Use `--state archived` to see the archive or `--state all` for both. These commands exclude Orca sessions.
- Use `suspend` and `resume` to pause or resume a task. Archive it with `done`, `fail`, or `cancel`. These commands and `update` require the full ID of an active task.
- With `--json`, `list` returns an array and other task commands return a single object. Exit codes are `0` for success, `1` for an operation that failed, and `2` for invalid arguments. Errors go to stderr.

Commands update the running board over a named pipe for the current user without opening a window. When the board is closed, commands read or write local data and exit. If you use a custom data folder, pass the same `--data-dir <path>` to the board and CLI. Exit any older version from the tray before upgrading. This version removes the local HTTP API and the `taskhub` scripts.
