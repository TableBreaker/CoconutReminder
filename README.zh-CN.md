<p align="center">
  <a href="README.md">English</a> | <strong>简体中文</strong>
</p>

# CoconutReminder

CoconutReminder 把本机 Orca 会话和手动任务显示为 Windows 桌面上的气泡。无需来回切换窗口，就能看出哪些 Agent 正在工作，哪些在等你回应。

| 任务看板 | 添加任务 | 归档记录 |
| :---: | :---: | :---: |
| [![会话气泡中的 Agent 图标、模型、推理强度和悬停详情](docs/screenshots/board.png)](docs/screenshots/board.png) | [![为任务填写标签、说明和链接](docs/screenshots/new-task.png)](docs/screenshots/new-task.png) | [![查看已归档任务的耗时和结果](docs/screenshots/archive.png)](docs/screenshots/archive.png) |

截图使用示例数据，点击可查看大图。

## 快速开始

解压 Windows x64 发行包，双击 `CoconutReminder.exe` 即可使用。手动管理任务无需安装 Orca。

**连接 Orca（可选，只需一次）**

1. 在 Orca 中打开 **Settings → Plugins**，选择 **Add plugin → From a folder…**。
2. 选择解压目录下的 `integrations\orca` 文件夹。核对来源和权限后点击 **Install**，确认 **CoconutReminder** 已启用。

## 使用看板

- **查看会话**　每个气泡显示项目和标题。Orca 提供模型和推理强度时，气泡会把它们列在 Agent 图标旁。空间不足时只保留图标或隐藏这一行，悬停可查看详情。
- **识别等待**　虚线环表示会话正在等待。恢复工作后沿用原气泡，本轮结束自动收起，不计入归档。
- **添加任务**　点击顶栏的 **＋**，输入名称后按回车。展开「更多选项」可添加标签、说明和链接。
- **管理手动任务**　悬停在气泡上可挂起、恢复、完成归档或标记失败。点击底部「已归档」搜索历史记录。
- **整理看板**　点击项目名筛选，拖动气泡调整位置。在「配置管理」里可以设置项目颜色和标签。
- **让看板随手可用**　点击图钉将窗口置顶，或拖到屏幕顶部让它自动隐藏。鼠标移到顶部细线上即可展开。最小化到托盘后，会话仍会更新。

## 命令行管理任务

在解压目录打开 PowerShell，运行以下命令。保留示例中的管道，让 PowerShell 等待桌面程序执行完毕并获取退出码。

```powershell
$task = .\CoconutReminder.exe add "检查构建结果" --repo demo --kind review --json | ConvertFrom-Json
.\CoconutReminder.exe list --repo demo | Out-Host
.\CoconutReminder.exe update $task.id --progress 80 --detail "正在核对日志" | Out-Host
.\CoconutReminder.exe done $task.id | Out-Host
.\CoconutReminder.exe --help | Out-Host
```

- `list` 默认只列出活动任务。用 `--state archived` 查看归档，或用 `--state all` 查看全部。Orca 会话气泡不参与这些命令。
- 用 `suspend`、`resume` 挂起或恢复任务，用 `done`、`fail`、`cancel` 归档任务。以上命令和 `update` 都需要活动任务的完整 ID。
- `--json` 让 `list` 输出数组，其他任务命令输出单个对象。退出码 `0` 表示成功，`1` 表示操作失败，`2` 表示参数错误。错误信息写入标准错误流。

看板运行时，命令通过当前用户的命名管道更新看板，无需打开窗口。看板关闭时，命令直接读写本地数据并退出。使用自定义数据目录时，给看板和命令传入相同的 `--data-dir <路径>`。升级前请先从托盘退出旧版。新版已移除本地 HTTP 接口和 `taskhub` 脚本。

## 排查看板意外退出

右键托盘图标，选择 **打开日志目录**。即使看板已退出，也可以在资源管理器中打开 `%LOCALAPPDATA%\CoconutReminder\logs`。指定了自定义数据目录时，日志就在该目录下的 `logs` 文件夹。

- `lifecycle.jsonl` 记录主进程启动、重复启动、窗口显示和隐藏、退出请求及退出码。`started` 中的 `launch` 包含可用的父进程和 Windows 作业信息。`secondary` 表示已有看板在运行。
- `crash.jsonl` 在捕获到未处理异常时创建，包含异常类型、错误码和调用栈。用 `runId` 关联同一次运行的记录。
- 看板每分钟更新一次 `running.json` 的修改时间，正常退出时删除该文件。若系统强制结束进程，可能来不及写入崩溃日志。下次启动时，`previous_run_incomplete` 中的 `lastSeen` 是上次更新标记的时间，无法据此确定退出时刻或原因。

日志只保存在本机，每份日志达到 2 MiB 后轮换，保留一份 `.1` 备份。日志省略任务内容、会话内容、完整命令行和异常消息。日常 CLI 操作不写入看板日志。
