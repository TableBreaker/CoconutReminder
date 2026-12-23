---
name: coconut-reminder
description: Sync multi-step tasks to the local CoconutReminder desktop bubble board via its local HTTP API (create bubbles, report progress/blocked states, and archive outcomes). Use when asked to track progress in CoconutReminder or when workspace rules enable task tracking.
---

# CoconutReminder Task Sync

Report only to the local CoconutReminder instance on this machine. Resolve the port in priority order: user-specified port, `COCONUT_REMINDER_PORT`, `COCONUT_PORT`, `REPO_BUBBLES_PORT`, defaulting to `17890`.

## Usage

Invoke `taskhub.cmd` in the same directory as this skill using PowerShell. The relative path below assumes that directory; when working in another repo, call the script by its absolute path while keeping your current working directory.

```powershell
$cli = (Resolve-Path .\taskhub.cmd).Path
& $cli health -Json
```

Confirm `ok=true` and the expected port before sending tasks. If the port is unreachable, the API is unrecognizable, or the script is missing, briefly note that syncing was skipped and continue the main task without installing or launching the service.

- Use a short project name or local project directory for `repo`. Use a clear, recognizable task name and keep `detail` concise; never include secrets, tokens, or full logs.
- Generate a fresh ID for each independent run and keep using that same ID until archiving. Only update bubbles you created. If shell variables do not persist across commands, pass the literal ID string.
- Set `-Progress` only when progress is measurable. Use `-Status blocked` while waiting on user confirmation or external conditions, and switch back to `running` when resumed. Pass `-ProcessId` only for long-running monitored processes, and `-TtlSeconds` only when sending periodic heartbeats.
- Update at meaningful milestones and archive once with `done`, `fail`, or `cancel` based on the actual outcome. Leave unfinished tasks active.
- If the user wants a task to stay visible as a small bubble, use `& $cli suspend $id -Json`. Progress updates keep it suspended. Use `& $cli resume $id -Json` to restore the full bubble. Suspension pauses PID and heartbeat checks. You can archive a suspended task directly.

```powershell
$id = 'agent-' + [Guid]::NewGuid().ToString('N')
& $cli start demo "Run integration tests" -Id $id -Source agent -Json
& $cli update $id -Progress 50 -Detail "Passed 6 / 12 checks" -Json
& $cli done $id -Detail "All 12 checks passed" -Json
```

If a non-default port was specified, append the same `-Port` argument to every command. Report actual results back to the user.
