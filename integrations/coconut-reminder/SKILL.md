---
name: coconut-reminder
description: 在用户要求向 CoconutReminder 桌面看板同步任务，或当前项目已约定使用 CoconutReminder 跟踪工作时，通过本机 API 创建气泡、报告进度和归档。适用于构建、测试和其他多步骤工作。
---

# CoconutReminder 任务同步

仅向当前机器的 CoconutReminder 报告本次工作。优先使用用户指定的端口，其次依次检查 `COCONUT_REMINDER_PORT`、`COCONUT_PORT`、`REPO_BUBBLES_PORT`，默认 17890。

## 操作

在 PowerShell 中用本文件同目录的 `taskhub.cmd`。下面的相对路径以该目录为基准，实际调用时可把 `$cli` 换成脚本的绝对路径，保留工作项目原有目录。

```powershell
$cli = (Resolve-Path .\taskhub.cmd).Path
& $cli health -Json
```

确认返回 `ok=true` 和对应端口再发送任务。如果端口不可用、接口无法识别或脚本缺失，告知用户本次未同步并继续原任务。无需替用户安装或启动服务。

- 以短项目名或项目目录作为 `repo`。任务名写用户能识别的目标，详情只发简短进展，避免携带令牌、完整日志或敏感数据。
- 每次独立工作生成新 ID，记录实际 ID 直至结束。只更新自己创建的气泡。不同终端命令之间如果变量不保留，直接使用上一步的 ID 字符串。
- 有可量化进度才写 `-Progress`。等待用户或外部条件时用 `-Status blocked`，恢复时改回 `running`。只给受监控的长驻进程传 `-ProcessId`。只有能持续发送心跳才设置 `-TtlSeconds`。
- 在主要里程碑更新，按真实结果执行一次 `done`、`fail` 或 `cancel`。未完成的工作保持活跃。

```powershell
$id = 'agent-' + [Guid]::NewGuid().ToString('N')
& $cli start demo "运行集成测试" -Id $id -Source agent -Json
& $cli update $id -Progress 50 -Detail "已通过 6 / 12 项" -Json
& $cli done $id -Detail "全部 12 项通过" -Json
```

如果用户显式指定了端口，每条命令均追加同一个 `-Port` 参数。回应用户时以实际执行结果为准。
