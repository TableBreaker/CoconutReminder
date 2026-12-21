using System.ComponentModel;
using System.Diagnostics;

namespace CoconutReminder.Services;

public readonly record struct ProcessProbeResult(
    bool IsRunning,
    DateTimeOffset? StartTimeUtc,
    bool AccessDenied = false);

public static class ProcessProbe
{
    public static ProcessProbeResult DefaultProbe(int pid)
    {
        if (pid <= 0)
        {
            return new ProcessProbeResult(false, null);
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited)
            {
                return new ProcessProbeResult(false, null);
            }

            try
            {
                var startUtc = proc.StartTime.ToUniversalTime();
                return new ProcessProbeResult(true, startUtc);
            }
            catch (Win32Exception)
            {
                // Elevated or protected process exists, but StartTime cannot be queried
                return new ProcessProbeResult(true, null, AccessDenied: true);
            }
            catch (InvalidOperationException)
            {
                return new ProcessProbeResult(false, null);
            }
        }
        catch (ArgumentException)
        {
            // Process with this PID is not running
            return new ProcessProbeResult(false, null);
        }
        catch (InvalidOperationException)
        {
            return new ProcessProbeResult(false, null);
        }
        catch (Win32Exception)
        {
            return new ProcessProbeResult(true, null, AccessDenied: true);
        }
    }
}

public sealed class ProcessWatchdog : IDisposable
{
    private readonly TaskStore _store;
    private readonly Func<int, ProcessProbeResult> _probe;
    private readonly TimeSpan _interval;
    private System.Threading.Timer? _timer;
    private int _isChecking;
    private bool _disposed;

    public ProcessWatchdog(
        TaskStore store,
        TimeSpan? interval = null,
        Func<int, ProcessProbeResult>? probe = null)
    {
        _store = store;
        _interval = interval ?? TimeSpan.FromSeconds(10);
        _probe = probe ?? ProcessProbe.DefaultProbe;
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _timer ??= new System.Threading.Timer(
            _ => RunOnceSafe(),
            null,
            _interval,
            _interval);
    }

    public int RunOnce()
    {
        return _store.SweepStaleAndExitedTasks(_probe, isStartupRecovery: false);
    }

    private void RunOnceSafe()
    {
        if (Interlocked.Exchange(ref _isChecking, 1) == 1)
        {
            return;
        }

        try
        {
            RunOnce();
        }
        catch
        {
            // Keep background timer resilient
        }
        finally
        {
            Interlocked.Exchange(ref _isChecking, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Dispose();
        _timer = null;
    }
}
