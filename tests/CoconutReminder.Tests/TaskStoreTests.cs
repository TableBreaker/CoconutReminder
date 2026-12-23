using System.IO;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class TaskStoreTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("CoconutReminder_TaskStore_");
    private DateTimeOffset _now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
    private PersistenceService _persistence = null!;

    [TestInitialize]
    public void Initialize() => _persistence = new PersistenceService(new DataPaths(_directory.FullName));

    [TestCleanup]
    public void Cleanup() => _directory.Delete(recursive: true);

    private TaskStore CreateStoreWithTask(TimeSpan? progressSaveInterval = null)
    {
        var store = new TaskStore(_persistence, () => _now, progressSaveInterval: progressSaveInterval);
        store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "build", Repo = "app", Name = "Build", Kind = "ci",
            Progress = 25, Detail = "Compiling", Pid = 101, TtlSeconds = 30
        });
        _now = _now.AddMinutes(2);
        return store;
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Restart_ClearsPreviousRunButKeepsTaskIdentity(bool patch)
    {
        var store = CreateStoreWithTask();
        store.CompleteTask("build", detail: "Done");
        _now = _now.AddHours(1);

        var task = patch
            ? store.PatchTask("build", new PatchTaskRequest { Status = "queued" })!
            : store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "build", Repo = "app", Name = "Build" });

        Assert.AreEqual(_now, task.CreatedAt);
        Assert.AreEqual(_now, task.LastHeartbeatAt);
        Assert.AreEqual(_now, task.UpdatedAt);
        Assert.IsNull(task.CompletedAt);
        Assert.IsNull(task.Progress);
        Assert.IsNull(task.Detail);
        Assert.IsNull(task.Pid);
        Assert.IsNull(task.TtlSeconds);
        Assert.AreEqual("ci", task.Kind);
        Assert.AreEqual((1, 0), store.GetCounts());
        Assert.AreEqual(_now, _persistence.LoadTasks().Active.Single().CreatedAt);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Restart_AppliesNewRunFieldsAndRecognizesNewProcessOnRecovery(bool patch)
    {
        var store = CreateStoreWithTask();
        store.CompleteTask("build");
        _now = _now.AddMinutes(5);
        if (patch)
        {
            store.PatchTask("build", new PatchTaskRequest
            {
                Status = "running", Pid = 202, TtlSeconds = 60, Progress = 1, Detail = "Starting"
            });
        }
        else
        {
            store.UpsertTask(new CreateOrUpsertTaskRequest
            {
                Id = "build", Repo = "app", Name = "Build",
                Pid = 202, TtlSeconds = 60, Progress = 1, Detail = "Starting"
            });
        }

        var recovered = new TaskStore(_persistence, () => _now);
        recovered.LoadFromDisk(probe: pid => new ProcessProbeResult(pid == 202, _now.AddSeconds(-1)));

        Assert.AreEqual((1, 0), recovered.GetCounts());
        var task = recovered.GetById("build")!;
        Assert.AreEqual(202, task.Pid);
        Assert.AreEqual(60, task.TtlSeconds);
        Assert.AreEqual(1, task.Progress);
        Assert.AreEqual("Starting", task.Detail);
        Assert.AreEqual(TimeSpan.Zero, task.GetDuration(_now));
    }

    [TestMethod]
    public void OrdinaryUpdates_PreserveRunFieldsIncludingWhenEditingArchive()
    {
        var store = CreateStoreWithTask();
        var original = store.GetById("build")!;
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "build", Repo = "app", Name = "Build" });
        var active = store.PatchTask("build", new PatchTaskRequest { Status = "blocked" })!;
        Assert.AreEqual(original.CreatedAt, active.CreatedAt);
        Assert.AreEqual(original.Pid, active.Pid);
        Assert.AreEqual(original.TtlSeconds, active.TtlSeconds);
        Assert.AreEqual(original.Progress, active.Progress);
        Assert.AreEqual(original.Detail, active.Detail);

        var done = store.CompleteTask("build")!;
        _now = _now.AddMinutes(5);
        var edited = store.PatchTask("build", new PatchTaskRequest { Detail = "Updated" })!;
        Assert.AreEqual(done.CreatedAt, edited.CreatedAt);
        Assert.AreEqual(done.CompletedAt, edited.CompletedAt);
        Assert.AreEqual(100, edited.Progress);
        Assert.AreEqual((0, 1), store.GetCounts());
    }

    [TestMethod]
    public void Suspension_PersistsImmediatelyAndSurvivesRepeatedUpdatesUntilResume()
    {
        var store = CreateStoreWithTask(TimeSpan.FromMinutes(1));
        store.PatchTask("build", new PatchTaskRequest { Status = "blocked" });
        var started = _now;
        var suspended = store.PatchTask("build", new PatchTaskRequest { IsSuspended = true })!;
        Assert.IsTrue(suspended.IsSuspended);
        Assert.AreEqual(started, _persistence.LoadTasks().Active.Single().SuspendedAt);
        Assert.AreEqual(BubbleTaskStatus.Blocked, suspended.Status);

        _now = _now.AddDays(2);
        var refreshed = store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "build", Repo = "app", Name = "Build", Progress = 50
        });
        Assert.IsTrue(refreshed.IsSuspended);
        Assert.AreEqual(BubbleTaskStatus.Blocked, refreshed.Status);
        var updated = store.PatchTask("build", new PatchTaskRequest { Status = "queued", Detail = "Retry" })!;
        Assert.IsTrue(updated.IsSuspended);
        var repeated = store.PatchTask("build", new PatchTaskRequest { IsSuspended = true })!;
        Assert.AreEqual(started, repeated.SuspendedAt);
        Assert.AreEqual((1, 0), store.GetCounts());

        var resumed = store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "build", Repo = "app", Name = "Build", IsSuspended = false
        });
        Assert.IsFalse(resumed.IsSuspended);
        Assert.IsNull(_persistence.LoadTasks().Active.Single().SuspendedAt);
        Assert.AreEqual(BubbleTaskStatus.Queued, resumed.Status);
        Assert.AreEqual(suspended.CreatedAt, resumed.CreatedAt);
        Assert.AreEqual(50, resumed.Progress);
        Assert.AreEqual("Retry", resumed.Detail);
    }

    [DataTestMethod]
    [DataRow("complete")]
    [DataRow("patch")]
    [DataRow("upsert")]
    public void Suspension_TerminalStatusTakesPrecedenceAndRestartIsUnsuspended(string action)
    {
        var store = CreateStoreWithTask();
        store.PatchTask("build", new PatchTaskRequest { IsSuspended = true });
        var archived = action switch
        {
            "complete" => store.CompleteTask("build")!,
            "patch" => store.PatchTask("build", new PatchTaskRequest { Status = "failed", IsSuspended = true })!,
            _ => store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "build", Name = "Build", Status = "cancelled" })
        };
        Assert.IsTrue(archived.IsTerminal);
        Assert.IsFalse(archived.IsSuspended);
        Assert.IsNull(archived.SuspendedAt);
        var edited = store.PatchTask("build", new PatchTaskRequest { IsSuspended = true })!;
        Assert.IsFalse(edited.IsSuspended);
        Assert.AreEqual((0, 1), store.GetCounts());

        var restarted = store.PatchTask("build", new PatchTaskRequest { Status = "running" })!;
        Assert.IsFalse(restarted.IsSuspended);
        Assert.IsNull(restarted.SuspendedAt);
    }

    [TestMethod]
    public void ActiveLookup_ReturnsDetachedActiveTasksOnly()
    {
        var store = CreateStoreWithTask();
        var task = store.GetActiveById("build")!;
        task.Name = "changed externally";
        Assert.AreEqual("Build", store.GetActiveById("build")!.Name);
        store.CompleteTask("build");
        Assert.IsNull(store.GetActiveById("build"));
        Assert.IsNotNull(store.GetById("build"));
    }

    [TestMethod]
    public void ArchiveDelete_RejectsStaleCardEvenAfterSameIdFinishesAgain()
    {
        var store = CreateStoreWithTask();
        store.CompleteTask("build");
        var card = store.GetArchiveSnapshot();
        store.PatchTask("build", new PatchTaskRequest { Status = "running" });
        Assert.IsFalse(store.DeleteArchivedTask("build", card.Revision));
        Assert.IsNotNull(store.GetActiveById("build"));

        store.CompleteTask("build");
        Assert.IsFalse(store.DeleteArchivedTask("build", card.Revision));
        Assert.AreEqual(1, _persistence.LoadTasks().Archived.Count);
        Assert.IsTrue(store.DeleteArchivedTask("build", store.GetArchiveSnapshot().Revision));
        Assert.AreEqual(0, _persistence.LoadTasks().Archived.Count);
    }

    [TestMethod]
    public void ArchiveClear_RejectsNewArrivalsAndPreservesUnconditionalApi()
    {
        var store = CreateStoreWithTask();
        store.CompleteTask("build");
        var prompt = store.GetArchiveSnapshot();
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "test", Name = "Test", Status = "done" });
        Assert.AreEqual(0, store.ClearArchivedIfUnchanged(prompt.Revision));
        Assert.AreEqual(2, _persistence.LoadTasks().Archived.Count);
        Assert.AreEqual(2, store.ClearArchivedIfUnchanged(store.GetArchiveSnapshot().Revision));

        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "test", Name = "Test", Status = "done" });
        Assert.AreEqual(1, store.ClearArchived());
        Assert.AreEqual(0, _persistence.LoadTasks().Archived.Count);
    }

    [TestMethod]
    public void Watchdog_DoesNotFailANewRunAfterInspectingThePreviousOne()
    {
        var store = CreateStoreWithTask();
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "test", Name = "Test", Repo = "app", Pid = 102 });
        store.TaskCompleted += args =>
        {
            if (args.Task.Id == "build")
            {
                // Simulate another client completing and restarting the second task during the sweep.
                store.CompleteTask("test");
                _now = _now.AddMinutes(1);
                store.PatchTask("test", new PatchTaskRequest { Status = "running", Pid = 103 });
            }
        };

        var failed = store.SweepStaleAndExitedTasks(_ => new ProcessProbeResult(false, null), false);

        Assert.AreEqual(1, failed);
        Assert.AreEqual(BubbleTaskStatus.Running, store.GetById("test")!.Status);
    }

    [TestMethod]
    public void Progress_DefaultsToImmediatePersistence()
    {
        var store = CreateStoreWithTask();
        store.PatchTask("build", new PatchTaskRequest { Progress = 50 });
        Assert.AreEqual(50, _persistence.LoadTasks().Active.Single().Progress);
    }

    [TestMethod]
    public void ProgressAndHeartbeats_AreVisibleImmediatelyAndFlushedAsOneBatch()
    {
        var store = CreateStoreWithTask(TimeSpan.FromMinutes(1));
        var path = _persistence.Paths.TasksFilePath;
        var initial = File.ReadAllText(path);
        for (int i = 26; i <= 80; ++i)
        {
            store.PatchTask("build", new PatchTaskRequest { Progress = i });
        }
        store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Id = "build", Repo = "app", Name = "Build", Kind = "ci", Progress = 85
        });
        _now = _now.AddSeconds(2);
        store.PatchTask("build", new PatchTaskRequest());

        Assert.AreEqual(85, store.GetById("build")!.Progress);
        Assert.AreEqual(_now, store.GetById("build")!.LastHeartbeatAt);
        Assert.AreEqual(initial, File.ReadAllText(path));
        store.FlushPendingSaves();

        var saved = _persistence.LoadTasks().Active.Single();
        Assert.AreEqual(85, saved.Progress);
        Assert.AreEqual(_now, saved.LastHeartbeatAt);
        var flushed = File.ReadAllText(path);
        store.FlushPendingSaves();
        Assert.AreEqual(flushed, File.ReadAllText(path));
    }

    [TestMethod]
    public void Progress_TimerWritesLatestStateWithoutExplicitFlush()
    {
        var store = CreateStoreWithTask(TimeSpan.FromMilliseconds(50));
        store.PatchTask("build", new PatchTaskRequest { Progress = 50 });
        store.PatchTask("build", new PatchTaskRequest { Progress = 90 });
        Assert.IsTrue(SpinWait.SpinUntil(
            () => _persistence.LoadTasks().Active.Single().Progress == 90,
            TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public void Progress_MetadataChangesAndOtherMutationsWriteImmediately()
    {
        var store = CreateStoreWithTask(TimeSpan.FromMinutes(1));
        store.PatchTask("build", new PatchTaskRequest { Progress = 65 });
        store.PatchTask("build", new PatchTaskRequest { Detail = "Linking" });
        var saved = _persistence.LoadTasks().Active.Single();
        Assert.AreEqual(65, saved.Progress);
        Assert.AreEqual("Linking", saved.Detail);

        store.PatchTask("build", new PatchTaskRequest { Progress = 75 });
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "other", Repo = "app", Name = "Test" });
        var both = _persistence.LoadTasks().Active;
        Assert.AreEqual(2, both.Count);
        Assert.AreEqual(75, both.Single(t => t.Id == "build").Progress);

        store.PatchTask("build", new PatchTaskRequest { Progress = 85 });
        store.CompleteTask("build");
        var complete = _persistence.LoadTasks();
        Assert.AreEqual(BubbleTaskStatus.Done, complete.Archived.Single().Status);
        Assert.AreEqual("other", complete.Active.Single().Id);

        store.PatchTask("other", new PatchTaskRequest { Progress = 5 });
        store.DeleteTask("other");
        Assert.AreEqual(0, _persistence.LoadTasks().Active.Count);
        store.FlushPendingSaves();
        Assert.AreEqual(0, _persistence.LoadTasks().Active.Count);
    }

    [TestMethod]
    public void Progress_BackgroundFailureLeavesLatestStateAvailableToFlush()
    {
        using var attempted = new ManualResetEventSlim();
        var caller = Environment.CurrentManagedThreadId;
        var store = new TaskStore(_persistence, () =>
        {
            if (Environment.CurrentManagedThreadId != caller)
            {
                attempted.Set();
                throw new IOException("Simulated background save failure");
            }
            return _now;
        }, progressSaveInterval: TimeSpan.FromMilliseconds(50));
        store.UpsertTask(new CreateOrUpsertTaskRequest { Id = "build", Repo = "app", Name = "Build" });
        store.PatchTask("build", new PatchTaskRequest { Progress = 90 });

        Assert.IsTrue(attempted.Wait(TimeSpan.FromSeconds(5)));
        store.FlushPendingSaves();
        Assert.AreEqual(90, _persistence.LoadTasks().Active.Single().Progress);
    }
}
