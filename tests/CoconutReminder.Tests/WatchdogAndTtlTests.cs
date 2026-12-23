using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Models;
using CoconutReminder.Services;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class WatchdogAndTtlTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Init()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CoconutReminder_WatchdogTests_{Guid.NewGuid():N}");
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
    public void Watchdog_TtlHeartbeatRefreshesAndExpiresWhenStale()
    {
        var clock = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var store = new TaskStore(persistence, () => clock);

        store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "ttl-task",
            Repo = "web-app",
            Name = "带心跳超时的构建任务",
            TtlSeconds = 30
        });

        using var watchdog = new ProcessWatchdog(store, TimeSpan.FromSeconds(10), _ => new ProcessProbeResult(true, clock));

        clock = clock.AddSeconds(20);
        Assert.AreEqual(0, watchdog.RunOnce());
        Assert.AreEqual(1, store.GetCounts().ActiveCount);

        store.PatchTask("ttl-task", new PatchTaskRequest { Progress = 50 });
        clock = clock.AddSeconds(25);
        Assert.AreEqual(0, watchdog.RunOnce());
        Assert.AreEqual(1, store.GetCounts().ActiveCount);

        clock = clock.AddSeconds(10);
        Assert.AreEqual(1, watchdog.RunOnce());
        Assert.AreEqual(0, store.GetCounts().ActiveCount);
        Assert.AreEqual(1, store.GetCounts().ArchivedCount);

        var archived = store.GetById("ttl-task");
        Assert.IsNotNull(archived);
        Assert.AreEqual(BubbleTaskStatus.Failed, archived.Status);
        StringAssert.Contains(archived.Detail!, L.Format("Str_Watchdog_HeartbeatTimeout", 30));
    }

    [TestMethod]
    public void Watchdog_SkipsSuspendedTasksAndRestartsHeartbeatGracePeriodOnResume()
    {
        var clock = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        var store = new TaskStore(new PersistenceService(new DataPaths(_tempDir)), () => clock);
        var created = store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "build", Name = "Build", IsSuspended = true, Pid = 42, TtlSeconds = 30
        });
        clock = clock.AddDays(3);
        Assert.AreEqual(0, store.SweepStaleAndExitedTasks(_ => throw new AssertFailedException(), false));
        var resumed = store.PatchTask("build", new PatchTaskRequest { IsSuspended = false })!;
        Assert.AreEqual(clock, resumed.LastHeartbeatAt);
        Assert.AreEqual(42, resumed.Pid);
        Assert.AreEqual(30, resumed.TtlSeconds);
        using var watchdog = new ProcessWatchdog(store, probe: _ => new ProcessProbeResult(true, created.CreatedAt));
        clock = clock.AddSeconds(29);
        Assert.AreEqual(0, watchdog.RunOnce());
        clock = clock.AddSeconds(2);
        Assert.AreEqual(1, watchdog.RunOnce());
        StringAssert.Contains(store.GetById("build")!.Detail!, L.Format("Str_Watchdog_HeartbeatTimeout", 30));
    }

    [TestMethod]
    public void Watchdog_DoesNotFailATaskSuspendedAfterInspection()
    {
        var clock = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        var store = new TaskStore(new PersistenceService(new DataPaths(_tempDir)), () => clock);
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "first", Name = "First", Pid = 1 });
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "second", Name = "Second", Pid = 2 });
        store.TaskCompleted += args =>
        {
            if (args.Task.Id == "first")
            {
                store.PatchTask("second", new PatchTaskRequest { IsSuspended = true });
            }
        };
        Assert.AreEqual(1, store.SweepStaleAndExitedTasks(_ => new ProcessProbeResult(false, null), false));
        Assert.IsTrue(store.GetActiveById("second")!.IsSuspended);
    }

    [TestMethod]
    public void Watchdog_ArchivesExitedPidTaskWithReason()
    {
        var clock = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var store = new TaskStore(persistence, () => clock);

        store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "pid-task",
            Repo = "api-server",
            Name = "外部脚本任务",
            Pid = 42424
        });

        bool processAlive = true;
        using var watchdog = new ProcessWatchdog(
            store,
            TimeSpan.FromSeconds(10),
            _ => new ProcessProbeResult(processAlive, clock.AddSeconds(-2)));

        Assert.AreEqual(0, watchdog.RunOnce());
        Assert.AreEqual(1, store.GetCounts().ActiveCount);

        processAlive = false;
        clock = clock.AddSeconds(12);
        Assert.AreEqual(1, watchdog.RunOnce());

        var failed = store.GetById("pid-task");
        Assert.IsNotNull(failed);
        Assert.AreEqual(BubbleTaskStatus.Failed, failed.Status);
        StringAssert.Contains(failed.Detail!, L.Format("Str_Watchdog_ProcessExited", 42424));
        StringAssert.Contains(failed.Detail!, "42424");
    }
}
