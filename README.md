# CoconutReminder

纯本地运行的 Windows WPF 原生桌面任务气泡提醒工具（暖米莫兰迪竖屏底板 + 零配置动态项目配色 + 双页签配置管理 + 浮动气泡任务 + 常态隐藏的条状归档抽屉 + 内嵌本地 HTTP JSON API + Per-Monitor V2 高 DPI 清晰渲染 + 开机自启与状态恢复）。

## 核心特性

- **暖米莫兰迪竖屏底板**：默认 `400 × 660` 无边框圆角底板（支持拖拽移动与八方向边缘缩放），柔和暖点阵纸感底纹，顶栏展示 `CoconutReminder`、API 端口指示与快捷操作按钮。
- **零配置开箱即用 & 动态项目配色**：
  - 无需预先配置任何项目，直接向 `/api/tasks` 推送任意短名或本地目录路径即可使用：
    - 若在 `repos.json` 中命中 `key` 或 `aliases`（支持忽略大小写、统一 `/` 与 `\`、去尾斜杠及子路径前缀匹配，如 `D:\workspace\web-app` 可匹配 `D:\workspace\web-app\src\App.tsx`），自动归一为对应项目 `key`；
    - 未配置的路径自动提取末级目录名（如 `D:\code\my-service\` → `my-service`），短名原样保留。
  - 内置 8 套低饱和暖米莫兰迪色池（雾灰蓝 `#7E93A6`、鼠尾草抹茶 `#849B85`、干枯藕粉紫 `#A48996`、焦糖奶茶杏 `#C2956B`、暖陶红 `#B87D6D`、暖姜黄 `#B8985E`、莫兰迪青灰 `#6E9494`、燕麦暖灰 `#A39586`），未配置项目按 `key` 确定性哈希自动配色；也支持任意 `#RGB`/`#RRGGBB` 自定义颜色自动派生 3 段柔和径向渐变、底轨、进度弧与 WCAG ≥ 4.8:1 高对比文字色。
  - 顶栏筛选栏固定首项 `全部 (N)`，随后展示已常驻（`pinned: true`）的项目以及当前活跃任务中出现的动态项目，无任务且未常驻时自动隐藏。
- **统一双页签「配置管理」面板（`标签` / `项目` + 打开配置目录）**：
  - 点击顶栏配置按钮或系统托盘右键「配置管理（标签与项目）...」即可打开。
  - **`标签` 页签**：维护本地 `tags.json`（增删改、任意 Hex 颜色、8 枚暖莫兰迪色点、原生取色器、外双环强调开关与实时预览）。首次启动默认包含 `mr_merge`（`MR`，`#C97E6D`，开启外双环），兼容 `mr` / `merge_mr` / `merge-mr` / `mr-merge` 别名。
  - **`项目` 页签**：维护本地 `repos.json`（增删改、展示名称、别名与路径映射、任意 Hex / 快捷色点 / 取色器、常驻顶栏开关与气泡/胶囊实时预览）。
  - 顶部内置 **「打开配置目录」** 按钮，一键打开本地配置文件所在目录；修改保存后所有活跃气泡、筛选栏、悬停详情卡、归档抽屉与手动新建弹窗即时热刷新。
- **浮动气泡物理画布**：
  - 基于 `CompositionTarget.Rendering` 与 `Stopwatch` 驱动的显示器原生刷新率物理循环（自动跟齐 60Hz / 120Hz / 144Hz VSync，缩进托盘、最小化或无活跃气泡时立即注销回调，空闲 CPU 占用为 0%）。
  - 柔和有机漂浮 + 圆形软排斥防重叠 + 画布边界回弹 + 气泡直径随数量自适应；鼠标悬停静止并放大 1.05x 弹出详情卡（支持一键 `✓ 完成归档` / `✕ 标记失败` 与打开关联链接）；支持左键拖拽调整位置。
  - 区分 `running`（精确弧形进度环或柔和旋转弧 + 呼吸微光）、`blocked`（暖姜虚线环 + `等待/阻塞`）、`queued`（柔和稍小气泡 + `排队中`）。
- **Per-Monitor V2 高 DPI 清晰渲染与纯系统托盘常驻**：
  - 嵌入 `PerMonitorV2` 清单与多分辨率图标，独立兄弟阴影层确保文字原生 ClearType 清晰渲染。
  - 隐藏任务栏、Alt+Tab 与 Win+Tab（`ShowInTaskbar=False` + `WS_EX_TOOLWINDOW`），左键单击托盘图标智能切换显示置前/隐藏到托盘，支持单实例唤醒与完成/失败气泡提醒。
- **内嵌本地 HTTP API + PID/TTL 巡检 + 原子持久化**：
  - 默认监听 `http://127.0.0.1:17890`（支持 `--port` 参数与 `COCONUT_REMINDER_PORT` → `COCONUT_PORT` → `REPO_BUBBLES_PORT` 环境变量优先级）。
  - 内置每 10 秒 PID 存活（防 PID 复用）与 TTL 心跳超时自动归档巡检。
  - 数据原子写入 `%LocalAppData%\CoconutReminder\`（支持 `--data-dir` 与 `COCONUT_REMINDER_DATA_DIR` 覆盖，并自动一次性无损迁移旧目录历史数据）。

## 构建、测试与发布

```powershell
# 构建解决方案
dotnet build CoconutReminder.sln

# 运行全部单元测试
dotnet test CoconutReminder.sln

# 发布单文件 EXE 到 publish\CoconutReminder.exe
.\scripts\publish.ps1

# 停止运行中的旧实例后重新发布
.\scripts\publish.ps1 -StopRunning
```

## 配置文件说明

默认数据目录为 `%LocalAppData%\CoconutReminder\`（可通过 `--data-dir <目录>` 或环境变量 `COCONUT_REMINDER_DATA_DIR` 自定义）：

| 文件 | 说明 |
| --- | --- |
| `repos.json` | 本地项目配置列表（`key` / `displayName` / `color` / `aliases` / `pinned`），首次启动以空列表初始化，示例见 [`examples/repos.example.json`](examples/repos.example.json) |
| `tags.json` | 本地自定义标签配置列表（`key` / `label` / `color` / `highlightRing`），示例见 [`examples/tags.example.json`](examples/tags.example.json) |
| `tasks.json` | 活跃任务（含归一化坐标 `normX`/`normY`）与归档历史 |
| `window-state.json` | 窗口物理/DIP 坐标、尺寸、DPI、置顶状态、筛选项目与自启偏好 |

开机自启动写入用户级注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\CoconutReminder`（无需管理员权限），可在托盘右键菜单随时开关。

## 本地 HTTP API

默认地址：`http://127.0.0.1:17890`

| 方法与路径 | 说明 |
| --- | --- |
| `GET /api/health` | 健康检查，返回 `{ ok, port, activeCount, archivedCount, version }` |
| `GET /api/tasks?state=active\|archived\|all&repo=...&kind=...` | 查询任务列表（`repo` 支持短名、别名或本地路径） |
| `GET /api/tasks/{id}` | 查询单条任务详情 |
| `POST /api/tasks` | 注册新任务或按 `id` 幂等更新 |
| `PATCH /api/tasks/{id}` | 局部更新任务字段；将 `status` 设为终态时自动归档 |
| `POST /api/tasks/{id}/complete` | 完成并归档（`status`: `done` / `failed` / `cancelled`） |
| `DELETE /api/tasks/{id}` | 删除任务 |
| `POST /api/archive/clear` | 清空全部已归档记录 |
| `GET /api/repos` | 获取全部已配置项目 `{ repos: [...] }` |
| `POST /api/repos` | 新增或按 `key` 更新单条项目配置（校验合法 `key` 与 `#RGB`/`#RRGGBB` 颜色） |
| `PUT /api/repos` | 整体替换项目配置列表 `{ repos: [...] }` |
| `DELETE /api/repos/{key}` | 删除指定 `key` 的项目配置 |
| `GET /api/tags` | 获取全部自定义标签 `{ tags: [...] }` |
| `POST /api/tags` | 新增或按 `key` 更新单条标签（`key` / `label` / `color` / `highlightRing`） |
| `PUT /api/tags` | 整体替换标签配置列表 `{ tags: [...] }` |
| `DELETE /api/tags/{key}` | 删除指定 `key` 的自定义标签 |

`POST /api/tasks` 支持字段：
`id?`、`repo`（必填，自动按 `repos.json` 或路径末级目录规范化）、`name`（必填）、`kind?`（默认 `general`；可传任意已配置或未配置自定义标签 key）、`url?`（可选 HTTP/HTTPS 关联链接）、`status?`（`running` / `queued` / `blocked`，默认 `running`）、`progress?`（`0..100`）、`detail?`、`source?`、`pid?`、`ttlSeconds?`。

## 调用示例

### 1. 配套命令行脚本

```powershell
.\scripts\taskhub.ps1 health
.\scripts\taskhub.ps1 start web-app "构建前端生产包" -Id build-01 -Progress 20 -Detail "正在编译 TypeScript"
.\scripts\taskhub.ps1 start -Id mr-42 -Repo web-app -Name "合并 MR !42 到 main" -Kind mr_merge -Url "https://example.com/org/web-app/-/merge_requests/42" -Progress 30 -Detail "CI 流水线检查中" -Source "agent"
.\scripts\taskhub.ps1 update build-01 -Progress 80 -Detail "正在打包静态资源"
.\scripts\taskhub.ps1 done build-01 -Detail "构建产物输出成功"
.\scripts\taskhub.ps1 list -State active -Kind mr_merge
```

CMD 下可直接调用 `scripts\taskhub.cmd`：

```cmd
scripts\taskhub.cmd start D:\workspace\api-server "运行集成测试" -Id api-test-01
scripts\taskhub.cmd done api-test-01 -Detail "全部通过"
```

### 2. PowerShell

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

### 3. curl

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

### 4. Python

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
