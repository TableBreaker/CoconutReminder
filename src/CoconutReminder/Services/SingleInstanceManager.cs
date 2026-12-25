using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CoconutReminder.Services;

public sealed class SingleInstanceManager : IDisposable
{
    private readonly List<Mutex> _owned = [];
    private readonly EventWaitHandle? _activateEvent;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _listenerThread;
    private bool _disposed;

    public bool IsPrimaryInstance { get; }
    internal string CommandPipeName { get; }

    public SingleInstanceManager(string scopeKey, bool forCommand = false)
    {
        var hash = ComputeShortHash(Path.TrimEndingDirectorySeparator(scopeKey));
        CommandPipeName = $"CoconutReminder.Tasks.v1.{hash}";

        // Scheduled commands and the desktop can run in different Windows sessions.
        // Also honor the session-local mutex held by versions without CLI support.
        try
        {
            foreach (var scope in new[] { "Global", "Local" })
            {
                var eventName = $@"{scope}\CoconutReminder_SingleInstance_Activate_{hash}";
                if (!TryAcquire($@"{scope}\CoconutReminder_SingleInstance_Mutex_{hash}", eventName, out var owner))
                {
                    _activateEvent = owner;
                    if (scope == "Local" && forCommand)
                        throw new InvalidOperationException("Exit the older CoconutReminder from the tray before using the CLI.");
                    return;
                }
            }
            IsPrimaryInstance = true;
            if (!forCommand)
                _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset,
                    $@"Global\CoconutReminder_SingleInstance_Activate_{hash}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool TryAcquire(string mutexName, string eventName, out EventWaitHandle? owner)
    {
        // Only a board owns an activation event. A short-lived command owns just
        // the mutex, so other commands and board launches wait for its disk write.
        owner = null;
        var mutex = new Mutex(false, mutexName);
        var deadline = Environment.TickCount64 + 10000;
        try
        {
            if (!mutex.WaitOne(0))
            {
                do
                {
                    if (EventWaitHandle.TryOpenExisting(eventName, out owner))
                    {
                        mutex.Dispose();
                        return false;
                    }
                    if (Environment.TickCount64 >= deadline)
                        throw new TimeoutException("Timed out waiting for the task data directory.");
                }
                while (!mutex.WaitOne(25));
            }
        }
        catch (AbandonedMutexException) { } // The previous owner exited. We now hold the mutex.
        catch
        {
            mutex.Dispose();
            throw;
        }
        _owned.Add(mutex);
        return true;
    }

    public void SignalPrimaryInstance()
    {
        try
        {
            _activateEvent?.Set();
        }
        catch
        {
            // ignore
        }
    }

    public void StartListening(Action onActivateRequested)
    {
        if (!IsPrimaryInstance || _activateEvent is null || _listenerThread is not null)
        {
            return;
        }

        var handles = new WaitHandle[] { _activateEvent, _cts.Token.WaitHandle };
        _listenerThread = new Thread(() =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (idx == 0)
                    {
                        onActivateRequested();
                    }
                    else
                    {
                        break;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    Thread.Sleep(200);
                }
            }
        })
        {
            IsBackground = true,
            Name = "CoconutReminder.SingleInstanceListener"
        };
        _listenerThread.Start();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _cts.Cancel(); } catch { }
        if (_listenerThread != Thread.CurrentThread) _listenerThread?.Join(1000);
        try { _activateEvent?.Dispose(); } catch { }

        foreach (var mutex in _owned.AsEnumerable().Reverse())
        {
            try { mutex.ReleaseMutex(); } catch { }
            mutex.Dispose();
        }
        _cts.Dispose();
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input.ToLowerInvariant()));
        return Convert.ToHexString(bytes)[..12];
    }
}
