using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace CoconutReminder.Services;

internal static class OrcaCliSource
{
    internal const string LocalKeyPrefix = "orca:local:";

    // Only for discovery. The plugin event has no reliable native-chat title or Orca session ID.
    internal static Task<IReadOnlyList<AgentSession>> SnapshotAsync(CancellationToken token) =>
        Task.Run(() => ReadAsync(new ProcessStartInfo("orca.exe", "agent list --environment local --json"), token), token);

    internal static async Task<IReadOnlyList<AgentSession>> ReadAsync(
        ProcessStartInfo command, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        var token = timeout.Token;
        try
        {
            command.UseShellExecute = false;
            command.CreateNoWindow = true;
            command.RedirectStandardOutput = true;
            command.RedirectStandardError = true;
            using var process = Process.Start(command)!;
            try
            {
                var read = ParseAsync(process.StandardOutput.BaseStream, token);
                var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
                await Task.WhenAll(read, drain, process.WaitForExitAsync(token)).WaitAsync(token);
                return process.ExitCode == 0 ? await read : [];
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or JsonException or InvalidOperationException)
        {
            // Orca can be absent or restarting. A later event can trigger discovery again.
            return [];
        }
    }

    // Deserialize only the fields needed by the board. In particular, skip lastAssistantMessage.
    private sealed record Response(bool Ok, Result? Result);
    private sealed record Result(Row?[]? Agents);
    private sealed record Row(string? HostId, string? OrcaSessionId, string? Repo, string? Workspace,
        string? Agent, string? Title, string? State, string? WorktreeId, string? PaneKey, long? UpdatedAt,
        string? Model, string? Effort, string? ReasoningEffort);

    internal static AgentState? ParseState(string? state) => state switch
    {
        "working" => AgentState.Working,
        "blocked" or "waiting" => AgentState.Waiting,
        "done" => AgentState.Done,
        _ => null
    };

    internal static async Task<IReadOnlyList<AgentSession>> ParseAsync(Stream stream, CancellationToken token)
    {
        var response = await JsonSerializer.DeserializeAsync<Response>(stream, JsonSerializerOptions.Web, token);
        if (response is not { Ok: true, Result.Agents: { } rows }) return [];

        var sessions = new List<AgentSession>();
        foreach (var row in rows)
        {
            if (row?.HostId != "local" || string.IsNullOrWhiteSpace(row.OrcaSessionId)) continue;
            var state = ParseState(row.State);
            if (state is null) continue;

            var agent = string.IsNullOrWhiteSpace(row.Agent) ? "Agent" : row.Agent.Trim();
            var repo = string.IsNullOrWhiteSpace(row.Repo) ? row.Workspace : row.Repo;
            // Local worktrees can have an "<id>::<absolute path>" key. Folder IDs may be opaque.
            var path = row.WorktreeId?.Split("::", 2)[^1];
            sessions.Add(new AgentSession(LocalKeyPrefix + row.OrcaSessionId, repo,
                agent, row.Title?.Trim(), state.Value, path != null && Path.IsPathFullyQualified(path) ? path : null,
                row.PaneKey, row.UpdatedAt ?? 0, row.Model, row.Effort ?? row.ReasoningEffort));
        }
        return sessions;
    }
}
