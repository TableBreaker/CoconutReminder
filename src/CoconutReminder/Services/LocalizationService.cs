using System.Globalization;
using System.Windows;
using WpfApplication = System.Windows.Application;

namespace CoconutReminder.Services;

public static class AppLanguage
{
    public const string Auto = "auto";
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";

    public static string NormalizePreference(string? preference)
    {
        if (string.IsNullOrWhiteSpace(preference))
        {
            return Auto;
        }

        var trimmed = preference.Trim();
        if (trimmed.Equals(Auto, StringComparison.OrdinalIgnoreCase))
        {
            return Auto;
        }

        if (trimmed.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return ZhCn;
        }

        if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
        {
            return EnUs;
        }

        return Auto;
    }

    public static string ResolveEffective(string? preference, CultureInfo? systemCulture = null)
    {
        var normalized = NormalizePreference(preference);
        if (normalized != Auto)
        {
            return normalized;
        }

        var culture = systemCulture ?? CultureInfo.CurrentUICulture;
        return culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? ZhCn
            : EnUs;
    }
}

/// <summary>
/// Central in-memory localization registry that stays embedded inside single-file
/// builds and updates WPF DynamicResource bindings and WinForms tray text at runtime.
/// </summary>
public static class L
{
    private const string ResourceMarkerKey = "__CoconutReminderLanguageDictionary";
    private static readonly object Sync = new();

    private static string _preference = AppLanguage.Auto;
    private static string _currentLanguage = AppLanguage.ResolveEffective(AppLanguage.Auto);

    public static event Action? LanguageChanged;

    public static string Preference
    {
        get { lock (Sync) return _preference; }
    }

    public static string CurrentLanguage
    {
        get { lock (Sync) return _currentLanguage; }
    }

    public static bool IsChinese => string.Equals(CurrentLanguage, AppLanguage.ZhCn, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, string> ZhCnStrings => ZhCn;
    public static IReadOnlyDictionary<string, string> EnUsStrings => EnUs;

    public static void Apply(string? preference, CultureInfo? systemCulture = null, bool forceNotify = false)
    {
        var normalizedPref = AppLanguage.NormalizePreference(preference);
        var effectiveLang = AppLanguage.ResolveEffective(normalizedPref, systemCulture);

        bool changed;
        lock (Sync)
        {
            changed = !string.Equals(_preference, normalizedPref, StringComparison.OrdinalIgnoreCase) ||
                      !string.Equals(_currentLanguage, effectiveLang, StringComparison.OrdinalIgnoreCase);
            _preference = normalizedPref;
            _currentLanguage = effectiveLang;
        }

        ApplyToWpfResources(effectiveLang);

        if (changed || forceNotify)
        {
            LanguageChanged?.Invoke();
        }
    }

    public static string Get(string key)
    {
        var table = IsChinese ? ZhCn : EnUs;
        if (table.TryGetValue(key, out var value))
        {
            return value;
        }

        return EnUs.TryGetValue(key, out var fallback) ? fallback : key;
    }

    public static string Format(string key, params object[] args)
    {
        var format = Get(key);
        return args.Length == 0 ? format : string.Format(CultureInfo.CurrentCulture, format, args);
    }

    private static void ApplyToWpfResources(string effectiveLang)
    {
        var app = WpfApplication.Current;
        if (app is null)
        {
            return;
        }

        void UpdateDictionaries()
        {
            var dict = BuildResourceDictionary(effectiveLang);
            var merged = app.Resources.MergedDictionaries;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                if (merged[i].Contains(ResourceMarkerKey))
                {
                    merged.RemoveAt(i);
                }
            }
            merged.Add(dict);
        }

        if (app.Dispatcher.CheckAccess())
        {
            UpdateDictionaries();
        }
        else
        {
            app.Dispatcher.Invoke(UpdateDictionaries);
        }
    }

    private static ResourceDictionary BuildResourceDictionary(string effectiveLang)
    {
        var dict = new ResourceDictionary
        {
            [ResourceMarkerKey] = effectiveLang
        };

        var table = string.Equals(effectiveLang, AppLanguage.ZhCn, StringComparison.OrdinalIgnoreCase)
            ? ZhCn
            : EnUs;

        foreach (var kv in table)
        {
            dict[kv.Key] = kv.Value;
        }

        return dict;
    }

    private static readonly Dictionary<string, string> ZhCn = new(StringComparer.Ordinal)
    {
        // Header & MainWindow
        ["Str_Header_Topmost"] = "窗口置顶",
        ["Str_Header_TopmostPinned"] = "已置顶（点击取消）",
        ["Str_Header_Settings"] = "配置管理",
        ["Str_Header_AddTask"] = "添加任务",
        ["Str_Header_MinimizeTray"] = "最小化到托盘",
        ["Str_Header_Maximize"] = "最大化",
        ["Str_Header_Restore"] = "还原",
        ["Str_Header_Exit"] = "退出 CoconutReminder",
        ["Str_Header_ApiOffline"] = "API 离线",
        ["Str_Header_ApiOfflineTooltip"] = "端口 {0} 启动失败。右键托盘图标查看解决方法。\n{1}",
        ["Str_Filter_All"] = "全部 ({0})",
        ["Str_Archive_Trigger"] = "⌃ 已归档 ({0})",

        // Task statuses
        ["Str_Status_Running"] = "进行中",
        ["Str_Status_Blocked"] = "等待/阻塞",
        ["Str_Effort_Minimal"] = "极低",
        ["Str_Effort_Low"] = "低",
        ["Str_Effort_Medium"] = "中",
        ["Str_Effort_MediumShort"] = "中",
        ["Str_Effort_High"] = "高",
        ["Str_Effort_XHigh"] = "极高",
        ["Str_Effort_Ultra"] = "超高",
        ["Str_Effort_Persistent"] = "持续",
        ["Str_Status_Queued"] = "排队中",
        ["Str_Status_Done"] = "完成",
        ["Str_Status_DoneVerb"] = "已完成",
        ["Str_Status_Failed"] = "失败",
        ["Str_Status_Cancelled"] = "已取消",
        ["Str_Status_Archived"] = "已归档",

        // Bubble board & hover card
        ["Str_Board_EmptyAll"] = "暂无进行中任务",
        ["Str_Board_EmptyProject"] = "项目 {0} 暂无进行中任务",
        ["Str_Board_AddTaskButton"] = "＋ 添加任务",
        ["Str_Hover_OpenLink"] = "↗ 打开关联链接",
        ["Str_Hover_OpenTagLink"] = "↗ 打开 {0} 链接",
        ["Str_Hover_Suspend"] = "挂起",
        ["Str_Hover_Resume"] = "恢复",
        ["Str_Hover_SuspendedFor"] = "已挂起 {0}",
        ["Str_Hover_Complete"] = "✓ 完成归档",
        ["Str_Hover_Fail"] = "✕ 标记失败",
        ["Str_Hover_MetaTag"] = "标签：{0}",
        ["Str_Hover_MetaSource"] = "来源：{0}",
        ["Str_Hover_ManualFailDetail"] = "手动标记失败",

        // Manual task panel
        ["Str_Manual_Title"] = "添加任务",
        ["Str_Manual_TaskName"] = "任务名称",
        ["Str_Manual_ProjectOptional"] = "项目（可选）",
        ["Str_Manual_ProjectName"] = "项目",
        ["Str_Manual_ProjectTooltip"] = "可输入项目名或本地路径，留空归到 other",
        ["Str_Manual_MoreOptions"] = "更多选项",
        ["Str_Manual_InitialStatus"] = "初始状态",
        ["Str_Manual_StartSuspended"] = "创建时挂起",
        ["Str_Manual_StatusBlocked"] = "等待 / 阻塞",
        ["Str_Manual_Tag"] = "标签",
        ["Str_Manual_NoTag"] = "无标签",
        ["Str_Manual_Detail"] = "详情说明",
        ["Str_Manual_Link"] = "关联链接",
        ["Str_Manual_Cancel"] = "取消",
        ["Str_Manual_AddBubble"] = "添加气泡",
        ["Str_Manual_InvalidUrl"] = "请输入以 http:// 或 https:// 开头的完整链接",

        // Archive drawer
        ["Str_Archive_Header"] = "已归档 ({0})",
        ["Str_Archive_Clear"] = "清空已归档",
        ["Str_Archive_Collapse"] = "⌄ 收起",
        ["Str_Archive_SearchPlaceholder"] = "搜索任务名、项目、来源或说明...",
        ["Str_Archive_ClearPrompt"] = "删除全部 {0} 条归档？",
        ["Str_Archive_Cancel"] = "取消",
        ["Str_Archive_DeleteAll"] = "全部删除",
        ["Str_Archive_ShowMore"] = "显示更多",
        ["Str_Archive_Empty"] = "暂无归档任务",
        ["Str_Archive_NoMatches"] = "没有匹配的归档任务",
        ["Str_Archive_StatusDone"] = "✓ 完成",
        ["Str_Archive_StatusFailed"] = "✕ 失败",
        ["Str_Archive_StatusCancelled"] = "⊘ 已取消",
        ["Str_Archive_OpenLinkTooltip"] = "打开链接：{0}",
        ["Str_Archive_DeleteTooltip"] = "删除该条记录",

        // Settings panel
        ["Str_Settings_Title"] = "配置管理",
        ["Str_Settings_ItemCount"] = "{0} 项",
        ["Str_Settings_OpenConfigDir"] = "打开配置目录",
        ["Str_Settings_OpenConfigDirTooltip"] = "在文件资源管理器中打开本地数据与配置目录",
        ["Str_Settings_Close"] = "关闭",
        ["Str_Settings_TabTags"] = "标签",
        ["Str_Settings_TabProjects"] = "项目",
        ["Str_Settings_LanguageLabel"] = "语言",
        ["Str_Settings_LangAuto"] = "跟随系统",
        ["Str_Settings_LangZh"] = "简体中文",
        ["Str_Settings_LangEn"] = "English",

        // Settings - Tags
        ["Str_Settings_TagList"] = "标签列表",
        ["Str_Settings_MrPreset"] = "填入 MR 模板",
        ["Str_Settings_MrPresetTooltip"] = "填入合并请求标签，保存后生效",
        ["Str_Settings_TagEmpty"] = "暂无自定义标签，可在下方新增",
        ["Str_Settings_TagAddTitle"] = "新增标签",
        ["Str_Settings_TagEditTitle"] = "编辑标签",
        ["Str_Settings_SaveHint"] = "保存后生效",
        ["Str_Settings_MrPresetHint"] = "已填入 MR 模板，保存后生效",
        ["Str_Settings_KeyImmutableHint"] = "标识不可修改",
        ["Str_Settings_TagRemovedHint"] = "原标签已移除，可重新添加",
        ["Str_Settings_TagLabelField"] = "标签名称",
        ["Str_Settings_TagKeyField"] = "标签标识 (kind)",
        ["Str_Settings_TagColorField"] = "标签颜色（任意 #RGB / #RRGGBB）",
        ["Str_Settings_ColorPicker"] = "取色器",
        ["Str_Settings_HighlightRingCheck"] = "用双环和光晕突出显示",
        ["Str_Settings_Preview"] = "预览",
        ["Str_Settings_DoubleRingPill"] = "双环",
        ["Str_Settings_DoubleRingOn"] = "双环已开",
        ["Str_Settings_CapsuleOnly"] = "仅胶囊",
        ["Str_Settings_ResetNew"] = "重置新建",
        ["Str_Settings_AddTagButton"] = "添加标签",
        ["Str_Settings_SaveChangesButton"] = "保存修改",
        ["Str_Settings_DeleteTagTooltip"] = "删除标签 {0}",
        ["Str_Settings_InvalidColorFormat"] = "颜色格式应为 #RGB 或 #RRGGBB（例如 {0}）",
        ["Str_Settings_InvalidHexColor"] = "请输入合法的 #RGB 或 #RRGGBB Hex 颜色（例如 {0}）",

        // Settings - Projects
        ["Str_Settings_RepoList"] = "项目列表",
        ["Str_Settings_RepoEmpty"] = "新项目会自动配色，无需预先添加",
        ["Str_Settings_RepoAddTitle"] = "新增项目",
        ["Str_Settings_RepoEditTitle"] = "编辑项目",
        ["Str_Settings_RepoRemovedHint"] = "原项目已移除，可重新添加",
        ["Str_Settings_RepoKeyField"] = "项目标识",
        ["Str_Settings_RepoDisplayField"] = "显示名称",
        ["Str_Settings_RepoAliasesField"] = "别名 / 路径（逗号或换行分隔，可选）",
        ["Str_Settings_RepoColorField"] = "项目颜色（任意 #RGB / #RRGGBB）",
        ["Str_Settings_RepoPinnedCheck"] = "没有进行中任务时也显示在顶栏",
        ["Str_Settings_RepoPinnedPill"] = "常驻",
        ["Str_Settings_RepoPinnedPreview"] = "常驻筛选",
        ["Str_Settings_RepoDynamicPreview"] = "有任务显示",
        ["Str_Settings_RepoAliasCount"] = "{0} · {1} 别名",
        ["Str_Settings_AddRepoButton"] = "添加项目",
        ["Str_Settings_DeleteRepoTooltip"] = "删除项目配置 {0}",

        // Tray & Notifications
        ["Str_Tray_ApiNotStartedTitle"] = "CoconutReminder · API 未启动 (:{0})",
        ["Str_Tray_ToggleWindow"] = "显示 / 隐藏窗口",
        ["Str_Tray_Settings"] = "配置管理（标签与项目）...",
        ["Str_Tray_Topmost"] = "窗口置顶",
        ["Str_Tray_EdgeAutoHide"] = "贴顶自动隐藏",
        ["Str_Tray_AutoStart"] = "开机自启动（仅托盘）",
        ["Str_Tray_AutoStartDefaultOnly"] = "开机自启动（仅默认数据目录可用）",
        ["Str_Tray_Language"] = "语言 / Language",
        ["Str_Tray_CopyApiUrl"] = "复制 API 地址 (:{0})",
        ["Str_Tray_ApiHelpItem"] = "本地 API 未启动，查看解决方法…",
        ["Str_Tray_ApiHelpDialogTitle"] = "CoconutReminder · 本地 API 未启动",
        ["Str_Tray_OpenDataDir"] = "打开配置目录",
        ["Str_Tray_Exit"] = "退出",
        ["Str_Tray_TooltipActive"] = "{0} · {1} 进行中",
        ["Str_Tray_TooltipIdle"] = "{0} · 空闲",

        ["Str_App_AutoStartReadErrorTitle"] = "无法读取或更新开机自启动设置",
        ["Str_App_AutoStartUnchangedTitle"] = "开机自启动设置未更改",
        ["Str_App_AutoStartUnchangedBody"] = "请检查程序文件名和同名启动项。",
        ["Str_App_AutoStartWriteErrorTitle"] = "无法更改开机自启动设置",
        ["Str_App_ApiNotStartedBalloonTitle"] = "本地 API 未启动 (:{0})",
        ["Str_App_ApiNotStartedBalloonBody"] = "仍可手动添加任务。右键托盘图标查看解决方法。",
        ["Str_App_ApiHelpBody"] = "本地 API 无法在端口 {0} 启动，仍可手动添加任务。\n\n{1}\n\n如果端口被占用，请从托盘退出后，用 PowerShell 指定空闲端口重新启动。\n& {2}{3} --port {4}\n\n请同步修改推送脚本使用的端口。按 Ctrl+C 可复制此消息。",
        ["Str_App_CopiedApiUrl"] = "已复制 API 地址：{0}",
        ["Str_App_TaskDoneTitle"] = "CoconutReminder · 任务完成 ({0})",
        ["Str_App_TaskFailedTitle"] = "CoconutReminder · 任务失败 ({0})",
        ["Str_App_TaskFailedFallback"] = "任务已标记失败并归档",

        // Store & Validation messages
        ["Str_Task_Unnamed"] = "未命名任务",
        ["Str_Watchdog_RestartExited"] = "系统重启或原进程已退出 (PID {0})",
        ["Str_Watchdog_ProcessExited"] = "外部进程已退出 (PID {0})",
        ["Str_Watchdog_RestartPidReused"] = "系统重启或原进程已退出 (PID {0} 已被新进程复用)",
        ["Str_Watchdog_ProcessPidReused"] = "外部进程已退出 (PID {0} 已被新进程复用)",
        ["Str_Watchdog_HeartbeatTimeout"] = "心跳超时 (超过 {0}s 无更新)",

        ["Str_Error_TagKeyEmpty"] = "标签标识 key 不能为空",
        ["Str_Error_TagKeyReserved"] = "key 不能使用保留字 general / normal / default",
        ["Str_Error_KeyTooLong"] = "key 长度不能超过 {0} 个字符",
        ["Str_Error_TagKeyInvalidChars"] = "key 不能包含空白或 URL 特殊字符（/ \\ ? # & %）",
        ["Str_Error_RepoKeyEmpty"] = "项目标识 key 不能为空",
        ["Str_Error_RepoKeyReserved"] = "key 不能使用保留字 all",
        ["Str_Error_RepoKeyInvalidChars"] = "key 不能包含空白或特殊字符（/ \\ ? # & %）",
        ["Str_Error_InvalidHexValue"] = "颜色必须是合法的 #RGB 或 #RRGGBB Hex 值",

        // Preset color names
        ["Str_Color_SlateMist"] = "雾灰蓝",
        ["Str_Color_SageMatcha"] = "鼠尾草抹茶",
        ["Str_Color_DustyMauve"] = "干枯藕粉紫",
        ["Str_Color_CaramelApricot"] = "焦糖奶茶杏",
        ["Str_Color_WarmTerracotta"] = "暖陶红",
        ["Str_Color_WarmGinger"] = "暖姜黄",
        ["Str_Color_MorandiTeal"] = "莫兰迪青灰",
        ["Str_Color_OatTaupe"] = "燕麦暖灰",
        ["Str_Color_TerracottaRose"] = "陶土玫瑰",
        ["Str_Color_WarmWheatGold"] = "暖姜麦金",
        ["Str_Color_SageGreen"] = "鼠尾草绿",
        ["Str_Color_DustyRose"] = "干枯藕粉",
        ["Str_Color_CaramelMilkTea"] = "焦糖奶茶",
        ["Str_Color_BrickRed"] = "赤陶砖红",
        ["Str_Color_WarmBrownGray"] = "暖棕灰"
    };

    private static readonly Dictionary<string, string> EnUs = new(StringComparer.Ordinal)
    {
        // Header & MainWindow
        ["Str_Header_Topmost"] = "Always on Top",
        ["Str_Header_TopmostPinned"] = "Pinned on Top (Click to Unpin)",
        ["Str_Header_Settings"] = "Settings",
        ["Str_Header_AddTask"] = "Add Task",
        ["Str_Header_MinimizeTray"] = "Minimize to Tray",
        ["Str_Header_Maximize"] = "Maximize",
        ["Str_Header_Restore"] = "Restore",
        ["Str_Header_Exit"] = "Exit CoconutReminder",
        ["Str_Header_ApiOffline"] = "API Offline",
        ["Str_Header_ApiOfflineTooltip"] = "Failed to listen on port {0}. Right-click the tray icon for troubleshooting.\n{1}",
        ["Str_Filter_All"] = "All ({0})",
        ["Str_Archive_Trigger"] = "⌃ Archived ({0})",

        // Task statuses
        ["Str_Status_Running"] = "Running",
        ["Str_Status_Blocked"] = "Blocked",
        ["Str_Effort_Minimal"] = "Minimal",
        ["Str_Effort_Low"] = "Low",
        ["Str_Effort_Medium"] = "Medium",
        ["Str_Effort_MediumShort"] = "Med",
        ["Str_Effort_High"] = "High",
        ["Str_Effort_XHigh"] = "xHigh",
        ["Str_Effort_Ultra"] = "Ultra",
        ["Str_Effort_Persistent"] = "Persistent",
        ["Str_Status_Queued"] = "Queued",
        ["Str_Status_Done"] = "Done",
        ["Str_Status_DoneVerb"] = "Done",
        ["Str_Status_Failed"] = "Failed",
        ["Str_Status_Cancelled"] = "Cancelled",
        ["Str_Status_Archived"] = "Archived",

        // Bubble board & hover card
        ["Str_Board_EmptyAll"] = "No active tasks",
        ["Str_Board_EmptyProject"] = "No active tasks in {0}",
        ["Str_Board_AddTaskButton"] = "+ Add Task",
        ["Str_Hover_OpenLink"] = "↗ Open Link",
        ["Str_Hover_OpenTagLink"] = "↗ Open {0} Link",
        ["Str_Hover_Suspend"] = "Suspend",
        ["Str_Hover_Resume"] = "Resume",
        ["Str_Hover_SuspendedFor"] = "Suspended {0}",
        ["Str_Hover_Complete"] = "✓ Complete",
        ["Str_Hover_Fail"] = "✕ Mark Failed",
        ["Str_Hover_MetaTag"] = "Tag: {0}",
        ["Str_Hover_MetaSource"] = "Source: {0}",
        ["Str_Hover_ManualFailDetail"] = "Marked failed manually",

        // Manual task panel
        ["Str_Manual_Title"] = "Add Task",
        ["Str_Manual_TaskName"] = "Task Name",
        ["Str_Manual_ProjectOptional"] = "Project (optional)",
        ["Str_Manual_ProjectName"] = "Project",
        ["Str_Manual_ProjectTooltip"] = "Enter a project name or local path (defaults to \"other\")",
        ["Str_Manual_MoreOptions"] = "More Options",
        ["Str_Manual_InitialStatus"] = "Initial Status",
        ["Str_Manual_StartSuspended"] = "Start suspended",
        ["Str_Manual_StatusBlocked"] = "Waiting / Blocked",
        ["Str_Manual_Tag"] = "Tag",
        ["Str_Manual_NoTag"] = "No Tag",
        ["Str_Manual_Detail"] = "Details",
        ["Str_Manual_Link"] = "Link URL",
        ["Str_Manual_Cancel"] = "Cancel",
        ["Str_Manual_AddBubble"] = "Add Bubble",
        ["Str_Manual_InvalidUrl"] = "Enter a full URL starting with http:// or https://",

        // Archive drawer
        ["Str_Archive_Header"] = "Archived ({0})",
        ["Str_Archive_Clear"] = "Clear All",
        ["Str_Archive_Collapse"] = "⌄ Hide",
        ["Str_Archive_SearchPlaceholder"] = "Search name, project, source, or detail...",
        ["Str_Archive_ClearPrompt"] = "Delete all {0} archived items?",
        ["Str_Archive_Cancel"] = "Cancel",
        ["Str_Archive_DeleteAll"] = "Delete All",
        ["Str_Archive_ShowMore"] = "Show More",
        ["Str_Archive_Empty"] = "No archived tasks",
        ["Str_Archive_NoMatches"] = "No matching archived tasks",
        ["Str_Archive_StatusDone"] = "✓ Done",
        ["Str_Archive_StatusFailed"] = "✕ Failed",
        ["Str_Archive_StatusCancelled"] = "⊘ Cancelled",
        ["Str_Archive_OpenLinkTooltip"] = "Open link: {0}",
        ["Str_Archive_DeleteTooltip"] = "Delete this item",

        // Settings panel
        ["Str_Settings_Title"] = "Settings",
        ["Str_Settings_ItemCount"] = "{0} items",
        ["Str_Settings_OpenConfigDir"] = "Config Folder",
        ["Str_Settings_OpenConfigDirTooltip"] = "Open local data and configuration folder in File Explorer",
        ["Str_Settings_Close"] = "Close",
        ["Str_Settings_TabTags"] = "Tags",
        ["Str_Settings_TabProjects"] = "Projects",
        ["Str_Settings_LanguageLabel"] = "Language",
        ["Str_Settings_LangAuto"] = "System",
        ["Str_Settings_LangZh"] = "简体中文",
        ["Str_Settings_LangEn"] = "English",

        // Settings - Tags
        ["Str_Settings_TagList"] = "Tags",
        ["Str_Settings_MrPreset"] = "Use MR Preset",
        ["Str_Settings_MrPresetTooltip"] = "Fill merge request tag preset; save to apply",
        ["Str_Settings_TagEmpty"] = "No custom tags yet. Add one below.",
        ["Str_Settings_TagAddTitle"] = "New Tag",
        ["Str_Settings_TagEditTitle"] = "Edit Tag",
        ["Str_Settings_SaveHint"] = "Save to apply",
        ["Str_Settings_MrPresetHint"] = "MR preset filled; save to apply",
        ["Str_Settings_KeyImmutableHint"] = "Key cannot be changed",
        ["Str_Settings_TagRemovedHint"] = "Original tag removed; save to re-add",
        ["Str_Settings_TagLabelField"] = "Label",
        ["Str_Settings_TagKeyField"] = "Key (kind)",
        ["Str_Settings_TagColorField"] = "Color (#RGB or #RRGGBB)",
        ["Str_Settings_ColorPicker"] = "Picker",
        ["Str_Settings_HighlightRingCheck"] = "Highlight with double ring & glow",
        ["Str_Settings_Preview"] = "Preview",
        ["Str_Settings_DoubleRingPill"] = "Ring",
        ["Str_Settings_DoubleRingOn"] = "Ring On",
        ["Str_Settings_CapsuleOnly"] = "Badge Only",
        ["Str_Settings_ResetNew"] = "Reset",
        ["Str_Settings_AddTagButton"] = "Add Tag",
        ["Str_Settings_SaveChangesButton"] = "Save",
        ["Str_Settings_DeleteTagTooltip"] = "Delete tag {0}",
        ["Str_Settings_InvalidColorFormat"] = "Color must be #RGB or #RRGGBB (e.g. {0})",
        ["Str_Settings_InvalidHexColor"] = "Enter a valid #RGB or #RRGGBB hex color (e.g. {0})",

        // Settings - Projects
        ["Str_Settings_RepoList"] = "Projects",
        ["Str_Settings_RepoEmpty"] = "New projects get automatic colors; no setup required.",
        ["Str_Settings_RepoAddTitle"] = "New Project",
        ["Str_Settings_RepoEditTitle"] = "Edit Project",
        ["Str_Settings_RepoRemovedHint"] = "Original project removed; save to re-add",
        ["Str_Settings_RepoKeyField"] = "Project Key",
        ["Str_Settings_RepoDisplayField"] = "Display Name",
        ["Str_Settings_RepoAliasesField"] = "Aliases / Paths (comma or newline separated)",
        ["Str_Settings_RepoColorField"] = "Color (#RGB or #RRGGBB)",
        ["Str_Settings_RepoPinnedCheck"] = "Always show in top filter bar",
        ["Str_Settings_RepoPinnedPill"] = "Pinned",
        ["Str_Settings_RepoPinnedPreview"] = "Pinned",
        ["Str_Settings_RepoDynamicPreview"] = "On Demand",
        ["Str_Settings_RepoAliasCount"] = "{0} · {1} aliases",
        ["Str_Settings_AddRepoButton"] = "Add Project",
        ["Str_Settings_DeleteRepoTooltip"] = "Delete project {0}",

        // Tray & Notifications
        ["Str_Tray_ApiNotStartedTitle"] = "CoconutReminder · API Offline (:{0})",
        ["Str_Tray_ToggleWindow"] = "Show / Hide Window",
        ["Str_Tray_Settings"] = "Settings (Tags & Projects)...",
        ["Str_Tray_Topmost"] = "Always on Top",
        ["Str_Tray_EdgeAutoHide"] = "Auto-hide at top edge",
        ["Str_Tray_AutoStart"] = "Start on Login (Tray Only)",
        ["Str_Tray_AutoStartDefaultOnly"] = "Start on Login (Default Data Dir Only)",
        ["Str_Tray_Language"] = "Language / 语言",
        ["Str_Tray_CopyApiUrl"] = "Copy API URL (:{0})",
        ["Str_Tray_ApiHelpItem"] = "Local API Offline, View Fix...",
        ["Str_Tray_ApiHelpDialogTitle"] = "CoconutReminder · Local API Offline",
        ["Str_Tray_OpenDataDir"] = "Open Config Folder",
        ["Str_Tray_Exit"] = "Exit",
        ["Str_Tray_TooltipActive"] = "{0} · {1} active",
        ["Str_Tray_TooltipIdle"] = "{0} · Idle",

        ["Str_App_AutoStartReadErrorTitle"] = "Failed to Read or Update Auto-Start",
        ["Str_App_AutoStartUnchangedTitle"] = "Auto-Start Setting Unchanged",
        ["Str_App_AutoStartUnchangedBody"] = "Check the executable name and existing Run registry entry.",
        ["Str_App_AutoStartWriteErrorTitle"] = "Failed to Change Auto-Start",
        ["Str_App_ApiNotStartedBalloonTitle"] = "Local API Offline (:{0})",
        ["Str_App_ApiNotStartedBalloonBody"] = "You can still add tasks manually. Right-click the tray icon for help.",
        ["Str_App_ApiHelpBody"] = "Local API failed to start on port {0}. You can still add tasks manually.\n\n{1}\n\nIf the port is in use, exit from the tray and restart on a free port in PowerShell:\n& {2}{3} --port {4}\n\nUpdate your scripts to use the same port. Press Ctrl+C to copy this message.",
        ["Str_App_CopiedApiUrl"] = "Copied API URL: {0}",
        ["Str_App_TaskDoneTitle"] = "CoconutReminder · Task Done ({0})",
        ["Str_App_TaskFailedTitle"] = "CoconutReminder · Task Failed ({0})",
        ["Str_App_TaskFailedFallback"] = "Task marked failed and archived",

        // Store & Validation messages
        ["Str_Task_Unnamed"] = "Untitled Task",
        ["Str_Watchdog_RestartExited"] = "System restarted or process exited (PID {0})",
        ["Str_Watchdog_ProcessExited"] = "External process exited (PID {0})",
        ["Str_Watchdog_RestartPidReused"] = "System restarted or process exited (PID {0} reused)",
        ["Str_Watchdog_ProcessPidReused"] = "External process exited (PID {0} reused)",
        ["Str_Watchdog_HeartbeatTimeout"] = "Heartbeat timed out (no update for > {0}s)",

        ["Str_Error_TagKeyEmpty"] = "Tag key cannot be empty",
        ["Str_Error_TagKeyReserved"] = "Tag key cannot use reserved words: general / normal / default",
        ["Str_Error_KeyTooLong"] = "Key cannot exceed {0} characters",
        ["Str_Error_TagKeyInvalidChars"] = "Key cannot contain whitespace or URL special characters (/ \\ ? # & %)",
        ["Str_Error_RepoKeyEmpty"] = "Project key cannot be empty",
        ["Str_Error_RepoKeyReserved"] = "Project key cannot use reserved word: all",
        ["Str_Error_RepoKeyInvalidChars"] = "Key cannot contain whitespace or special characters (/ \\ ? # & %)",
        ["Str_Error_InvalidHexValue"] = "Color must be a valid #RGB or #RRGGBB hex value",

        // Preset color names
        ["Str_Color_SlateMist"] = "Slate Mist",
        ["Str_Color_SageMatcha"] = "Sage Matcha",
        ["Str_Color_DustyMauve"] = "Dusty Mauve",
        ["Str_Color_CaramelApricot"] = "Caramel Apricot",
        ["Str_Color_WarmTerracotta"] = "Warm Terracotta",
        ["Str_Color_WarmGinger"] = "Warm Ginger",
        ["Str_Color_MorandiTeal"] = "Morandi Teal",
        ["Str_Color_OatTaupe"] = "Oat Taupe",
        ["Str_Color_TerracottaRose"] = "Terracotta Rose",
        ["Str_Color_WarmWheatGold"] = "Warm Wheat Gold",
        ["Str_Color_SageGreen"] = "Sage Green",
        ["Str_Color_DustyRose"] = "Dusty Rose",
        ["Str_Color_CaramelMilkTea"] = "Caramel Milk Tea",
        ["Str_Color_BrickRed"] = "Brick Red",
        ["Str_Color_WarmBrownGray"] = "Warm Brown Gray"
    };
}
