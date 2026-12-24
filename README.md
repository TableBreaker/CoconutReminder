<p align="center">
  <strong>English</strong> | <a href="README.zh-CN.md">简体中文</a>
</p>

# CoconutReminder

CoconutReminder shows local Orca sessions and personal tasks as bubbles on your Windows desktop. See which agents are working and which need your attention without switching between chats.

| Task board | Add a task | Archive |
| :---: | :---: | :---: |
| [![Task bubbles from several projects](docs/screenshots/en/board.png)](docs/screenshots/en/board.png) | [![Adding a tag, notes, and a link to a task](docs/screenshots/en/new-task.png)](docs/screenshots/en/new-task.png) | [![Elapsed times and results for archived tasks](docs/screenshots/en/archive.png)](docs/screenshots/en/archive.png) |

## Quick start

Extract the Windows x64 ZIP and double-click `CoconutReminder.exe`. You can manage personal tasks without Orca.

**Connect Orca (optional, one-time setup)**

1. In Orca, open **Settings → Plugins** and choose **Add plugin → From a folder…**.
2. Select `integrations\orca` in the folder you extracted. Review the source and permissions, click **Install**, and make sure **CoconutReminder** is enabled.

## Using the board

- **Follow sessions.** Each active session has a bubble showing the project, agent, and title. A dashed ring means the agent is waiting. Hover for details and elapsed time. When the turn ends, the bubble disappears without an archive entry.
- **Add a task.** Click **+** in the top bar, type a name, and press Enter. Open **More Options** to add a tag, notes, or a link.
- **Manage personal tasks.** Hover over a bubble to suspend, resume, complete, or mark the task as failed. Click **Archived** at the bottom to search past tasks.
- **Organize the board.** Click a project name to filter the board. Drag bubbles to rearrange them. Customize project colors and tags in **Settings**.
- **Keep the board handy.** Click the pin to keep the window on top, or drag it to the top of the screen to auto-hide it. Hover over the thin strip to bring it back. Sessions keep updating in the system tray.
