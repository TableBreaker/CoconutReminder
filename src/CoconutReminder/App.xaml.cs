using System.Diagnostics;
using System.IO;
using System.Security;
using System.Windows;
using CoconutReminder.Models;
using CoconutReminder.Services;
using WpfApplication = System.Windows.Application;

namespace CoconutReminder;

public partial class App : WpfApplication
{
    private PersistenceService? _persistence;
    private TaskStore? _store;
    private readonly AgentSessions _agents = new();
    private readonly CancellationTokenSource _agentStop = new();
    private Task? _agentWatch;
    private ProcessWatchdog? _watchdog;
    private TaskCommandPipe? _commands;
    private AutoStartManager? _autoStart;
    private bool _autoStartEnabled;
    private TrayIconManager? _tray;
    private MainWindow? _mainWindow;
    private WindowStateData _windowState = new();
    private bool _isShuttingDown;

    internal DataPaths Paths { get; init; } = null!;
    internal SingleInstanceManager Instance { get; init; } = null!;
    internal AppDiagnostics Diagnostics { get; init; } = null!;
    internal bool StartInTray { get; init; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var dataPaths = Paths;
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

        _watchdog = new ProcessWatchdog(_store, TimeSpan.FromSeconds(10));
        _watchdog.Start();

        // A login launch needs no hidden WPF window. Loaded will read the current task snapshot
        // when the user first opens the board, and a tray-only exit leaves its bounds untouched.
        MainWindow GetOrCreateWindow()
        {
            if (_mainWindow is null)
            {
                _mainWindow = new MainWindow(_store, tagStore, repoStore, _persistence, _windowState);
                _mainWindow.SetAgentTasks(_agents.Active);
                _mainWindow.TopmostChangedByUi += RefreshTrayState;
                _mainWindow.LanguageSelected += ChangeLanguage;
                _mainWindow.IsVisibleChanged += (_, e) =>
                    Diagnostics.Record((bool)e.NewValue ? "window_shown" : "window_hidden");
                _mainWindow.ExitRequested += () => _ = ShutdownGracefullyAsync("window_button");
                MainWindow = _mainWindow;
            }
            return _mainWindow;
        }

        _tray = new TrayIconManager(dataPaths.IsDefaultDirectory);
        if (dataPaths.IsDefaultDirectory)
        {
            _autoStart = new AutoStartManager();
            try
            {
                _autoStartEnabled = _autoStart.EnsureFirstRunAutoStartForReleaseExe(_windowState, _persistence);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                _tray.ShowBalloon(L.Get("Str_App_AutoStartReadErrorTitle"), ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
            }
        }

        WireTrayAndEvents(dataPaths, GetOrCreateWindow);

        Instance.StartListening(() =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isShuttingDown) return;
                Diagnostics.Record("activation_requested");
                GetOrCreateWindow().RestoreAndActivate();
            });
        });

        _store.TaskCompleted += OnTaskCompletedForTray;
        _store.TaskAdded += _ => Dispatcher.BeginInvoke(RefreshTrayState);
        _store.TaskRemoved += _ => Dispatcher.BeginInvoke(RefreshTrayState);
        _store.TaskCompleted += _ => Dispatcher.BeginInvoke(RefreshTrayState);
        L.LanguageChanged += OnLanguageChanged;

        _commands = new TaskCommandPipe(Instance.CommandPipeName, _store);
        _agentWatch = WatchAgentsAsync(new OrcaPluginSource(), repoStore, _agentStop.Token);
        if (!StartInTray) GetOrCreateWindow().Show();
        RefreshTrayState();
        Diagnostics.Record("ready");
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
        catch (Exception error) { Diagnostics.BackgroundError("agent_watch", error); }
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

    private void WireTrayAndEvents(DataPaths dataPaths, Func<MainWindow> getOrCreateWindow)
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
                _autoStartEnabled = _autoStart.SetEnabled(enabled, _windowState, _persistence);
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

        _tray.OpenDataDirRequested += () => OpenFolder(dataPaths.DataDirectory);
        _tray.OpenLogsRequested += () => OpenFolder(dataPaths.LogDirectory);
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(() => _ = ShutdownGracefullyAsync("tray_menu"));

        void OpenFolder(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception error) { Diagnostics.BackgroundError("open_folder", error); }
        }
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

    private async Task ShutdownGracefullyAsync(string reason)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        Diagnostics.Record("exit_requested", reason);
        _agentStop.Cancel();
        L.LanguageChanged -= OnLanguageChanged;
        try { if (_commands is not null) await _commands.DisposeAsync(); }
        catch (Exception error) { Diagnostics.BackgroundError("stop_commands", error); }

        try
        {
            _mainWindow?.PersistAllStateBeforeExit();
        }
        catch (Exception error) { Diagnostics.BackgroundError("save_on_exit", error); }

        try { _watchdog?.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }
        if (_agentWatch is not null) await _agentWatch;
        _agentStop.Dispose();

        FlushTaskProgress();

        _mainWindow?.AllowRealCloseAndClose();
        Shutdown(0);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Diagnostics.Record("session_ending", e.ReasonSessionEnding.ToString());
        _agentStop.Cancel();
        try
        {
            _mainWindow?.PersistAllStateBeforeExit();
        }
        catch (Exception error) { Diagnostics.BackgroundError("save_on_session_end", error); }

        FlushTaskProgress();
        base.OnSessionEnding(e);
    }

    private void FlushTaskProgress()
    {
        try { _store?.FlushPendingSaves(); }
        catch (Exception error) { Diagnostics.BackgroundError("flush_progress", error); }
    }
}
