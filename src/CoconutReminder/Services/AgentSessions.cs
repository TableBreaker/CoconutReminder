using CoconutReminder.Models;

namespace CoconutReminder.Services;

// Sources may publish a batch from a poll or one change from a Harness hook.
// A missing row is not a completion signal.
internal interface IAgentSource
{
    IAsyncEnumerable<IReadOnlyList<AgentSession>> WatchAsync(CancellationToken cancellationToken);
}

internal enum AgentState { Working, Waiting, Done }
internal sealed record AgentSession(string Key, string? Repo, string Agent, string? Title, AgentState State,
    string? WorkingDirectory = null, string? SourceHandle = null, long SourceTimestamp = 0,
    string? Model = null, string? Effort = null);

// Only the board sees these transient items. They never enter TaskStore or its archive.
internal sealed class AgentSessions
{
    private readonly Dictionary<string, TaskItem> _active = new();
    public IReadOnlyCollection<TaskItem> Active => _active.Values;

    public bool Apply(IReadOnlyList<AgentSession> sessions, IReadOnlyList<RepoDefinition> repos)
    {
        bool changed = false;
        foreach (var session in sessions)
        {
            if (session.State == AgentState.Done)
            {
                changed |= _active.Remove(session.Key);
                continue;
            }

            var repo = RepoNormalizer.Normalize(session.Repo, repos);
            if (session.WorkingDirectory is { } path && repos.Count > 0)
            {
                var byPath = RepoNormalizer.Normalize(path, repos);
                if (repos.Any(r => r.Key.Equals(byPath, StringComparison.OrdinalIgnoreCase))) repo = byPath;
            }
            var name = string.IsNullOrWhiteSpace(session.Title) ? session.Agent : session.Title.Trim();
            var info = new AgentInfo(session.Agent, session.Model, session.Effort);
            var status = session.State == AgentState.Waiting
                ? BubbleTaskStatus.Blocked : BubbleTaskStatus.Running;

            if (!_active.TryGetValue(session.Key, out var item))
            {
                item = new TaskItem { Id = $"agent_{Guid.NewGuid():N}" };
                _active.Add(session.Key, item);
            }
            else if (item.Repo == repo && item.Name == name && item.Status == status && item.Agent == info)
            {
                continue;
            }

            item.Repo = repo;
            item.Name = name;
            item.Source = session.Agent;
            item.Agent = info;
            item.Status = status;
            item.UpdatedAt = DateTimeOffset.UtcNow;
            changed = true;
        }
        return changed;
    }
}
