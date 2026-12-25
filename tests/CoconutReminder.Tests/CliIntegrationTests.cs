using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class CliIntegrationTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Coconut CLI ");
    private DataPaths Paths => new(_directory.FullName);

    [TestCleanup]
    public void Cleanup() => _directory.Delete(recursive: true);

    private async Task<CommandResult> RunAsync(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "CoconutReminder.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment[DataPaths.DataDirEnvVar] = _directory.FullName;
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
        if (process.ExitCode == 0) Assert.AreEqual("", await error);
        else Assert.AreEqual("", await output);
        return new(process.ExitCode, (process.ExitCode == 0 ? await output : await error).Trim());
    }

    [TestMethod]
    public void LaunchOptions_PreserveTrayStartupAndIsolateCommands()
    {
        Assert.AreEqual(0, LaunchOptions.Parse([]).Command.Length);
        var tray = LaunchOptions.Parse(["--autostart", "--port=19001"]);
        Assert.IsTrue(tray.StartInTray);
        Assert.AreEqual(0, tray.Command.Length);
        Assert.AreEqual(0, LaunchOptions.Parse(["--autostart", "--port", "19001"]).Command.Length);
        Assert.ThrowsException<ArgumentException>(() => LaunchOptions.Parse(["add", "test", "--autostart"]));
        Assert.ThrowsException<ArgumentException>(() => LaunchOptions.Parse(["add", "test", "--data-dir"]));
        Assert.ThrowsException<ArgumentException>(() => LaunchOptions.Parse(["--data-dir", "--json"]));
        var parsed = LaunchOptions.Parse(["--data-dir=some path", "list", "--json"]);
        Assert.AreEqual("some path", parsed.DataDirectory);
        CollectionAssert.AreEqual(new[] { "list", "--json" }, parsed.Command);
    }

    [TestMethod]
    public async Task StandaloneCommands_SerializeWritesAndReturnOutputAndExitCodes()
    {
        StringAssert.Contains((await RunAsync("--help")).Output, "add <name>");
        Assert.AreEqual(2, (await RunAsync("add", "missing", "--progress", "101")).ExitCode);
        Assert.AreEqual(new CommandResult(0, "[]"), await RunAsync("list", "--json"));
        Assert.AreEqual(0, _directory.GetFiles().Length);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => RunAsync("add", $"检查 {i}")));
        foreach (var result in results)
        {
            Assert.AreEqual(0, result.ExitCode, result.Output);
            StringAssert.Contains(result.Output, "检查");
        }
        var list = JsonSerializer.Deserialize<TaskItem[]>((await RunAsync("list", "--json")).Output)!;
        Assert.AreEqual(6, list.Select(t => t.Id).Distinct().Count());
        Assert.AreEqual(0, (await RunAsync("done", list[0].Id)).ExitCode);
        var missing = await RunAsync("done", list[0].Id);
        Assert.AreEqual(1, missing.ExitCode);
        StringAssert.Contains(missing.Output, list[0].Id);
        Assert.AreEqual(1, new PersistenceService(Paths).LoadTasks().Archived.Count);
    }

    [TestMethod]
    public void RunningBoard_UsesLiveStoreAndNeverActivatesTheWindow()
    {
        using var owner = new SingleInstanceManager(_directory.FullName);
        Assert.IsTrue(owner.IsPrimaryInstance);
        using var activated = new ManualResetEventSlim();
        owner.StartListening(activated.Set);
        var persistence = new PersistenceService(Paths);
        var store = new TaskStore(persistence, progressSaveInterval: TimeSpan.FromMinutes(1));
        var pipe = new TaskCommandPipe(owner.CommandPipeName, store);
        // Mutex ownership is thread-affine. Keep the owning thread until disposal.
        try
        {
            var invalid = TaskCommandPipe.SendAsync(owner.CommandPipeName, ["add", "--id", "invalid"]).GetAwaiter().GetResult();
            Assert.AreEqual(2, invalid.ExitCode);
            var added = RunAsync("add", "中文 任务", "--data-dir", _directory.FullName + @"\", "--json").GetAwaiter().GetResult();
            Assert.AreEqual(0, added.ExitCode, added.Output);
            var item = JsonSerializer.Deserialize<TaskItem>(added.Output)!;
            Assert.AreEqual("中文 任务", store.GetActiveById(item.Id)!.Name);
            var changed = RunAsync("update", item.Id, "--progress", "32").GetAwaiter().GetResult();
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual(32, persistence.LoadTasks().Active.Single().Progress);
            var other = RunAsync("list", "--json", "--data-dir=" + Path.Combine(_directory.FullName, "other")).GetAwaiter().GetResult();
            Assert.AreEqual(new CommandResult(0, "[]"), other);
            store.CompleteTask(item.Id);
            Assert.AreEqual(new CommandResult(0, "[]"), RunAsync("list", "--json").GetAwaiter().GetResult());
            Assert.IsFalse(activated.IsSet);
        }
        finally { pipe.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [TestMethod]
    public async Task StandaloneAdd_PreservesUnreadableTasks()
    {
        const string damaged = "{ incomplete";
        File.WriteAllText(Paths.TasksFilePath, damaged);
        Assert.AreEqual(1, (await RunAsync("add", "test")).ExitCode);
        Assert.AreEqual(damaged, File.ReadAllText(Paths.TasksFilePath));
    }

    [TestMethod]
    public void FailedWrites_DoNotChangeTheLiveBoard()
    {
        var store = new TaskStore(new PersistenceService(Paths));
        var existing = store.UpsertTask(new() { Name = "before" });
        using var locked = File.Open(Paths.TasksFilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        foreach (var command in new string[][]
                 { ["add", "new"], ["update", existing.Id, "--name", "after"], ["done", existing.Id] })
        {
            try
            {
                TaskCommand.Parse(command).Execute(store);
                Assert.Fail("Writing to a locked task file should fail.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Assert.AreEqual((1, 0), store.GetCounts());
            Assert.AreEqual("before", store.GetActiveById(existing.Id)!.Name);
        }
    }
}
