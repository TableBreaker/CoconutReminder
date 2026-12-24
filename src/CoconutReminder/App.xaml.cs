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
    private readonly AgentSessions _agents = new();
    private readonly CancellationTokenSource _agentStop = new();
    private Task? _agentWatch;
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
        L.Apply(_windowState.Language);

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
                _mainWindow.SetAgentTasks(_agents.Active);
                _mainWindow.TopmostChangedByUi += RefreshTrayState;
                _mainWindow.LanguageSelected += ChangeLanguage;
                _mainWindow.ExitRequested += () => _ = ShutdownGracefullyAsync();
                MainWindow = _mainWindow;
            }
            return _mainWindow;
        }

        Func<string>? apiHelpProvider = _apiServer.IsRunning
            ? null
            : () => BuildApiHelp(dataPaths, port, _apiServer.LastError);
        _tray = new TrayIconManager(boundPort, dataPaths.IsDefaultDirectory, apiHelpProvider);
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
                _tray.ShowBalloon(L.Get("Str_App_AutoStartReadErrorTitle"), ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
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
        L.LanguageChanged += OnLanguageChanged;

        _agentWatch = WatchAgentsAsync(new OrcaPluginSource(), repoStore, _agentStop.Token);
        if (!startInTray) GetOrCreateWindow().Show();
        RefreshTrayState();
        if (apiHelpProvider is not null)
        {
            _tray.ShowBalloon(
                L.Format("Str_App_ApiNotStartedBalloonTitle", port),
                L.Get("Str_App_ApiNotStartedBalloonBody"),
                System.Windows.Forms.ToolTipIcon.Warning);
        }
    }

    private async Task WatchAgentsAsync(IAgentSource source, RepoStore repos, CancellationToken token)
    {
        try
        {
            await foreach (var batch in source.WatchAsync(token))
            {
                if (token.IsCancellationRequested) break;
                if (!_agents.Apply(batch, repos.GetRepos())) continue;
                _mainWindow?.SetAgentTasks(_agents.Active);
                RefreshTrayState();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void ChangeLanguage(string preference)
    {
        var normalized = AppLanguage.NormalizePreference(preference);
        _windowState.Language = normalized;
        _persistence?.SaveWindowState(_windowState);
        L.Apply(normalized);
    }

    private void OnLanguageChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isShuttingDown) return;
            _tray?.ApplyLanguage();
            RefreshTrayState();
        });
    }

    private static string BuildApiHelp(DataPaths dataPaths, int port, string? error)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        string exe = Environment.ProcessPath ?? "CoconutReminder.exe";
        string dataArg = dataPaths.IsDefaultDirectory ? "" : $" --data-dir {Quote(dataPaths.DataDirectory)}";
        int alternatePort = port == 17891 ? 17892 : 17891;
        return L.Format("Str_App_ApiHelpBody", port, error ?? string.Empty, Quote(exe), dataArg, alternatePort);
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

        _tray.EdgeAutoHideToggled += enabled => Dispatcher.BeginInvoke(() =>
        {
            if (_mainWindow is null)
            {
                _windowState.EdgeAutoHide = enabled;
                if (!enabled) _windowState.EdgeDocked = false;
                _persistence.SaveWindowState(_windowState);
            }
            else
            {
                _mainWindow.SetEdgeAutoHide(enabled);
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
                    _tray.ShowBalloon(
                        L.Get("Str_App_AutoStartUnchangedTitle"),
                        L.Get("Str_App_AutoStartUnchangedBody"),
                        System.Windows.Forms.ToolTipIcon.Warning);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                _tray.ShowBalloon(L.Get("Str_App_AutoStartWriteErrorTitle"), ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
            }
            RefreshTrayState();
        });

        _tray.LanguageSelected += lang => Dispatcher.BeginInvoke(() => ChangeLanguage(lang));

        _tray.CopyApiUrlRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_apiServer?.IsRunning != true) return;
            try
            {
                WpfClipboard.SetText(_apiServer.BaseUrl);
                _tray.ShowBalloon("CoconutReminder", L.Format("Str_App_CopiedApiUrl", _apiServer.BaseUrl));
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
                    L.Format("Str_App_TaskDoneTitle", args.Task.Repo),
                    $"{args.Task.Name} ({TaskItem.FormatDuration(args.Task.GetDuration())})",
                    System.Windows.Forms.ToolTipIcon.Info);
            });
        }
        else if (args.Task.Status == BubbleTaskStatus.Failed)
        {
            var reason = string.IsNullOrWhiteSpace(args.Task.Detail)
                ? L.Get("Str_App_TaskFailedFallback")
                : args.Task.Detail;
            Dispatcher.BeginInvoke(() =>
            {
                _tray.ShowBalloon(
                    L.Format("Str_App_TaskFailedTitle", args.Task.Repo),
                    $"{args.Task.Name}: {reason}",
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
        _tray.UpdateMenuState(_mainWindow?.Topmost ?? _windowState.Topmost,
            _windowState.EdgeAutoHide, _autoStartEnabled, activeCount + _agents.Active.Count);
    }

    private async Task ShutdownGracefullyAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        _agentStop.Cancel();
        L.LanguageChanged -= OnLanguageChanged;

        try
        {
            _mainWindow?.PersistAllStateBeforeExit();
        }
        catch { }

        try { _watchdog?.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }
        if (_agentWatch is not null) await _agentWatch;
        _agentStop.Dispose();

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
        _agentStop.Cancel();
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
