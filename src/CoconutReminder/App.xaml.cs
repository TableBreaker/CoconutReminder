using System.Diagnostics;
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
    private RepoStore? _repoStore;
    private TaskStore? _store;
    private TagStore? _tagStore;
    private ProcessWatchdog? _watchdog;
    private LocalApiServer? _apiServer;
    private AutoStartManager? _autoStart;
    private TrayIconManager? _tray;
    private MainWindow? _mainWindow;
    private WindowStateData _windowState = new();
    private bool _isShuttingDown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ParseCliArgs(e.Args, out var cliDataDir, out var cliPort);

        var dataPaths = new DataPaths(cliDataDir);
        dataPaths.MigrateFromLegacyIfNeeded();
        dataPaths.EnsureDirectoryExists();

        // Single-instance guard scoped to data directory
        _singleInstance = new SingleInstanceManager(dataPaths.DataDirectory);
        if (!_singleInstance.IsPrimaryInstance)
        {
            _singleInstance.SignalPrimaryInstance();
            _singleInstance.Dispose();
            Shutdown(0);
            return;
        }

        _persistence = new PersistenceService(dataPaths);
        _windowState = _persistence.LoadWindowState();

        _autoStart = new AutoStartManager();
        if (dataPaths.IsDefaultDirectory)
        {
            _autoStart.EnsureFirstRunAutoStartForReleaseExe(_windowState, _persistence);
        }

        _repoStore = new RepoStore(_persistence);
        _repoStore.LoadFromDisk();

        _store = new TaskStore(_persistence, repoStore: _repoStore);
        _store.LoadFromDisk(validatePids: true);

        _tagStore = new TagStore(_persistence);
        _tagStore.LoadFromDisk();

        int port = DataPaths.ResolvePort(cliPort);
        _apiServer = new LocalApiServer(_store, port, _tagStore, _repoStore);
        bool apiOnline = false;
        try
        {
            await _apiServer.StartAsync();
            apiOnline = _apiServer.IsRunning;
        }
        catch
        {
            apiOnline = false;
        }

        int boundPort = _apiServer.BoundPort > 0 ? _apiServer.BoundPort : port;

        _watchdog = new ProcessWatchdog(_store, TimeSpan.FromSeconds(10));
        _watchdog.Start();

        _tray = new TrayIconManager(boundPort);
        _mainWindow = new MainWindow(
            _store,
            _tagStore,
            _repoStore,
            _persistence,
            _windowState,
            boundPort,
            apiOnline,
            _apiServer.LastError);

        WireTrayAndEvents(dataPaths, boundPort);

        _singleInstance.StartListening(() =>
        {
            Dispatcher.BeginInvoke(() => _mainWindow?.RestoreAndActivate());
        });

        _store.TaskCompleted += OnTaskCompletedForTray;
        _store.TasksChanged += () => Dispatcher.BeginInvoke(RefreshTrayState);

        MainWindow = _mainWindow;
        _mainWindow.Show();
        RefreshTrayState();
    }

    private static void ParseCliArgs(string[] args, out string? dataDir, out int? port)
    {
        dataDir = null;
        port = null;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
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

    private void WireTrayAndEvents(DataPaths dataPaths, int boundPort)
    {
        if (_tray is null || _mainWindow is null || _persistence is null || _autoStart is null)
        {
            return;
        }

        _tray.ToggleWindowRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _mainWindow.ToggleFromTray();
        });

        _tray.ShowWindowRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _mainWindow.RestoreAndActivate();
        });

        _tray.OpenSettingsRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _mainWindow.RestoreAndActivate();
            _mainWindow.OpenSettingsModal();
        });

        _tray.TopmostToggled += enabled => Dispatcher.BeginInvoke(() =>
        {
            _mainWindow.SetTopmost(enabled);
            RefreshTrayState();
        });

        _tray.AutoStartToggled += enabled => Dispatcher.BeginInvoke(() =>
        {
            _autoStart.SetEnabled(enabled, _windowState, _persistence);
            RefreshTrayState();
        });

        _tray.CopyApiUrlRequested += () => Dispatcher.BeginInvoke(() =>
        {
            try
            {
                WpfClipboard.SetText($"http://127.0.0.1:{boundPort}");
                _tray.ShowBalloon("CoconutReminder", $"已复制 API 地址：http://127.0.0.1:{boundPort}");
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

        _mainWindow.TopmostChangedByUi += () => RefreshTrayState();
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
        if (_tray is null || _store is null || _autoStart is null || _mainWindow is null)
        {
            return;
        }

        var (activeCount, _) = _store.GetCounts();
        int port = _apiServer?.BoundPort is > 0 ? _apiServer.BoundPort : DataPaths.ResolvePort();
        _tray.UpdateMenuState(_mainWindow.Topmost, _autoStart.IsEnabled(), activeCount, port);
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

        base.OnSessionEnding(e);
    }
}
