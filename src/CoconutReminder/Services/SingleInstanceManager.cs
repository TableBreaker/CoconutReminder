using System.Security.Cryptography;
using System.Text;

namespace CoconutReminder.Services;

public sealed class SingleInstanceManager : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _listenerThread;
    private bool _disposed;

    public bool IsPrimaryInstance { get; }

    public SingleInstanceManager(string scopeKey)
    {
        var hash = ComputeShortHash(scopeKey);
        var mutexName = $@"Local\CoconutReminder_SingleInstance_Mutex_{hash}";
        var eventName = $@"Local\CoconutReminder_SingleInstance_Activate_{hash}";

        _mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        IsPrimaryInstance = createdNew;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
    }

    public void SignalPrimaryInstance()
    {
        try
        {
            _activateEvent.Set();
        }
        catch
        {
            // ignore
        }
    }

    public void StartListening(Action onActivateRequested)
    {
        if (!IsPrimaryInstance || _listenerThread is not null)
        {
            return;
        }

        _listenerThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _activateEvent, _cts.Token.WaitHandle };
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
        try { _activateEvent.Dispose(); } catch { }

        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        try { _mutex.Dispose(); } catch { }
        _cts.Dispose();
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input.ToLowerInvariant()));
        return Convert.ToHexString(bytes)[..12];
    }
}
