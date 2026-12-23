using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Models;
using CoconutReminder.Services;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class PersistenceAndRecoveryTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Init()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CoconutReminder_PersistTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void RestartRecovery_RestoresActiveAndArchived_AndArchivesDeadOrReusedPids()
    {
        var baseTime = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var paths = new DataPaths(_tempDir);
        var persistence = new PersistenceService(paths);

        // Session 1: create tasks and save positions + archive one
        var store1 = new TaskStore(persistence, () => baseTime);

        var noPidTask = store1.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "keep-nopid",
            Repo = "web-app",
            Name = "合并 MR !42 到 main",
            Kind = "mr",
            Url = "https://example.com/org/web-app/-/merge_requests/42",
            Progress = 60,
            Detail = "重启后应保持气泡与 MR 标识"
        });
        store1.UpdateNormalizedPositions(new Dictionary<string, (double, double)>
        {
            [noPidTask.Id] = (0.35, 0.42)
        });

        store1.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "live-pid",
            Repo = "api-server",
            Name = "仍在运行的进程任务",
            Pid = 1001
        });

        store1.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "dead-pid",
            Repo = "mobile-app",
            Name = "已退出的进程任务",
            Pid = 2002
        });

        store1.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "reused-pid",
            Repo = "docs",
            Name = "PID 复用任务",
            Pid = 3003
        });

        store1.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "already-done",
            Repo = "web-app",
            Name = "之前已归档 MR 任务",
            Kind = "mr_merge",
            Url = "https://example.com/org/web-app/-/merge_requests/18"
        });
        store1.CompleteTask("already-done", BubbleTaskStatus.Done, "完成");

        // Ensure atomic writes left no temp files behind
        var tempFiles = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.AreEqual(0, tempFiles.Length);

        // Session 2: simulate restart 10 minutes later
        var restartTime = baseTime.AddMinutes(10);
        var store2 = new TaskStore(persistence, () => restartTime);
        store2.LoadFromDisk(validatePids: true, probe: pid => pid switch
        {
            // Alive and started before task creation
            1001 => new ProcessProbeResult(IsRunning: true, StartTimeUtc: baseTime.AddMinutes(-2)),
            // Exited
            2002 => new ProcessProbeResult(IsRunning: false, StartTimeUtc: null),
            // Running, but started 5 minutes AFTER task creation => PID reuse!
            3003 => new ProcessProbeResult(IsRunning: true, StartTimeUtc: baseTime.AddMinutes(5)),
            _ => new ProcessProbeResult(IsRunning: false, StartTimeUtc: null)
        });

        var active = store2.GetTasks("active");
        var archived = store2.GetTasks("archived");

        Assert.AreEqual(2, active.Count);
        var restoredNoPid = active.Single(t => t.Id == "keep-nopid");
        Assert.AreEqual(0.35, restoredNoPid.NormX!.Value, 0.001);
        Assert.AreEqual(0.42, restoredNoPid.NormY!.Value, 0.001);
        Assert.AreEqual(60, restoredNoPid.Progress);
        Assert.AreEqual("mr_merge", restoredNoPid.Kind);
        Assert.AreEqual("https://example.com/org/web-app/-/merge_requests/42", restoredNoPid.Url);
        Assert.AreEqual(baseTime, restoredNoPid.CreatedAt);

        Assert.IsTrue(active.Any(t => t.Id == "live-pid"));

        // Archived should contain: already-done + dead-pid (failed) + reused-pid (failed)
        Assert.AreEqual(3, archived.Count);
        var deadArchived = archived.Single(t => t.Id == "dead-pid");
        Assert.AreEqual(BubbleTaskStatus.Failed, deadArchived.Status);
        StringAssert.Contains(deadArchived.Detail!, L.Format("Str_Watchdog_RestartExited", 2002));

        var reusedArchived = archived.Single(t => t.Id == "reused-pid");
        Assert.AreEqual(BubbleTaskStatus.Failed, reusedArchived.Status);
        StringAssert.Contains(reusedArchived.Detail!, L.Format("Str_Watchdog_RestartPidReused", 3003));

        var restoredDone = archived.Single(t => t.Id == "already-done");
        Assert.AreEqual(BubbleTaskStatus.Done, restoredDone.Status);
        Assert.AreEqual("mr_merge", restoredDone.Kind);
        Assert.AreEqual("https://example.com/org/web-app/-/merge_requests/18", restoredDone.Url);
    }

    [TestMethod]
    public void RestartRecovery_KeepsSuspensionAndSkipsPidCheckUntilResumed()
    {
        var clock = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var store = new TaskStore(persistence, () => clock);
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "mr", Name = "MR !42", Status = "blocked", Pid = 42 });
        clock = clock.AddHours(1);
        var suspended = store.PatchTask("mr", new PatchTaskRequest { IsSuspended = true })!;
        store.UpdateNormalizedPositions(new Dictionary<string, (double, double)> { ["mr"] = (0.75, 0.25) });
        clock = clock.AddDays(3);
        store.PatchTask("mr", new PatchTaskRequest { Detail = "Waiting" });

        var recovered = new TaskStore(persistence, () => clock);
        recovered.LoadFromDisk(probe: _ => new ProcessProbeResult(false, null));
        var task = recovered.GetActiveById("mr");
        Assert.IsNotNull(task);
        Assert.IsTrue(task.IsSuspended);
        Assert.AreEqual(suspended.UpdatedAt, task.SuspendedAt);
        Assert.AreEqual(BubbleTaskStatus.Blocked, task.Status);
        Assert.AreEqual(0.75, task.NormX);
        Assert.AreEqual(0.25, task.NormY);

        recovered.PatchTask("mr", new PatchTaskRequest { IsSuspended = false });
        Assert.AreEqual(1, recovered.SweepStaleAndExitedTasks(_ => new ProcessProbeResult(false, null), false));
    }

    [TestMethod]
    public void WindowBoundsHelper_ClampsOffScreenSavedPositionBackIntoPrimaryWorkArea()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);
        IReadOnlyList<ScreenRect> monitors = [primary];

        var clamped = WindowBoundsHelper.ClampToWorkAreas(
            savedLeft: 2600,
            savedTop: -200,
            savedWidth: 400,
            savedHeight: 660,
            workAreas: monitors,
            primaryWorkArea: primary);

        Assert.IsTrue(clamped.Left >= primary.Left);
        Assert.IsTrue(clamped.Right <= primary.Right);
        Assert.IsTrue(clamped.Top >= primary.Top);
        Assert.IsTrue(clamped.Bottom <= primary.Bottom);
        Assert.AreEqual(400, clamped.Width);
        Assert.AreEqual(660, clamped.Height);
    }

    [TestMethod]
    public void WindowBoundsHelper_FirstRunPlacesWindowOnRightSideOfPrimaryMonitor()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);
        var rect = WindowBoundsHelper.ClampToWorkAreas(
            savedLeft: null,
            savedTop: null,
            savedWidth: 400,
            savedHeight: 660,
            workAreas: [primary],
            primaryWorkArea: primary);

        Assert.AreEqual(1920 - 400 - 24, rect.Left);
        Assert.IsTrue(rect.Top >= 24);
        Assert.AreEqual(400, rect.Width);
        Assert.AreEqual(660, rect.Height);
    }

    [TestMethod]
    public void WindowState_EdgeAutoHideDefaultsOnForNewAndLegacySettings()
    {
        var paths = new DataPaths(_tempDir);
        var persistence = new PersistenceService(paths);
        Assert.IsTrue(persistence.LoadWindowState().EdgeAutoHide);

        File.WriteAllText(paths.WindowStateFilePath, """{"topmost":false}""");
        var legacy = persistence.LoadWindowState();
        Assert.IsFalse(legacy.Topmost);
        Assert.IsTrue(legacy.EdgeAutoHide);
        Assert.IsFalse(legacy.EdgeDocked);

        legacy.EdgeDocked = true;
        persistence.SaveWindowState(legacy);
        Assert.IsTrue(persistence.LoadWindowState().EdgeDocked);
    }

    [TestMethod]
    public void WindowState_PersistsAndRestoresAtomically()
    {
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var saved = new WindowStateData
        {
            Left = 1480,
            Top = 180,
            Width = 390,
            Height = 650,
            PhysicalLeft = 2220,
            PhysicalTop = 270,
            SavedDpiScaleX = 1.5,
            SavedDpiScaleY = 1.5,
            Topmost = false,
            EdgeAutoHide = false,
            SelectedRepo = "api-server",
            AutoStartInitialized = true,
            AutoStartUserDisabled = false
        };

        persistence.SaveWindowState(saved);
        var loaded = persistence.LoadWindowState();

        Assert.AreEqual(1480, loaded.Left);
        Assert.AreEqual(180, loaded.Top);
        Assert.AreEqual(390, loaded.Width);
        Assert.AreEqual(650, loaded.Height);
        Assert.AreEqual(2220, loaded.PhysicalLeft);
        Assert.AreEqual(270, loaded.PhysicalTop);
        Assert.AreEqual(1.5, loaded.SavedDpiScaleX);
        Assert.AreEqual(1.5, loaded.SavedDpiScaleY);
        Assert.IsFalse(loaded.Topmost);
        Assert.IsFalse(loaded.EdgeAutoHide);
        Assert.AreEqual("api-server", loaded.SelectedRepo);
        Assert.IsTrue(loaded.AutoStartInitialized);
        Assert.IsFalse(loaded.AutoStartUserDisabled);
    }

    [TestMethod]
    public void WindowBoundsHelper_MixedDpiMonitors_RestoresSecondary150PercentMonitorAccurately()
    {
        var primary = new MonitorWorkArea(new ScreenRect(0, 0, 1920, 1040), 1.0, 1.0, IsPrimary: true);
        var secondary = new MonitorWorkArea(new ScreenRect(1920, 0, 3840, 2100), 1.5, 1.5, IsPrimary: false);
        IReadOnlyList<MonitorWorkArea> monitors = [primary, secondary];

        var state = new WindowStateData
        {
            Left = 1600,
            Top = 120,
            Width = 400,
            Height = 660,
            PhysicalLeft = 2400,
            PhysicalTop = 180,
            SavedDpiScaleX = 1.5,
            SavedDpiScaleY = 1.5
        };

        var result = WindowBoundsHelper.ClampToMonitors(state, monitors);

        Assert.AreEqual(1.5, result.TargetDpiScaleX, 0.001);
        Assert.AreEqual(1.5, result.TargetDpiScaleY, 0.001);
        Assert.AreEqual(2400, result.PhysicalBounds.Left, 0.5);
        Assert.AreEqual(180, result.PhysicalBounds.Top, 0.5);
        Assert.AreEqual(600, result.PhysicalBounds.Width, 0.5);
        Assert.AreEqual(990, result.PhysicalBounds.Height, 0.5);
        Assert.AreEqual(400, result.DipBounds.Width, 0.5);
        Assert.AreEqual(660, result.DipBounds.Height, 0.5);
    }

    [TestMethod]
    public void WindowBoundsHelper_MixedDpiMonitors_UnpluggedSecondaryClampsBackToPrimary100Percent()
    {
        var primary = new MonitorWorkArea(new ScreenRect(0, 0, 1920, 1040), 1.0, 1.0, IsPrimary: true);
        IReadOnlyList<MonitorWorkArea> monitors = [primary];

        var state = new WindowStateData
        {
            Left = 1600,
            Top = 120,
            Width = 400,
            Height = 660,
            PhysicalLeft = 3200,
            PhysicalTop = 300,
            SavedDpiScaleX = 1.5,
            SavedDpiScaleY = 1.5
        };

        var result = WindowBoundsHelper.ClampToMonitors(state, monitors);

        Assert.AreEqual(1.0, result.TargetDpiScaleX, 0.001);
        Assert.AreEqual(1.0, result.TargetDpiScaleY, 0.001);
        Assert.IsTrue(result.PhysicalBounds.Left >= primary.PhysicalWorkArea.Left);
        Assert.IsTrue(result.PhysicalBounds.Right <= primary.PhysicalWorkArea.Right);
        Assert.IsTrue(result.PhysicalBounds.Top >= primary.PhysicalWorkArea.Top);
        Assert.IsTrue(result.PhysicalBounds.Bottom <= primary.PhysicalWorkArea.Bottom);
        Assert.AreEqual(400, result.PhysicalBounds.Width, 0.5);
        Assert.AreEqual(660, result.PhysicalBounds.Height, 0.5);
    }

    [TestMethod]
    public void WindowBoundsHelper_MixedDpiMonitors_FirstLaunchOn150PercentPrimaryUsesPhysicalScale()
    {
        var primary4k = new MonitorWorkArea(new ScreenRect(0, 0, 3840, 2100), 1.5, 1.5, IsPrimary: true);
        var state = new WindowStateData
        {
            Width = 400,
            Height = 660
        };

        var result = WindowBoundsHelper.ClampToMonitors(state, [primary4k]);

        Assert.AreEqual(1.5, result.TargetDpiScaleX, 0.001);
        Assert.AreEqual(600, result.PhysicalBounds.Width, 0.5);
        Assert.AreEqual(990, result.PhysicalBounds.Height, 0.5);
        Assert.AreEqual(3204, result.PhysicalBounds.Left, 0.5);
        Assert.AreEqual(400, result.DipBounds.Width, 0.5);
        Assert.AreEqual(660, result.DipBounds.Height, 0.5);
    }

    [TestMethod]
    public void WindowBoundsHelper_MixedDpiMonitors_NegativeLeftSecondaryMonitorRestoresWithoutClamping()
    {
        var leftSecondary = new MonitorWorkArea(new ScreenRect(-2560, 0, 2560, 1400), 1.25, 1.25, IsPrimary: false);
        var primary = new MonitorWorkArea(new ScreenRect(0, 0, 1920, 1040), 1.0, 1.0, IsPrimary: true);

        var state = new WindowStateData
        {
            Width = 400,
            Height = 660,
            PhysicalLeft = -1200,
            PhysicalTop = 100,
            SavedDpiScaleX = 1.25,
            SavedDpiScaleY = 1.25
        };

        var result = WindowBoundsHelper.ClampToMonitors(state, [leftSecondary, primary]);

        Assert.AreEqual(1.25, result.TargetDpiScaleX, 0.001);
        Assert.AreEqual(-1200, result.PhysicalBounds.Left, 0.5);
        Assert.AreEqual(100, result.PhysicalBounds.Top, 0.5);
        Assert.AreEqual(500, result.PhysicalBounds.Width, 0.5);
        Assert.AreEqual(825, result.PhysicalBounds.Height, 0.5);
    }

    [TestMethod]
    public void WindowBoundsHelper_ComputeToolWindowExStyle_SetsToolWindowAndClearsAppWindow()
    {
        const long wsExLayered = 0x00080000L;
        const long wsExTopmost = 0x00000008L;

        long original = wsExLayered | wsExTopmost | WindowBoundsHelper.WsExAppWindow;
        long updated = WindowBoundsHelper.ComputeToolWindowExStyle(original);

        Assert.AreNotEqual(0L, updated & WindowBoundsHelper.WsExToolWindow, "WS_EX_TOOLWINDOW must be set");
        Assert.AreEqual(0L, updated & WindowBoundsHelper.WsExAppWindow, "WS_EX_APPWINDOW must be cleared");
        Assert.AreNotEqual(0L, updated & wsExLayered, "Unrelated WS_EX_LAYERED must be preserved");
        Assert.AreNotEqual(0L, updated & wsExTopmost, "Unrelated WS_EX_TOPMOST must be preserved");
    }

    [TestMethod]
    public void AutoStartManager_RecognizesReleaseVsDebugPaths()
    {
        Assert.IsTrue(AutoStartManager.IsReleasePackagedExecutable(@"D:\Apps\CoconutReminder\publish\CoconutReminder.exe"));
        Assert.IsFalse(AutoStartManager.IsReleasePackagedExecutable(@"D:\Apps\CoconutReminder\src\CoconutReminder\bin\Debug\net8.0-windows\CoconutReminder.exe"));
        Assert.IsFalse(AutoStartManager.IsReleasePackagedExecutable(@"D:\Apps\CoconutReminder\publish\Coconut.exe"));
        Assert.IsFalse(AutoStartManager.IsReleasePackagedExecutable(@"C:\Program Files\dotnet\dotnet.exe"));

        var mgr = new AutoStartManager();
        var cmd = mgr.BuildCommand(@"D:\Apps\CoconutReminder\publish\CoconutReminder.exe");
        Assert.AreEqual("\"D:\\Apps\\CoconutReminder\\publish\\CoconutReminder.exe\" --autostart", cmd);
    }

    [TestMethod]
    public void DataPaths_PortAndDirectoryEnvVars_FollowStrictPriorityOrder()
    {
        // Port: COCONUT_REMINDER_PORT > COCONUT_PORT > REPO_BUBBLES_PORT > 17890
        Assert.AreEqual(17777, DataPaths.ResolvePort(getEnv: k => k switch
        {
            "COCONUT_REMINDER_PORT" => "17777",
            "COCONUT_PORT" => "18888",
            "REPO_BUBBLES_PORT" => "19999",
            _ => null
        }));

        Assert.AreEqual(18888, DataPaths.ResolvePort(getEnv: k => k switch
        {
            "COCONUT_PORT" => "18888",
            "REPO_BUBBLES_PORT" => "19999",
            _ => null
        }));

        Assert.AreEqual(19999, DataPaths.ResolvePort(getEnv: k => k switch
        {
            "REPO_BUBBLES_PORT" => "19999",
            _ => null
        }));

        Assert.AreEqual(DataPaths.DefaultPort, DataPaths.ResolvePort(getEnv: _ => null));

        // Data dir priority
        var reminderDir = Path.Combine(_tempDir, "reminder-env");
        var coconutDir = Path.Combine(_tempDir, "coco-env");
        var legacyDir = Path.Combine(_tempDir, "legacy-env");

        var dp0 = new DataPaths(getEnv: k => k switch
        {
            "COCONUT_REMINDER_DATA_DIR" => reminderDir,
            "COCONUT_DATA_DIR" => coconutDir,
            "REPO_BUBBLES_DATA_DIR" => legacyDir,
            _ => null
        });
        Assert.AreEqual(Path.GetFullPath(reminderDir), dp0.DataDirectory);

        var dp1 = new DataPaths(getEnv: k => k switch
        {
            "COCONUT_DATA_DIR" => coconutDir,
            "REPO_BUBBLES_DATA_DIR" => legacyDir,
            _ => null
        });
        Assert.AreEqual(Path.GetFullPath(coconutDir), dp1.DataDirectory);

        var dp2 = new DataPaths(getEnv: k => k switch
        {
            "REPO_BUBBLES_DATA_DIR" => legacyDir,
            _ => null
        });
        Assert.AreEqual(Path.GetFullPath(legacyDir), dp2.DataDirectory);

        // Default directory ends with CoconutReminder
        var dpDefault = new DataPaths(getEnv: _ => null);
        Assert.IsTrue(dpDefault.IsDefaultDirectory);
        Assert.AreEqual("CoconutReminder", Path.GetFileName(dpDefault.DataDirectory));
    }

    [TestMethod]
    public void DataPaths_MigrateFromLegacyDirectories_PrefersCoconutThenRepoBubblesAndPreservesSources()
    {
        var coconutLegacy = Path.Combine(_tempDir, "LegacyCoconut");
        var oldestLegacy = Path.Combine(_tempDir, "LegacyOldest");
        var targetDir = Path.Combine(_tempDir, "NewCoconutReminder");
        Directory.CreateDirectory(coconutLegacy);
        Directory.CreateDirectory(oldestLegacy);

        // Coconut has tasks.json, tags.json, repos.json; Oldest has window-state.json + older tasks.json
        File.WriteAllText(Path.Combine(coconutLegacy, "tasks.json"), "{\"active\":[],\"archived\":[{\"id\":\"from-coconut\"}]}");
        File.WriteAllText(Path.Combine(coconutLegacy, "tags.json"), "{\"tags\":[{\"key\":\"mr_merge\",\"label\":\"MR\",\"color\":\"#C97E6D\"}]}");
        File.WriteAllText(Path.Combine(coconutLegacy, "repos.json"), "{\"repos\":[{\"key\":\"web-app\",\"color\":\"#7E93A6\"}]}");
        File.WriteAllText(Path.Combine(oldestLegacy, "tasks.json"), "{\"active\":[],\"archived\":[{\"id\":\"from-oldest\"}]}");
        File.WriteAllText(Path.Combine(oldestLegacy, "window-state.json"), "{\"width\":410,\"height\":680}");

        var paths = new DataPaths(targetDir);
        bool migrated = paths.MigrateFromLegacyDirectories([coconutLegacy, oldestLegacy]);

        Assert.IsTrue(migrated);
        Assert.IsTrue(File.Exists(paths.TasksFilePath));
        Assert.IsTrue(File.Exists(paths.TagsFilePath));
        Assert.IsTrue(File.Exists(paths.ReposFilePath));
        Assert.IsTrue(File.Exists(paths.WindowStateFilePath));

        StringAssert.Contains(File.ReadAllText(paths.TasksFilePath), "from-coconut");
        StringAssert.Contains(File.ReadAllText(paths.TagsFilePath), "mr_merge");
        StringAssert.Contains(File.ReadAllText(paths.ReposFilePath), "web-app");
        StringAssert.Contains(File.ReadAllText(paths.WindowStateFilePath), "410");

        // Source directories remain intact
        Assert.IsTrue(File.Exists(Path.Combine(coconutLegacy, "tasks.json")));
        Assert.IsTrue(File.Exists(Path.Combine(oldestLegacy, "window-state.json")));

        // Subsequent call must NOT overwrite newer data in CoconutReminder dir
        File.WriteAllText(paths.TasksFilePath, "{\"active\":[{\"id\":\"new-2\"}],\"archived\":[]}");
        bool migratedAgain = paths.MigrateFromLegacyDirectories([coconutLegacy, oldestLegacy]);

        Assert.IsFalse(migratedAgain);
        StringAssert.Contains(File.ReadAllText(paths.TasksFilePath), "new-2");
    }

    [TestMethod]
    public void AutoStartManager_MigratesLegacyCoconutAndRepoBubblesKeysToCoconutReminder()
    {
        var testRunKey = $@"Software\CoconutReminder_UnitTest_{Guid.NewGuid():N}";
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testRunKey, writable: true))
            {
                key!.SetValue("Coconut", "\"D:\\Old\\Coconut.exe\" --autostart");
                key.SetValue("RepoBubbles", "\"D:\\Old\\RepoBubbles.exe\" --autostart");
            }

            var mgr = new AutoStartManager(runKeyPath: testRunKey);
            var persistence = new PersistenceService(new DataPaths(_tempDir));
            var migratedState = new WindowStateData
            {
                AutoStartInitialized = true,
                AutoStartUserDisabled = false
            };

            Assert.IsTrue(mgr.HasLegacyEntry());
            Assert.IsFalse(mgr.IsEnabled());

            bool enabled = mgr.EnsureFirstRunAutoStartForReleaseExe(
                migratedState,
                persistence,
                @"D:\Apps\CoconutReminder\publish\CoconutReminder.exe");

            Assert.IsTrue(enabled);
            Assert.IsFalse(mgr.HasLegacyEntry());
            Assert.AreEqual("\"D:\\Apps\\CoconutReminder\\publish\\CoconutReminder.exe\" --autostart", mgr.GetRegisteredCommand());
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRunKey, throwOnMissingSubKey: false);
        }
    }
}
