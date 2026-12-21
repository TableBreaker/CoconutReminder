using CoconutReminder.Models;

namespace CoconutReminder.Controls;

internal sealed record ProjectFilters(IReadOnlyList<string> Keys, Dictionary<string, int> Counts,
    Dictionary<string, string> ProjectsByTask, string Selection)
{
    public static ProjectFilters Build(IEnumerable<RepoDefinition> pinned, IEnumerable<TaskItem> active, string selected)
    {
        var keys = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var projectsByTask = new Dictionary<string, string>();
        foreach (var repo in pinned)
            if (counts.TryAdd(repo.Key, 0)) keys.Add(repo.Key);

        foreach (var item in active)
        {
            projectsByTask[item.Id] = item.Repo;
            if (counts.TryAdd(item.Repo, 1)) keys.Add(item.Repo);
            else counts[item.Repo]++;
        }

        return new(keys, counts, projectsByTask, counts.ContainsKey(selected) ? selected : "all");
    }
}
