using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoconutReminder.Services;

// Only the board that owns the data directory may change running.json.
// A missing clean exit is evidence of an interruption, not proof of a crash.
internal sealed class AppDiagnostics : IDisposable
{
    private const string Lifecycle = "lifecycle.jsonl";
    private const string Crashes = "crash.jsonl";
    internal const int MaxLogBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Logs stay on disk. Preserve method names like <OnStartup>b__0 for text searches.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly string? Version = typeof(AppDiagnostics).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    private sealed record Run(Guid RunId, int Pid, DateTimeOffset StartedAt);
    private readonly Run _run = new(Guid.NewGuid(), Environment.ProcessId, DateTimeOffset.Now);
    private readonly object _sync = new();
    private readonly string _directory;
    private readonly string _marker;
    private System.Threading.Timer? _heartbeat;
    private Exception? _lastCrash;
    private bool _running;

    internal AppDiagnostics(DataPaths paths)
    {
        _directory = paths.LogDirectory;
        _marker = Path.Combine(_directory, "running.json");
    }

    internal void Secondary(bool startInTray) =>
        Write(Lifecycle, "secondary", reason: startInTray ? "autostart" : "activate",
            launch: LaunchContext.Capture(), exitCode: 0);

    internal void Start(bool startInTray)
    {
        lock (_sync)
        {
            _running = true;
            try
            {
                if (File.Exists(_marker))
                {
                    var lastSeen = File.GetLastWriteTime(_marker);
                    var previous = new FileInfo(_marker).Length <= 4096
                        ? JsonSerializer.Deserialize<Run>(File.ReadAllBytes(_marker), Json) : null;
                    Write(Lifecycle, "previous_run_incomplete", previous: previous, lastSeen: lastSeen);
                }
            }
            catch { Record("previous_marker_unreadable"); }

            Write(Lifecycle, "started", reason: startInTray ? "tray" : "window", launch: LaunchContext.Capture());
            try
            {
                Directory.CreateDirectory(_directory);
                File.WriteAllBytes(_marker, JsonSerializer.SerializeToUtf8Bytes(_run, Json));
                var interval = TimeSpan.FromMinutes(1);
                _heartbeat = new System.Threading.Timer(_ => Heartbeat(), null, interval, interval);
            }
            catch { Record("marker_unavailable"); }
        }
    }

    // Touch just the marker to bound the last time we saw the process alive,
    // without filling the log with thousands of identical lines.
    internal void Heartbeat()
    {
        lock (_sync)
        {
            if (!_running) return;
            try { File.SetLastWriteTimeUtc(_marker, DateTime.UtcNow); }
            catch { /* The folder may have been removed or become read-only. */ }
        }
    }

    internal void Record(string name, string? reason = null) => Write(Lifecycle, name, reason);

    internal void Stop(int exitCode)
    {
        lock (_sync)
        {
            if (!_running) return;
            _running = false;
            _heartbeat?.Dispose();
            Write(Lifecycle, "stopped", exitCode: exitCode);
            try { File.Delete(_marker); }
            catch { Record("marker_cleanup_failed"); }
        }
    }

    internal void ProcessExit(int exitCode)
    {
        lock (_sync)
        {
            if (_running) Write(Lifecycle, "process_exit_without_stop", exitCode: exitCode);
        }
    }

    internal void Crash(string source, Exception error)
    {
        lock (_sync)
        {
            // The same exception can cross the dispatcher, Main and the CLR boundary.
            if (ReferenceEquals(_lastCrash, error)) return;
            _lastCrash = error;
            Write(Crashes, "unhandled_exception", source, error: error);
            Write(Lifecycle, "unhandled_exception", source);
        }
    }

    internal void BackgroundError(string source, Exception error) =>
        Write(Lifecycle, "background_error", source, error: error);

    // Free-form messages, exception Data and source paths can contain tasks,
    // prompts or links. Keep method names, IL offsets, types and HRESULTs only.
    private static IEnumerable<object> Describe(Exception? error)
    {
        for (int i = 0; error is not null && i < 6; i++, error = error.InnerException)
        {
            var frames = new StackTrace(error, false).GetFrames().Take(48).Select(frame =>
            {
                var method = frame.GetMethod();
                return $"{method?.DeclaringType?.FullName}.{method?.Name} (IL {frame.GetILOffset()})";
            });
            yield return new { type = error.GetType().FullName, hResult = $"0x{error.HResult:X8}", stack = frames };
        }
    }

    private void Write(string file, string name, string? reason = null, int? exitCode = null,
        LaunchContext? launch = null, Run? previous = null, DateTimeOffset? lastSeen = null, Exception? error = null)
    {
        lock (_sync)
        {
            try
            {
                var line = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    timestamp = DateTimeOffset.Now, @event = name, _run.RunId, _run.Pid, version = Version,
                    threadId = Environment.CurrentManagedThreadId, reason, exitCode, launch, previous, lastSeen,
                    exceptions = error is null ? null : Describe(error)
                }, Json);
                Directory.CreateDirectory(_directory);
                var path = Path.Combine(_directory, file);
                var current = new FileInfo(path);
                if (current.Exists && current.Length + line.Length + 1 > MaxLogBytes)
                    File.Move(path, path + ".1", overwrite: true);
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(line);
                stream.WriteByte((byte)'\n');
            }
            catch { /* Diagnostics must never mask the original error or prevent startup/exit. */ }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _heartbeat?.Dispose();
            _running = false;
        }
    }
}
