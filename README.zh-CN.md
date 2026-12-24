<p align="center">
  <a href="README.md">English</a> | <strong>简体中文</strong>
</p>

# CoconutReminder

**在 Windows 桌面查看本机 Orca 会话。** Orca 插件推送工作和等待状态。每个活跃会话显示一个气泡，包含项目、Agent、标题和从首次观测起的时长。你也可以手动添加任务。

**开始使用**　解压 Windows x64 发行包，双击 `CoconutReminder.exe`。程序自带 .NET 10 运行时，最小化到托盘后仍能接收更新。内置简体中文与英文界面（默认跟随 Windows 系统语言，可在配置面板或托盘菜单中实时切换）。

| 任务看板 | 添加任务 | 归档记录 |
| :---: | :---: | :---: |
| [![看板上的 5 个示例任务，包含进行中、阻塞和排队状态](docs/screenshots/board.png)](docs/screenshots/board.png) | [![添加任务并展开更多选项，填写标签、说明和链接](docs/screenshots/new-task.png)](docs/screenshots/new-task.png) | [![归档抽屉显示任务耗时、结果和失败原因](docs/screenshots/archive.png)](docs/screenshots/archive.png) |

截图使用虚构的项目和任务。点击任意图片可查看大图。

## 查看 Orca 会话

启动本机 Orca，确认 PowerShell 能找到 `orca.exe`。在解压目录或源码根目录中安装随附插件（在 Orca 1.4.321 上验证）。

```powershell
$plugin = (Resolve-Path .\integrations\orca).Path
orca plugin install $plugin --environment local
```

Orca 首次安装时会列出权限和审批命令。确认来源后，执行其提供的带 `--approve` 的命令。插件以当前用户权限运行 Node Worker，申请 `agent:read`，只通过 Windows 命名管道传递窗格标识、状态和时间戳。无需修改 Agent 的规则、Skill 或 Hooks。

启动 `CoconutReminder.exe`。程序在启动、插件重新连接、发现未知的活跃窗格时调用本机 CLI 获取会话标识、标题和项目。已识别会话的变化直接来自插件，无定时 CLI 轮询。

- 首次看到 `working` 就显示气泡。`blocked` 和 `waiting` 显示为等待，恢复工作后沿用同一个气泡。
- 收到 `done` 后收起气泡。会话只保存在内存中，不写入任务归档，不弹出通知。重启后从首次观测重新计时。
- 查询失败或会话临时缺失时保留上次状态。未安装或停用插件时，启动快照不会持续更新。每次只运行一个接收事件的看板实例。
- 用 `orca plugin list --environment local` 检查 `local.coconut-reminder`。空闲时 Worker 可以休眠，下次事件会唤醒它。卸载可执行 `orca plugin uninstall local.coconut-reminder --environment local`。手动任务不依赖插件。

旧版使用者可以移除之前安装的 `coconut-reminder` Skill 和强制上报规则。新版已移除外部任务注册入口。

## 手动任务与日常使用

1. **添加任务。** 点击空白页的「添加任务」或顶栏的「＋」，输入名称后按回车。项目可选，留空归入 `other`。展开「更多选项」可设置初始状态、标签、详情和 HTTP/HTTPS 链接。
2. **查看进度。** 点击项目名筛选，拖动气泡调整位置。悬停可查看详情、打开关联链接，或标记完成和失败。虚线环表示等待，较小的气泡表示排队。
3. **挂起长期等待的任务。** 悬停后点「挂起」，或在添加任务的「更多选项」里勾选「创建时挂起」。气泡会缩成带暂停符号的小圆，在原画布内缓慢自由漂动。悬停可查看挂起时长、完整标题和链接，点「恢复」显示最新进度，也可直接归档。挂起会保留到下次启动。
4. **回看结果。** 点击底部「已归档」，按任务名、项目、来源或说明搜索。每批加载 20 条，最多保留 500 条。按 Esc 可取消清空确认，再按一次收起抽屉。

> 「清空已归档」会删除全部归档，包括搜索未命中的记录。确认前请核对总数。

### 窗口、托盘与语言

顶栏从左到右依次为置顶、配置、添加任务、最小化、最大化或还原、退出。拖动标题栏移动窗口，拖动边缘调整大小，双击标题栏切换最大化。

- **贴顶自动隐藏** 默认开启。把窗口拖到屏幕工作区顶部附近松手，移开鼠标后窗口会收成一条横向细线。悬停在细线上即可展开，向下拖离顶部即可解除吸附。使用 Windows 分屏布局时，即使窗口顶部贴边也会保持展开。仅靠近左右两侧或底部不会触发隐藏。添加任务、配置和查看归档时窗口保持展开。可在托盘右键菜单中关闭此功能。
- **最小化（−）** 会收进系统托盘，程序继续接收 Orca 事件。单击托盘图标可显示或隐藏窗口。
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

任务接口和 `taskhub` 脚本仅管理已有任务。新任务在看板中手动添加。Orca 会话计入看板和托盘的活跃数量，不通过本地 API 暴露。

| 方法与路径 | 说明 |
| --- | --- |
| `GET /api/health` | 健康检查，返回 `{ ok, port, activeCount, archivedCount, version }` |
| `GET /api/tasks?state=active\|archived\|all&repo=...&kind=...` | 查询任务列表（`repo` 支持短名、别名或本地路径） |
| `GET /api/tasks/{id}` | 查询单条任务详情 |
| `PATCH /api/tasks/{id}` | 更新已有任务。将 `status` 设为终态时自动归档，已归档的任务不能通过 API 重新激活 |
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

### 查询已有任务

```powershell
Invoke-RestMethod -Uri 'http://127.0.0.1:17890/api/tasks?state=active'
```

## 开发与发布

在 Windows 上安装支持 .NET 10 的 SDK，在源码仓库根目录打开 PowerShell。

```powershell
dotnet build CoconutReminder.sln -c Release
dotnet test CoconutReminder.sln -c Release
orca plugin validate .\integrations\orca
orca plugin test .\integrations\orca
.\scripts\publish.ps1
```

发布目录为 `publish/CoconutReminder-v<版本>-win-x64/`，旁边是同名 ZIP。双语 README、截图、配置示例和任务管理脚本随 EXE 一起分发。

只更新配套资料时，运行 `.\scripts\publish.ps1 -PackageOnly`，复用同版本 EXE，当前程序可以继续运行。完整发布前建议从托盘正常退出。显式传入 `-StopRunning` 会强制停止目标路径对应的实例，可能丢失尚未写入的进度。

### 代码结构

| 模块 | 职责 |
| --- | --- |
| `App` | 单实例、托盘、自启、本地 API、启动恢复与退出。登录启动时延迟创建窗口 |
| `OrcaPluginSource`、`OrcaCliSource`、`AgentSessions` | 通过 `IAgentSource` 接收状态事件，按需补充会话信息并更新内存中的只读气泡 |
| `MainWindow`、`ProjectFilters` | 窗口尺寸和 DPI、项目筛选、弹层切换、订阅 Store 事件并调度到界面线程 |
| `BubbleBoard`、`FramePacer` | 气泡展示、悬停卡和位置调整。画面跟随 WPF 渲染时钟逐帧更新，独立于物理模拟频率。窗口隐藏、最小化或画布为空时暂停更新 |
| `BubblePhysicsEngine`、`BubblePhysicsWorld` | 使用 [Box2D.NET](THIRD-PARTY-NOTICES.md) 模拟气泡漂浮和碰撞，日常频率为 60 Hz，高速碰撞时可短暂提升至 240 Hz |
| `ArchiveDrawer` | 归档快照、延迟搜索、分批显示和全量删除确认 |
| `ManualTaskPanel`、`SettingsPanel` | 任务输入、标签和项目草稿、调色预览、MR 模板与语言切换 |
| `LocalizationService` | 内嵌中英文词条、系统语言检测与运行时动态切换 |
| `TaskStore`、`TagStore`、`RepoStore` | 任务状态、标签和项目配置的唯一数据源 |
| `PersistenceService`、`LegacyMigrationService` | 原子写盘和旧版数据迁移 |

进度与心跳立即更新内存，桌面应用合并约 300 毫秒内的写盘请求。新增、状态变化、删除和正常退出会刷新待保存数据。进程被强制终止时，最后一批进度可能还没写盘。PID 和 TTL 每 10 秒巡检一次。
