using System.Diagnostics;
using System.IO;
using System.Security;
using System.Windows;
using CoconutReminder.Models;
using CoconutReminder.Services;
using WpfApplication = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;

namespace CoconutReminder;

public partial class App : WpfApplication
{
    private SingleInstanceManager? _singleInstance;
    private PersistenceService? _persistence;
    private TaskStore? _store;
    private ProcessWatchdog? _watchdog;
    private LocalApiServer? _apiServer;
    private AutoStartManager? _autoStart;
    private bool _autoStartEnabled;
    private TrayIconManager? _tray;
    private MainWindow? _mainWindow;
    private WindowStateData _windowState = new();
    private bool _isShuttingDown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ParseCliArgs(e.Args, out var cliDataDir, out var cliPort, out var startInTray);

        var dataPaths = new DataPaths(cliDataDir);

        // Single-instance guard scoped to data directory
        _singleInstance = new SingleInstanceManager(dataPaths.DataDirectory);
        if (!_singleInstance.IsPrimaryInstance)
        {
            if (!startInTray) _singleInstance.SignalPrimaryInstance();
            _singleInstance.Dispose();
            Shutdown(0);
            return;
        }

        dataPaths.EnsureDirectoryExists();
        dataPaths.MigrateFromLegacyIfNeeded();
        _persistence = new PersistenceService(dataPaths);
        _windowState = _persistence.LoadWindowState();

        var repoStore = new RepoStore(_persistence);
        repoStore.LoadFromDisk();

        _store = new TaskStore(_persistence, repoStore: repoStore,
            progressSaveInterval: TimeSpan.FromMilliseconds(300));
        _store.LoadFromDisk(validatePids: true);

        var tagStore = new TagStore(_persistence);
        tagStore.LoadFromDisk();

        int port = DataPaths.ResolvePort(cliPort);
        _apiServer = new LocalApiServer(_store, port, tagStore, repoStore);
        try
        {
            await _apiServer.StartAsync();
        }
        catch when (_apiServer.LastError is not null)
        {
            // The board still works offline. Surface the failure and recovery steps in the tray.
        }

        int boundPort = _apiServer.BoundPort > 0 ? _apiServer.BoundPort : port;

        _watchdog = new ProcessWatchdog(_store, TimeSpan.FromSeconds(10));
        _watchdog.Start();

        // A login launch needs no hidden WPF window. Loaded will read the current task snapshot
        // when the user first opens the board, and a tray-only exit leaves its bounds untouched.
        MainWindow GetOrCreateWindow()
        {
            if (_mainWindow is null)
            {
                _mainWindow = new MainWindow(_store, tagStore, repoStore, _persistence, _windowState,
                    boundPort, _apiServer.IsRunning, _apiServer.LastError);
                _mainWindow.TopmostChangedByUi += RefreshTrayState;
                _mainWindow.ExitRequested += () => _ = ShutdownGracefullyAsync();
                MainWindow = _mainWindow;
            }
            return _mainWindow;
        }

        string? apiHelp = _apiServer.IsRunning ? null : BuildApiHelp(dataPaths, port, _apiServer.LastError);
        _tray = new TrayIconManager(boundPort, dataPaths.IsDefaultDirectory, apiHelp);
        int? autoStartPort = cliPort ?? (port == DataPaths.DefaultPort ? null : port);
        if (dataPaths.IsDefaultDirectory)
        {
            _autoStart = new AutoStartManager();
            try
            {
                _autoStartEnabled = _autoStart.EnsureFirstRunAutoStartForReleaseExe(
                    _windowState, _persistence, port: autoStartPort);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                _tray.ShowBalloon("无法读取或更新开机自启动设置", ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
            }
        }

        WireTrayAndEvents(dataPaths, autoStartPort, GetOrCreateWindow);

        _singleInstance.StartListening(() =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!_isShuttingDown) GetOrCreateWindow().RestoreAndActivate();
            });
        });

        _store.TaskCompleted += OnTaskCompletedForTray;
        _store.TaskAdded += _ => Dispatcher.BeginInvoke(RefreshTrayState);
        _store.TaskRemoved += _ => Dispatcher.BeginInvoke(RefreshTrayState);
        _store.TaskCompleted += _ => Dispatcher.BeginInvoke(RefreshTrayState);

        if (!startInTray) GetOrCreateWindow().Show();
        RefreshTrayState();
        if (apiHelp is not null)
        {
            _tray.ShowBalloon($"本地 API 未启动 (:{port})", "仍可手动添加任务。右键托盘图标查看解决方法。",
                System.Windows.Forms.ToolTipIcon.Warning);
        }
    }

    private static string BuildApiHelp(DataPaths dataPaths, int port, string? error)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        string exe = Environment.ProcessPath ?? "CoconutReminder.exe";
        string dataArg = dataPaths.IsDefaultDirectory ? "" : $" --data-dir {Quote(dataPaths.DataDirectory)}";
        int alternatePort = port == 17891 ? 17892 : 17891;
        return $"本地 API 无法在端口 {port} 启动，仍可手动添加任务。\n\n{error}\n\n" +
               $"如果端口被占用，请从托盘退出后，用 PowerShell 指定空闲端口重新启动。\n" +
               $"& {Quote(exe)}{dataArg} --port {alternatePort}\n\n" +
               "请同步修改推送脚本使用的端口。按 Ctrl+C 可复制此消息。";
    }

    private static void ParseCliArgs(string[] args, out string? dataDir, out int? port, out bool startInTray)
    {
        dataDir = null;
        port = null;
        startInTray = false;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals(AutoStartManager.AutoStartArg, StringComparison.OrdinalIgnoreCase))
            {
                startInTray = true;
            }
            else if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                dataDir = args[++i];
            }
            else if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                dataDir = arg["--data-dir=".Length..];
            }
            else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (int.TryParse(args[++i], out var p) && p is >= 0 and <= 65535)
                {
                    port = p;
                }
            }
            else if (arg.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(arg["--port=".Length..], out var p) && p is >= 0 and <= 65535)
                {
                    port = p;
                }
            }
        }
    }

    private void WireTrayAndEvents(DataPaths dataPaths, int? autoStartPort, Func<MainWindow> getOrCreateWindow)
    {
        if (_tray is null || _persistence is null)
        {
            return;
        }

        _tray.ToggleWindowRequested += () => Dispatcher.BeginInvoke(() =>
        {
            getOrCreateWindow().ToggleFromTray();
        });

        _tray.ShowWindowRequested += () => Dispatcher.BeginInvoke(() =>
        {
            getOrCreateWindow().RestoreAndActivate();
        });

        _tray.OpenSettingsRequested += () => Dispatcher.BeginInvoke(() =>
        {
            var window = getOrCreateWindow();
            window.RestoreAndActivate();
            window.OpenSettingsModal();
        });

        _tray.TopmostToggled += enabled => Dispatcher.BeginInvoke(() =>
        {
            if (_mainWindow is null)
            {
                _windowState.Topmost = enabled;
                _persistence.SaveWindowState(_windowState);
            }
            else
            {
                _mainWindow.SetTopmost(enabled);
            }
            RefreshTrayState();
        });

        _tray.AutoStartToggled += enabled => Dispatcher.BeginInvoke(() =>
        {
            if (_autoStart is null) return;
            try
            {
                _autoStartEnabled = _autoStart.SetEnabled(enabled, _windowState, _persistence, port: autoStartPort);
                if (_autoStartEnabled != enabled)
                {
                    _tray.ShowBalloon("开机自启动设置未更改", "请检查程序文件名和同名启动项。",
                        System.Windows.Forms.ToolTipIcon.Warning);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                _tray.ShowBalloon("无法更改开机自启动设置", ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
            }
            RefreshTrayState();
        });

        _tray.CopyApiUrlRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_apiServer?.IsRunning != true) return;
            try
            {
                WpfClipboard.SetText(_apiServer.BaseUrl);
                _tray.ShowBalloon("CoconutReminder", $"已复制 API 地址：{_apiServer.BaseUrl}");
            }
            catch
            {
                // ignore clipboard lock
            }
        });

        _tray.OpenDataDirRequested += () =>
        {
            try
            {
                dataPaths.EnsureDirectoryExists();
                Process.Start(new ProcessStartInfo("explorer.exe", dataPaths.DataDirectory)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // ignore
            }
        };

        _tray.ExitRequested += () => Dispatcher.BeginInvoke(() => _ = ShutdownGracefullyAsync());

    }

    private void OnTaskCompletedForTray(TaskTransitionEventArgs args)
    {
        if (_tray is null || !args.WasActive)
        {
            return;
        }

        if (args.Task.Status == BubbleTaskStatus.Done)
        {
            Dispatcher.BeginInvoke(() =>
            {
                _tray.ShowBalloon(
                    $"CoconutReminder · 任务完成 ({args.Task.Repo})",
                    $"{args.Task.Name} ({TaskItem.FormatDuration(args.Task.GetDuration())})",
                    System.Windows.Forms.ToolTipIcon.Info);
            });
        }
        else if (args.Task.Status == BubbleTaskStatus.Failed)
        {
            var reason = string.IsNullOrWhiteSpace(args.Task.Detail) ? "任务已标记失败并归档" : args.Task.Detail;
            Dispatcher.BeginInvoke(() =>
            {
                _tray.ShowBalloon(
                    $"CoconutReminder · 任务失败 ({args.Task.Repo})",
                    $"{args.Task.Name}：{reason}",
                    System.Windows.Forms.ToolTipIcon.Warning);
            });
        }
    }

    private void RefreshTrayState()
    {
        if (_tray is null || _store is null)
        {
            return;
        }

        var (activeCount, _) = _store.GetCounts();
        _tray.UpdateMenuState(_mainWindow?.Topmost ?? _windowState.Topmost, _autoStartEnabled, activeCount);
    }

    private async Task ShutdownGracefullyAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;

        try
        {
            _mainWindow?.PersistAllStateBeforeExit();
        }
        catch { }

        try { _watchdog?.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }

        if (_apiServer is not null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _apiServer.StopAsync(cts.Token);
            }
            catch { }
        }

        FlushTaskProgress();
        try { _singleInstance?.Dispose(); } catch { }

        _mainWindow?.AllowRealCloseAndClose();
        Shutdown(0);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        try
        {
            _mainWindow?.PersistAllStateBeforeExit();
        }
        catch { }

        FlushTaskProgress();
        base.OnSessionEnding(e);
    }

    private void FlushTaskProgress()
    {
        try { _store?.FlushPendingSaves(); }
        catch (Exception ex) { Trace.TraceWarning("Could not save pending progress: {0}", ex.Message); }
    }
}
