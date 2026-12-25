using System.IO;
using System.Text.Json;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class AppDiagnosticsTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Coconut logs ");
    private DataPaths Paths => new(_directory.FullName);
    private string Lifecycle => Path.Combine(Paths.LogDirectory, "lifecycle.jsonl");
    private string Crashes => Path.Combine(Paths.LogDirectory, "crash.jsonl");
    private string Marker => Path.Combine(Paths.LogDirectory, "running.json");

    [TestCleanup]
    public void Cleanup() => _directory.Delete(recursive: true);

    private static JsonElement[] Read(string path) => File.ReadAllLines(path)
        .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();

    [TestMethod]
    public void CleanStop_RecordsReasonAndExitCodeAndLeavesNoInterruption()
    {
        using (var log = new AppDiagnostics(Paths))
        {
            log.Start(startInTray: true);
            log.Record("exit_requested", "tray_menu");
            log.Stop(0);
            log.ProcessExit(0);
            log.Heartbeat();
        }
        Assert.IsFalse(File.Exists(Marker));
        using var next = new AppDiagnostics(Paths);
        next.Start(startInTray: false);
        next.Stop(0);
        var lines = Read(Lifecycle);
        CollectionAssert.AreEqual(new[] { "started", "exit_requested", "stopped", "started", "stopped" },
            lines.Select(e => e.GetProperty("event").GetString()).ToArray());
        Assert.AreEqual("tray", lines[0].GetProperty("reason").GetString());
        Assert.AreEqual("tray_menu", lines[1].GetProperty("reason").GetString());
        Assert.AreEqual(0, lines[2].GetProperty("exitCode").GetInt32());
        Assert.AreEqual("window", lines[3].GetProperty("reason").GetString());
        Assert.AreNotEqual(lines[0].GetProperty("runId").GetGuid(), lines[3].GetProperty("runId").GetGuid());
        Assert.IsFalse(File.Exists(Crashes));
    }

    [TestMethod]
    public void UnhandledException_LoggedOnceWithNestedStackWithoutPrivateText()
    {
        using var log = new AppDiagnostics(Paths);
        log.Start(false);
        const string secret = "private_task_4126";
        try
        {
            try { throw new IOException(secret); }
            catch (IOException inner) { throw new InvalidOperationException(secret, inner); }
        }
        catch (Exception error)
        {
            error.Data["task"] = secret;
            log.Crash("dispatcher", error);
            log.Crash("main", error);
            log.Crash("app_domain", error);
        }
        var entry = Read(Crashes).Single();
        var chain = entry.GetProperty("exceptions");
        Assert.AreEqual("dispatcher", entry.GetProperty("reason").GetString());
        Assert.AreEqual("System.InvalidOperationException", chain[0].GetProperty("type").GetString());
        Assert.AreEqual("System.IO.IOException", chain[1].GetProperty("type").GetString());
        StringAssert.Contains(chain[0].GetProperty("stack").ToString(), nameof(AppDiagnosticsTests));
        Assert.AreEqual(entry.GetProperty("runId").GetGuid(), Read(Lifecycle).First().GetProperty("runId").GetGuid());
        Assert.IsFalse(File.ReadAllText(Crashes).Contains(secret));
        Assert.IsFalse(File.ReadAllText(Crashes).Contains(".cs:"));
        Assert.IsFalse(File.ReadAllText(Lifecycle).Contains(secret));
    }

    [TestMethod]
    public void MissingStop_ReportsLastHeartbeatWithoutReportingACrash()
    {
        var earlier = DateTime.UtcNow.AddMinutes(-10);
        using (var log = new AppDiagnostics(Paths))
        {
            log.Start(false);
            File.SetLastWriteTimeUtc(Marker, earlier);
            log.Heartbeat();
            log.ProcessExit(5);
        }
        var lastSeen = File.GetLastWriteTimeUtc(Marker);
        Assert.IsTrue(lastSeen > earlier.AddMinutes(5));
        using var next = new AppDiagnostics(Paths);
        next.Start(true);
        var lines = Read(Lifecycle);
        Assert.AreEqual("process_exit_without_stop", lines[1].GetProperty("event").GetString());
        Assert.AreEqual("previous_run_incomplete", lines[2].GetProperty("event").GetString());
        Assert.AreEqual(lastSeen, lines[2].GetProperty("lastSeen").GetDateTimeOffset().UtcDateTime);
        Assert.AreEqual(lines[0].GetProperty("runId").GetGuid(),
            lines[2].GetProperty("previous").GetProperty("runId").GetGuid());
        Assert.IsFalse(File.Exists(Crashes));
    }

    [TestMethod]
    public void FailureToLog_DoesNotBlockStartupExceptionHandlingOrShutdown()
    {
        File.WriteAllText(Paths.LogDirectory, "occupied");
        using var log = new AppDiagnostics(Paths);
        log.Start(false);
        log.Record("ready");
        log.Crash("main", new InvalidOperationException());
        log.Stop(0);
        Assert.AreEqual("occupied", File.ReadAllText(Paths.LogDirectory));
    }

    [TestMethod]
    public void Rotation_KeepsOneBackupAndConcurrentWritesRemainReadable()
    {
        Directory.CreateDirectory(Paths.LogDirectory);
        File.WriteAllText(Marker, "{");
        using var log = new AppDiagnostics(Paths);
        log.Start(false);
        Assert.AreEqual("previous_marker_unreadable", Read(Lifecycle)[0].GetProperty("event").GetString());
        foreach (var path in new[] { Crashes, Lifecycle })
        {
            File.WriteAllText(path + ".1", "old");
            using var file = File.Create(path);
            file.SetLength(AppDiagnostics.MaxLogBytes);
        }
        log.Crash("app_domain", new Exception());
        Parallel.For(0, 20, _ => log.BackgroundError("worker", new InvalidOperationException()));
        Assert.AreEqual(21, Read(Lifecycle).Length);
        Assert.AreEqual(1, Read(Crashes).Length);
        foreach (var path in new[] { Crashes, Lifecycle })
        {
            Assert.AreEqual((long)AppDiagnostics.MaxLogBytes, new FileInfo(path + ".1").Length);
            Assert.IsFalse(File.Exists(path + ".2"));
        }
    }
}
