<p align="center">
  <a href="README.md">English</a> | <strong>简体中文</strong>
</p>

# CoconutReminder

**把 AI Agent 的任务进度放到 Windows 桌面上。** 让 Agent 在开始构建、运行测试或等待确认时更新同一个气泡。多个项目同时运行时，看一眼就知道哪项还在跑、哪项需要你处理。任务结束后，Agent 可以把结果和失败原因写入归档。

**发行包自带 Agent Skill 和命令行脚本，也开放本地 HTTP API。** 能在本机执行命令或发送 HTTP 请求的 Agent 都可以接入。你也可以手动添加任务。

**开始使用**　解压 Windows x64 发行包，双击 `CoconutReminder.exe`。程序自带 .NET 10 运行时，最小化到托盘后仍能接收更新。内置简体中文与英文界面（默认跟随 Windows 系统语言，可在配置面板或托盘菜单中实时切换）。

| 任务看板 | 添加任务 | 归档记录 |
| :---: | :---: | :---: |
| [![看板上的 5 个示例任务，包含进行中、阻塞和排队状态](docs/screenshots/board.png)](docs/screenshots/board.png) | [![添加任务并展开更多选项，填写标签、说明和链接](docs/screenshots/new-task.png)](docs/screenshots/new-task.png) | [![归档抽屉显示任务耗时、结果和失败原因](docs/screenshots/archive.png)](docs/screenshots/archive.png) |

截图使用虚构的项目和任务。点击任意图片可查看大图。

## AI Agent 快速接入

| Agent 的能力 | 推荐方式 | 如何开始 |
| --- | --- | --- |
| 支持本地 Skill | 加载 `coconut-reminder` | 配置一次，之后用自然语言要求同步 |
| 能执行 Windows 命令 | 调用 `taskhub.cmd` | 用 `-Json` 获取结构化结果，适合脚本和自动化任务 |
| 能访问看板所在电脑的本地接口 | 直接调用 HTTP API | 用现有 HTTP 客户端发送 JSON，无需安装 Skill 或专用 SDK |

看板默认只监听 `127.0.0.1:17890`。如果 Agent 在远端运行，需通过本机执行器调用脚本或接口。远端环境的 `127.0.0.1` 指向远端自身。

### 用 Skill 接入

- **使用发行包**　将解压目录中的整个 `integrations` 文件夹复制到客户端的技能目录，改名为 `coconut-reminder`。保留 `SKILL.md`、`taskhub.cmd` 和 `taskhub.ps1` 在同一目录。
- **使用源码**　在客户端的技能目录中新建 `coconut-reminder` 文件夹，将 `integrations/coconut-reminder/SKILL.md`、`scripts/taskhub.cmd` 和 `scripts/taskhub.ps1` 一起复制进去。

启动看板，让客户端加载 Skill，然后把下面这段话发给 Agent。

> 请运行当前项目的测试，用 CoconutReminder 显示进度。开始时创建气泡，每完成一组测试就更新进展。需要我确认时标记为阻塞，结束后按实际结果归档，并写明失败原因。

#### 通过 `AGENTS.md` 规则强制全局默认开启

看板不会自动扫描 Agent 会话。如果希望所有多步骤任务默认自动同步，而不用每次对话都手动提醒，可以将下面这段规则写入全局指令文件（如全局 `AGENTS.md`、`GEMINI.md`、`CLAUDE.md` 或客户端的全局 Rules 设置）：

```markdown
## CoconutReminder 默认任务同步

在执行多步骤工作、仓库开发/调研、构建/测试或较耗时任务时，默认按 `coconut-reminder` skill 通过本机 API 向 CoconutReminder 桌面看板创建气泡、在关键节点更新进度，并在完成/失败/取消时归档（纯问答或单步小操作除外）。若本机 CoconutReminder 服务未启动或不可用，简短告知本次未同步并继续执行原任务，无需自行启动或安装服务。
```

若只需要对单个仓库生效，将同一段规则写入该仓库根目录的 `AGENTS.md` 即可。

### 用命令行验证接入

在解压目录打开 PowerShell，逐行运行。使用源码时，将第一行中的 `.\integrations\taskhub.cmd` 改为 `.\scripts\taskhub.cmd`。Agent 在其他项目目录工作时，可直接使用脚本的绝对路径。

```powershell
$cli = (Resolve-Path '.\integrations\taskhub.cmd').Path
& $cli health -Json
```

确认返回的 `ok` 为 `true`，端口与托盘显示的一致。接着试跑一条示例任务，观察同一个气泡从创建、等待确认、恢复运行到归档的变化。

```powershell
$id = 'demo-' + [guid]::NewGuid().ToString('N')
& $cli start web "构建首页资源" -Id $id -Source agent -Json
& $cli update $id -Progress 72 -Detail "正在打包静态资源" -Json
& $cli update $id -Status blocked -Detail "等待确认预览效果" -Json
& $cli update $id -Status running -Progress 90 -Detail "正在生成预览" -Json
& $cli done $id -Detail "构建完成" -Json
```

任务失败时用 `fail` 代替 `done`，取消时用 `cancel`。还可以用 `-Kind` 和 `-Url` 关联标签与链接，用 `list` 筛选活跃任务。

```powershell
$reviewId = 'review-' + [guid]::NewGuid().ToString('N')
& $cli start web "检查合并请求" -Id $reviewId -Kind mr_merge -Url "https://example.com/web/-/merge_requests/42" -Source agent -Json
& $cli suspend $reviewId -Json
& $cli list -State active -Kind mr_merge -Json
& $cli resume $reviewId -Json
& $cli done $reviewId -Detail "评审完成" -Json
```

**每次独立运行建议使用新 ID。** 复用已归档的 ID 并切回活跃状态，会重新计时，清除旧进度、详情、PID 和心跳设置，默认保留标签、链接和位置。同一 ID 只保留一条记录。

### 直接调用 HTTP API

先请求 `GET /api/health`，再用 `POST /api/tasks` 创建气泡。保存响应中的 `id`，后续通过 `PATCH /api/tasks/{id}` 更新进度，通过 `POST /api/tasks/{id}/complete` 提交结果。下方「本地 HTTP API」提供字段说明和 PowerShell、curl、Python 示例。

## 日常使用

1. **添加任务。** 点击空白页的「添加任务」或顶栏的「＋」，输入名称后按回车。项目可选，留空归入 `other`。展开「更多选项」可设置初始状态、标签、详情和 HTTP/HTTPS 链接。
2. **查看进度。** 点击项目名筛选，拖动气泡调整位置。悬停可查看详情、打开关联链接，或标记完成和失败。虚线环表示等待，较小的气泡表示排队。
3. **挂起长期等待的任务。** 悬停后点「挂起」，或在添加任务的「更多选项」里勾选「创建时挂起」。气泡会缩成带暂停符号的小圆，在原画布内缓慢自由漂动。悬停可查看挂起时长、完整标题和链接，点「恢复」显示最新进度，也可直接归档。挂起会保留到下次启动。
4. **回看结果。** 点击底部「已归档」，按任务名、项目、来源或说明搜索。每批加载 20 条，最多保留 500 条。按 Esc 可取消清空确认，再按一次收起抽屉。

> 「清空已归档」会删除全部归档，包括搜索未命中的记录。确认前请核对总数。

### 窗口、托盘与语言

顶栏从左到右依次为置顶、配置、添加任务、最小化、最大化或还原、退出。拖动标题栏移动窗口，拖动边缘调整大小，双击标题栏切换最大化。

- **贴顶自动隐藏** 默认开启。把窗口拖到屏幕工作区顶部附近松手，移开鼠标后窗口会收成一条横向细线。悬停在细线上即可展开，向下拖离顶部即可解除吸附。使用 Windows 分屏布局时，即使窗口顶部贴边也会保持展开。仅靠近左右两侧或底部不会触发隐藏。添加任务、配置和查看归档时窗口保持展开。可在托盘右键菜单中关闭此功能。
- **最小化（−）** 会收进系统托盘，程序继续接收任务。单击托盘图标可显示或隐藏窗口。
- **退出（×）** 会关闭程序并停止本地接口。也可以右键托盘图标选择「退出」。
- **开机自启动** 默认关闭。在托盘右键菜单中开启后，登录 Windows 时仅显示托盘图标。该菜单也能复制 API 地址、打开配置目录和切换语言。
- **界面语言** 默认跟随系统语言（简体中文 / English），可在配置面板底部或托盘右键菜单中即时切换，无需重启。

### 项目与标签

在「配置管理」中设置项目颜色、目录别名和常驻筛选。添加任务时既可填写短名，也可粘贴本地路径。路径匹配别名时归入对应项目，否则默认取末级目录名。

新安装的标签列表为空。可以自行创建「发布」「评审」等标签。需要标记合并请求时，在「标签」页点击「填入 MR 模板」并保存。升级会保留已有标签。

## 升级、备份与排障

- **升级（发行包）**　先从托盘退出旧版，再解压运行新版。同一数据目录只允许一个实例，旧版还在运行时，双击新版只会唤醒旧版。若已开启开机自启动，启动新版时会自动把自启路径迁移到新版。
- **升级（源码仓库）**　在仓库根目录运行 `.\scripts\update-release.ps1`，自动下载最新 GitHub Release 并替换到固定目录 `publish\current\`，保持开机自启路径不变并重启新版（无需安装 .NET SDK 或 `gh` CLI）。
- **备份**　右键托盘图标打开配置目录，退出程序后复制整个目录。默认位置为 `%LocalAppData%\CoconutReminder`，可通过 `--data-dir` 或环境变量 `COCONUT_REMINDER_DATA_DIR` 自定义。
- **移除**　先关闭开机自启动，退出后删除解压目录。默认数据目录会保留。
- **API 离线**　仍可手动添加任务。右键托盘图标查看错误详情。若端口冲突，退出后在解压目录运行 `.\CoconutReminder.exe --port 17891`，脚本调用时追加 `-Port 17891`。
- **独立试用**　运行 `.\CoconutReminder.exe --data-dir ".\demo-data" --port 17892`，使用单独的数据目录和端口。自定义目录实例不管理默认实例的开机启动项。

| 文件 | 说明 |
| --- | --- |
| `repos.json` | 本地项目配置列表（`key` / `displayName` / `color` / `aliases` / `pinned`），首次启动以空列表初始化，示例见 [`examples/repos.example.json`](examples/repos.example.json) |
| `tags.json` | 本地自定义标签配置列表（`key` / `label` / `color` / `highlightRing`），示例见 [`examples/tags.example.json`](examples/tags.example.json) |
| `tasks.json` | 活跃任务（含归一化坐标 `normX`/`normY`）与归档历史 |
| `window-state.json` | 窗口物理/DIP 坐标、尺寸、DPI、置顶和贴边状态、筛选项目、语言设置与自启偏好 |

开启自启动后，程序会在当前用户的注册表项 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 中写入 `CoconutReminder`，无需管理员权限。

## 本地 HTTP API

默认监听 `http://127.0.0.1:17890`。端口优先级从高到低依次为 `--port`、`COCONUT_REMINDER_PORT`、`COCONUT_PORT`、`REPO_BUBBLES_PORT`。本机其他进程也可读写任务，请勿在任务中保存密钥。

| 方法与路径 | 说明 |
| --- | --- |
| `GET /api/health` | 健康检查，返回 `{ ok, port, activeCount, archivedCount, version }` |
| `GET /api/tasks?state=active\|archived\|all&repo=...&kind=...` | 查询任务列表（`repo` 支持短名、别名或本地路径） |
| `GET /api/tasks/{id}` | 查询单条任务详情 |
| `POST /api/tasks` | 注册新任务或按 `id` 幂等更新 |
| `PATCH /api/tasks/{id}` | 局部更新任务字段。将 `status` 设为终态时自动归档 |
| `POST /api/tasks/{id}/complete` | 完成并归档（`status`: `done` / `failed` / `cancelled`） |
| `DELETE /api/tasks/{id}` | 删除任务 |
| `POST /api/archive/clear` | 直接清空全部已归档记录，调用方自行确认 |
| `GET /api/repos` | 获取全部已配置项目 `{ repos: [...] }` |
| `POST /api/repos` | 新增或按 `key` 更新单条项目配置（校验合法 `key` 与 `#RGB`/`#RRGGBB` 颜色） |
| `PUT /api/repos` | 整体替换项目配置列表 `{ repos: [...] }` |
| `DELETE /api/repos/{key}` | 删除指定 `key` 的项目配置 |
| `GET /api/tags` | 获取全部自定义标签 `{ tags: [...] }` |
| `POST /api/tags` | 新增或按 `key` 更新单条标签（`key` / `label` / `color` / `highlightRing`） |
| `PUT /api/tags` | 整体替换标签配置列表 `{ tags: [...] }` |
| `DELETE /api/tags/{key}` | 删除指定 `key` 的自定义标签 |

### 创建任务的字段

`POST /api/tasks` 只要求填写 `name`。以下字段均可选。

| 字段 | 用途 |
| --- | --- |
| `id`、`repo` | 任务 ID 和项目名或路径。省略 ID 时自动生成，项目默认为 `other` |
| `status`、`progress` | 状态可选 `running`、`queued`、`blocked`，默认为 `running`。进度为 0 到 100 |
| `isSuspended` | 创建或更新时传 `true` 挂起，传 `false` 恢复。省略时保留已有挂起标记。挂起任务仍属 `active`，可更新状态和进度，返回的 `suspendedAt` 表示本次挂起的开始时间 |
| `kind`、`url` | 标签标识，默认为 `general`。关联链接支持 HTTP 和 HTTPS |
| `detail`、`source` | 详情和任务来源 |
| `pid`、`ttlSeconds` | 监控进程和心跳超时秒数。仅在有持续心跳时设置超时 |

挂起期间暂停 PID 和心跳超时检查。恢复时从当前时间重新计算心跳超时，继续检查原 PID。任务总耗时包含挂起时间。

### PowerShell

```powershell
$body = @{
    id       = "web-build"
    repo     = "D:\workspace\web-app"
    name     = "打包前端发布产物"
    progress = 45
    detail   = "Vite bundle 压缩中"
    source   = "build-script"
} | ConvertTo-Json -Compress

Invoke-RestMethod -Uri "http://127.0.0.1:17890/api/tasks" -Method Post `
    -ContentType "application/json; charset=utf-8" `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($body))
```

### curl

```bash
curl -s http://127.0.0.1:17890/api/health

# 动态配置一个常驻项目
curl -s -X POST http://127.0.0.1:17890/api/repos \
  -H "Content-Type: application/json" \
  -d '{"key":"api-server","displayName":"API Server","color":"#849B85","aliases":["D:\\workspace\\api-server"],"pinned":true}'

# 推送任务（支持直接传子路径，自动归类到 api-server）
curl -s -X POST http://127.0.0.1:17890/api/tasks \
  -H "Content-Type: application/json" \
  -d '{"id":"api-mig","repo":"D:\\workspace\\api-server\\src","name":"执行数据库迁移","progress":60}'

curl -s -X POST http://127.0.0.1:17890/api/tasks/api-mig/complete \
  -H "Content-Type: application/json" \
  -d '{"status":"done","detail":"耗时 1m 24s"}'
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

post("/api/tasks", {"id": "docs-1", "repo": "docs", "name": "生成 API 参考文档", "progress": 50})
post("/api/tasks/docs-1/complete", {"status": "done", "detail": "0 个断链"})
```

## 开发与发布

在 Windows 上安装支持 .NET 10 的 SDK，在源码仓库根目录打开 PowerShell。

```powershell
dotnet build CoconutReminder.sln -c Release
dotnet test CoconutReminder.sln -c Release
.\scripts\publish.ps1
```

发布目录为 `publish/CoconutReminder-v<版本>-win-x64/`，旁边是同名 ZIP。双语 README、截图、配置示例和接入工具随 EXE 一起分发。

只更新配套资料时，运行 `.\scripts\publish.ps1 -PackageOnly`，复用同版本 EXE，当前程序可以继续运行。完整发布前建议从托盘正常退出。显式传入 `-StopRunning` 会强制停止目标路径对应的实例，可能丢失尚未写入的进度。

### 代码结构

| 模块 | 职责 |
| --- | --- |
| `App` | 单实例、托盘、自启、本地 API、启动恢复与退出。登录启动时延迟创建窗口 |
| `MainWindow`、`ProjectFilters` | 窗口尺寸和 DPI、项目筛选、弹层切换、订阅 Store 事件并调度到界面线程 |
| `BubbleBoard`、`FramePacer` | 气泡展示、悬停卡和位置调整。画面跟随 WPF 渲染时钟逐帧更新，独立于物理模拟频率。窗口隐藏、最小化或画布为空时暂停更新 |
| `BubblePhysicsEngine`、`BubblePhysicsWorld` | 使用 [Box2D.NET](THIRD-PARTY-NOTICES.md) 模拟气泡漂浮和碰撞，日常频率为 60 Hz，高速碰撞时可短暂提升至 240 Hz |
| `ArchiveDrawer` | 归档快照、延迟搜索、分批显示和全量删除确认 |
| `ManualTaskPanel`、`SettingsPanel` | 任务输入、标签和项目草稿、调色预览、MR 模板与语言切换 |
| `LocalizationService` | 内嵌中英文词条、系统语言检测与运行时动态切换 |
| `TaskStore`、`TagStore`、`RepoStore` | 任务状态、标签和项目配置的唯一数据源 |
| `PersistenceService`、`LegacyMigrationService` | 原子写盘和旧版数据迁移 |

进度与心跳立即更新内存，桌面应用合并约 300 毫秒内的写盘请求。新增、状态变化、删除和正常退出会刷新待保存数据。进程被强制终止时，最后一批进度可能还没写盘。PID 和 TTL 每 10 秒巡检一次。
