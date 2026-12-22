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
