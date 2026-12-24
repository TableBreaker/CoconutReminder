using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace CoconutReminder.Services;

internal sealed class OrcaPluginSource : IAgentSource
{
    private const string PipeName = "CoconutReminder.Orca.v1";
    private readonly string _pipeName;
    private readonly Func<CancellationToken, Task<IReadOnlyList<AgentSession>>> _snapshot;
    private readonly Func<AgentSession, AgentSession>? _readMetadata;
    private readonly Dictionary<string, long> _nextMetadataRead = new();
    private readonly Dictionary<string, AgentSession> _panes = new();
    private readonly Dictionary<string, long> _unresolved = new();

    public OrcaPluginSource() : this(PipeName, OrcaCliSource.SnapshotAsync, new OrcaSessionMetadata().Read) { }

    internal OrcaPluginSource(string pipeName, Func<CancellationToken, Task<IReadOnlyList<AgentSession>>> snapshot,
        Func<AgentSession, AgentSession>? readMetadata = null)
    {
        _pipeName = pipeName;
        _snapshot = snapshot;
        _readMetadata = readMetadata;
    }

    public async IAsyncEnumerable<IReadOnlyList<AgentSession>> WatchAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        bool first = true;
        while (!cancellationToken.IsCancellationRequested)
        {
            using var pipe = OpenPipe();
            if (pipe is null)
            {
                // A second data-directory instance can run while the main board owns the pipe.
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                continue;
            }

            var connection = pipe.WaitForConnectionAsync(cancellationToken);
            if (first) yield return await DiscoverAsync(cancellationToken);
            try { await connection; }
            catch (IOException) { continue; }

            // An Orca worker may stop when idle. Reconcile once after a reconnect.
            if (!first) yield return await DiscoverAsync(cancellationToken);
            first = false;

            using var reader = new StreamReader(pipe);
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try { line = await reader.ReadLineAsync(cancellationToken); }
                catch (IOException) { break; }
                if (line is null) break;
                var changes = await HandleAsync(line, cancellationToken);
                if (changes.Count != 0) yield return changes;
            }
        }
    }

    private NamedPipeServerStream? OpenPipe()
    {
        try
        {
            // Node opens net.Socket for both reading and writing, even for one-way events.
            return new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task<IReadOnlyList<AgentSession>> DiscoverAsync(CancellationToken token, StatusChange? trigger = null)
    {
        var sessions = await _snapshot(token);
        var changes = new List<AgentSession>();
        foreach (var row in sessions)
        {
            var pane = row.SourceHandle;
            if (string.IsNullOrWhiteSpace(pane)) continue;
            // The event that discovered a new pane may be newer than the returned row.
            var session = trigger?.PaneKey == pane && trigger.ReceivedAt > row.SourceTimestamp &&
                          OrcaCliSource.ParseState(trigger.State) is { } state
                ? row with { State = state, SourceTimestamp = trigger.ReceivedAt }
                : row;
            if (_panes.TryGetValue(pane, out var previous))
            {
                if (session.SourceTimestamp < previous.SourceTimestamp) continue;
                if (previous.Key != session.Key)
                {
                    _nextMetadataRead.Remove(previous.Key);
                    changes.Add(previous with { State = AgentState.Done });
                }
            }
            _panes[pane] = session;
            _unresolved.Remove(pane);
            changes.Add(await WithMetadataAsync(session, token));
        }
        return changes;
    }

    private sealed record StatusChange(string? PaneKey, string? State, long ReceivedAt);

    private async Task<AgentSession> WithMetadataAsync(AgentSession session, CancellationToken token)
    {
        if (_readMetadata is null) return session;
        if (session.State == AgentState.Done)
        {
            _nextMetadataRead.Remove(session.Key);
            return session;
        }

        // Re-read on transitions, or occasionally on an existing event for a renamed chat.
        // Keep the raw snapshot in _panes so a new turn never inherits a previous model.
        _nextMetadataRead[session.Key] = Environment.TickCount64 + 15000;
        return await Task.Run(() => _readMetadata(session), token);
    }

    private async Task<IReadOnlyList<AgentSession>> HandleAsync(string line, CancellationToken token)
    {
        StatusChange? change;
        try { change = JsonSerializer.Deserialize<StatusChange>(line, JsonSerializerOptions.Web); }
        catch (JsonException) { return []; }
        if (change is null || string.IsNullOrWhiteSpace(change.PaneKey) || change.ReceivedAt <= 0 ||
            OrcaCliSource.ParseState(change.State) is not { } state) return [];

        // An event can only affect a session identified by the local Orca snapshot.
        if (!_panes.TryGetValue(change.PaneKey, out var previous))
        {
            if (state == AgentState.Done) return [];
            // A remote or not-yet-listed pane may emit many events for the same turn.
            long now = Environment.TickCount64;
            if (_unresolved.TryGetValue(change.PaneKey, out var until) && now < until) return [];
            if (_unresolved.Count >= 128) _unresolved.Clear();
            _unresolved[change.PaneKey] = now + 5000;
            return await DiscoverAsync(token, change);
        }

        if (change.ReceivedAt < previous.SourceTimestamp) return [];
        var updated = previous with { State = state, SourceTimestamp = change.ReceivedAt };
        _panes[change.PaneKey] = updated;
        if (previous.State == state && (!_nextMetadataRead.TryGetValue(updated.Key, out long due)
                                        || Environment.TickCount64 < due)) return [];
        return [await WithMetadataAsync(updated, token)];
    }
}
