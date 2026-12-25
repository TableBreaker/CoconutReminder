using System.IO;
using System.Text.Json;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class TaskCommandTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("CoconutReminder_Commands_");
    private TaskStore _store = null!;

    [TestInitialize]
    public void Initialize() => _store = new TaskStore(new PersistenceService(new DataPaths(_directory.FullName)));

    [TestCleanup]
    public void Cleanup() => _directory.Delete(recursive: true);

    private string Run(params string[] args)
    {
        var result = TaskCommand.Parse(args).Execute(_store);
        Assert.AreEqual(0, result.ExitCode, result.Output);
        return result.Output;
    }

    [TestMethod]
    public void AddAndUpdate_UseGeneratedIdsAndRetainUnspecifiedFields()
    {
        var created = JsonSerializer.Deserialize<TaskItem>(Run("add", "检查 构建", "--repo", "demo",
            "--kind", "Build", "--status", "queued", "--detail", "first step",
            "--url", "https://example.org/build", "--progress", "0", "--json"))!;
        Assert.IsFalse(string.IsNullOrWhiteSpace(created.Id));
        Assert.AreEqual("cli", created.Source);
        Assert.AreEqual("检查 构建", created.Name);
        Assert.AreEqual("demo", created.Repo);
        Assert.AreEqual("build", created.Kind);
        Assert.AreEqual("https://example.org/build", created.Url);
        Assert.AreEqual(BubbleTaskStatus.Queued, created.Status);
        Assert.AreEqual(0, created.Progress);

        var suspended = Run("suspend", created.Id);
        StringAssert.Contains(suspended, created.Id);
        StringAssert.Contains(suspended, "suspended");
        Run("update", created.Id, "--progress", "50", "--name", "测试", "--url", "");
        var updated = _store.GetActiveById(created.Id)!;
        Assert.AreEqual("测试", updated.Name);
        Assert.AreEqual("first step", updated.Detail);
        Assert.IsNull(updated.Url);
        Assert.IsTrue(updated.IsSuspended);
        Assert.AreEqual(BubbleTaskStatus.Queued, updated.Status);
        StringAssert.Contains(Run("resume", created.Id), "50%");
        Assert.IsFalse(_store.GetActiveById(created.Id)!.IsSuspended);
    }

    [DataTestMethod]
    [DataRow("done", BubbleTaskStatus.Done)]
    [DataRow("fail", BubbleTaskStatus.Failed)]
    [DataRow("cancel", BubbleTaskStatus.Cancelled)]
    public void Completion_OnlyMutatesActiveTasks(string verb, BubbleTaskStatus status)
    {
        var task = _store.UpsertTask(new() { Name = "Build", Progress = 10, IsSuspended = true });
        Run(verb, task.Id, "--detail", "result");
        Assert.AreEqual((0, 1), _store.GetCounts());
        Assert.AreEqual("[]", Run("list", "--json"));
        Assert.AreNotEqual(0, TaskCommand.Parse(["done", task.Id]).Execute(_store).ExitCode);
        Assert.AreNotEqual(0, TaskCommand.Parse(["update", task.Id, "--status", "running"]).Execute(_store).ExitCode);
        Assert.AreNotEqual(0, TaskCommand.Parse(["suspend", "missing"]).Execute(_store).ExitCode);

        _store.LoadFromDisk();
        var archived = JsonSerializer.Deserialize<TaskItem[]>(Run("list", "--state", "archived", "--json"))!.Single();
        Assert.AreEqual(status, archived.Status);
        Assert.IsFalse(archived.IsSuspended);
        Assert.AreEqual("result", archived.Detail);
        Assert.AreEqual(status == BubbleTaskStatus.Done ? 100 : 10, archived.Progress);
    }

    [TestMethod]
    public void List_FiltersAndFormatsTasks()
    {
        var first = _store.UpsertTask(new() { Name = "First", Repo = "demo", Kind = "test" });
        Run("add", "Second", "--repo", "demo", "--kind", "review");
        Run("add", "Third", "--repo", "other", "--kind", "test");
        StringAssert.Contains(Run("list", "--repo", "DEMO", "--kind", "test"), first.Id);
        Run("done", first.Id);
        Assert.AreEqual("[]", Run("list", "--repo", "demo", "--kind", "test", "--json"));
        Assert.AreEqual(3, JsonSerializer.Deserialize<TaskItem[]>(Run("list", "--state", "all", "--json"))!.Length);
    }

    [TestMethod]
    public void Parse_RejectsInvalidCommandsBeforeAccessingStorage()
    {
        string[][] invalid =
        [
            [], ["unknown"], ["add"], ["add", "  "], ["add", "test", "extra"], ["add", "--json"],
            ["add", "test", "--id", "someone-else"], ["add", "test", "--url", "file:///C:/test.txt"],
            ["add", "test", "--progress", "101"], ["add", "test", "--progress", "0.5"],
            ["add", "test", "--repo", "--json"], ["add", "test", "--status", "done"],
            ["update", "id", "--json"], ["update", "id", "--progress", "-1"], ["update", "id", "--name", ""],
            ["list", "unexpected"], ["list", "--state", "running"], ["list", "--json", "--json"],
            ["done"], ["fail", "id", "--detail"], ["cancel", "id", "--status", "running"],
            ["suspend", "id", "--name", "new"], ["resume", "id", "--repo", "demo"]
        ];
        foreach (var args in invalid)
            Assert.ThrowsException<ArgumentException>(() => TaskCommand.Parse(args), string.Join(" ", args));
    }
}
