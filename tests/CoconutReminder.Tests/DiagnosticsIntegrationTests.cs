using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class DiagnosticsIntegrationTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Coconut Diagnostics ");
    private readonly List<Process> _children = [];
    private string Log => Path.Combine(_directory.FullName, "logs", "lifecycle.jsonl");
    private string Marker => Path.Combine(_directory.FullName, "logs", "running.json");

    private Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "CoconutReminder.exe"))
        {
            WorkingDirectory = _directory.FullName,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment[DataPaths.DataDirEnvVar] = _directory.FullName;
        // Keep the tray instance from discovering the developer's Orca CLI.
        start.Environment["PATH"] = Environment.SystemDirectory;
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var process = Process.Start(start)!;
        _children.Add(process);
        return process;
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited) process.Kill();
        Assert.IsTrue(process.WaitForExit(10000), $"Process {process.Id} did not exit.");
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var child in _children)
        {
            using (child) Stop(child);
        }
        _directory.Delete(recursive: true);
    }

    private static string Read(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private JsonElement[] Events() => Read(Log).Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();

    private int MarkerPid() => JsonSerializer.Deserialize<JsonElement>(Read(Marker)).GetProperty("pid").GetInt32();

    private static bool Matches(JsonElement entry, string name, int pid) =>
        entry.GetProperty("event").GetString() == name && entry.GetProperty("pid").GetInt32() == pid;

    private async Task<JsonElement[]> WaitForReadyAsync(Process board)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (board.HasExited) Assert.Fail($"Board {board.Id} exited with code {board.ExitCode} before ready.");
            try
            {
                var entries = Events();
                if (entries.Any(e => Matches(e, "ready", board.Id))) return entries;
            }
            catch (IOException) { } // The log may not exist yet.
            catch (JsonException) { } // An append may still be in progress.
            await Task.Delay(50);
        }
        throw new TimeoutException($"No ready event for board {board.Id}.");
    }

    [TestMethod]
    public async Task OnlyPrimaryOwnsMarker_AndRestartReportsInterruptedRun()
    {
        var board = Start("--autostart");
        await WaitForReadyAsync(board);
        Assert.AreEqual(board.Id, MarkerPid());

        var secondary = Start("--autostart");
        await secondary.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.AreEqual(0, secondary.ExitCode);
        var events = Events();
        Assert.IsTrue(events.Any(e => Matches(e, "secondary", secondary.Id)));
        Assert.IsFalse(events.Any(e => e.GetProperty("event").GetString() == "previous_run_incomplete"));
        Assert.AreEqual(board.Id, MarkerPid());

        var log = Read(Log);
        var marker = Read(Marker);
        var modified = File.GetLastWriteTimeUtc(Marker);
        var cli = Start("list", "--json");
        await cli.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.AreEqual(0, cli.ExitCode);
        Assert.AreEqual("[]", (await cli.StandardOutput.ReadToEndAsync()).Trim());
        Assert.AreEqual(log, Read(Log));
        Assert.AreEqual(marker, Read(Marker));
        Assert.AreEqual(modified, File.GetLastWriteTimeUtc(Marker));
        Assert.IsFalse(board.HasExited);

        Stop(board);
        var restarted = Start("--autostart");
        var entries = await WaitForReadyAsync(restarted);
        var previous = entries.TakeWhile(e => !Matches(e, "ready", restarted.Id))
            .Single(e => Matches(e, "previous_run_incomplete", restarted.Id));
        Assert.AreEqual(board.Id, previous.GetProperty("previous").GetProperty("pid").GetInt32());
        Assert.AreEqual(restarted.Id, MarkerPid());
    }
}
