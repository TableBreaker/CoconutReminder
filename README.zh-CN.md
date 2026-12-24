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
