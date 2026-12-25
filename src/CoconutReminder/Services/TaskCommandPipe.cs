using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace CoconutReminder.Services;

// One request per connection. Only command arguments cross the pipe. The owner
// chooses the data directory and revalidates all options against the command grammar.
internal sealed class TaskCommandPipe : IAsyncDisposable
{
    private const int MaxRequestBytes = 256 * 1024;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listener;

    internal TaskCommandPipe(string name, TaskStore store) =>
        _listener = Task.Run(() => ListenAsync(name, store, _stop.Token));

    internal static async Task<CommandResult> SendAsync(string name, string[] args)
    {
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await client.ConnectAsync(5000).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            return new(1, "The running board did not accept commands. Restart it with the current version.");
        }

        // Never retry after sending: the board may already have committed a change.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(args);
        if (bytes.Length > MaxRequestBytes) return new(2, "Command is too long.");
        try
        {
            await client.WriteAsync(BitConverter.GetBytes(bytes.Length), token).ConfigureAwait(false);
            await client.WriteAsync(bytes, token).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<CommandResult>(client, cancellationToken: token).ConfigureAwait(false)
                   ?? throw new IOException("No response from the board.");
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonException)
        {
            return new(1, "Lost the response from the board. Check 'list --state all' before retrying.");
        }
    }

    private static async Task ListenAsync(string name, TaskStore store, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var token = timeout.Token;
                var header = new byte[sizeof(int)];
                await pipe.ReadExactlyAsync(header, token);
                int length = BitConverter.ToInt32(header);
                if (length is <= 0 or > MaxRequestBytes) continue;
                var payload = new byte[length];
                await pipe.ReadExactlyAsync(payload, token);
                token.ThrowIfCancellationRequested();
                CommandResult response;
                try
                {
                    var args = JsonSerializer.Deserialize<string[]>(payload) ?? [];
                    response = TaskCommand.Parse(args).Execute(store);
                }
                catch (Exception ex) when (ex is ArgumentException or JsonException)
                {
                    response = new(2, ex.Message);
                }
                catch (Exception ex) { response = new(1, ex.Message); }
                // Finish acknowledging accepted changes even if shutdown has started.
                using var reply = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await JsonSerializer.SerializeAsync(pipe, response, cancellationToken: reply.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Command pipe unavailable: {0}", ex.Message);
                await Task.Delay(100, stop);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await _listener.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
