using System.Text.Json;
using CoconutReminder.Models;

namespace CoconutReminder.Services;

internal sealed record CommandResult(int ExitCode, string Output);

internal sealed class TaskCommand
{
    internal const string Help = """
        CoconutReminder.exe <command> [options] [--data-dir <path>] [--json]

          add <name> [fields]                  Create a task and return its ID
          list [--state active|archived|all] [--repo <project>] [--kind <tag>]
          update <id> [--name <name>] [fields]
          suspend <id> | resume <id>
          done <id> | fail <id> | cancel <id>  [--detail <text>]

        Fields for add and update
          --repo <project>  --kind <tag>  --url <http(s) link>  --detail <text>
          --status running|blocked|queued  --progress <0..100>

        List defaults to active tasks. Changes require an active task ID.
        Use --json for a task object or a list of task objects.
        PowerShell: append | Out-Host or | ConvertFrom-Json to wait for the result.
        """;

    private readonly string _verb;
    private readonly PatchTaskRequest _fields = new();
    private string _target = "";
    private string _state = "active";
    private bool _json;

    private TaskCommand(string verb) => _verb = verb;

    internal static TaskCommand Parse(string[] args)
    {
        if (args.Length == 0 || args.Any(arg => arg is null))
            throw new ArgumentException("A command is required. Use --help for usage.");

        var verb = args[0].ToLowerInvariant();
        var command = new TaskCommand(verb);
        var fields = command._fields;
        switch (verb)
        {
            case "add" or "update" or "list": break;
            case "suspend" or "resume": fields.IsSuspended = verb == "suspend"; break;
            case "done": fields.Status = "done"; break;
            case "fail": fields.Status = "failed"; break;
            case "cancel": fields.Status = "cancelled"; break;
            default: throw new ArgumentException($"Unknown command '{verb}'. Use --help for usage.");
        }

        bool edit = verb is "add" or "update";
        var seen = new HashSet<string>();
        for (int i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith('-'))
            {
                if (verb == "list" || command._target.Length != 0 || string.IsNullOrWhiteSpace(arg))
                    throw new ArgumentException($"Unexpected argument '{arg}' for {verb}.");
                command._target = arg.Trim();
                continue;
            }

            var option = arg.ToLowerInvariant();
            if (!seen.Add(option)) throw new ArgumentException($"Repeated option '{arg}'.");
            if (option == "--json")
            {
                command._json = true;
                continue;
            }
            if (++i == args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Expected a value for '{arg}'.");
            var value = args[i].Trim();
            if (value.Length == 0 && !(verb == "update" && option is "--url" or "--detail"))
                throw new ArgumentException($"Expected a non-empty value for '{arg}'.");

            switch (option)
            {
                case "--name" when verb == "update": fields.Name = value; break;
                case "--repo" when edit || verb == "list": fields.Repo = value; break;
                case "--kind" when edit || verb == "list": fields.Kind = value; break;
                case "--detail" when edit || verb is "done" or "fail" or "cancel": fields.Detail = value; break;
                case "--url" when edit:
                    if (value.Length > 0 && !TaskKindNormalizer.TryGetSafeHttpUrl(value, out _))
                        throw new ArgumentException("--url requires an absolute HTTP or HTTPS URL.");
                    fields.Url = value;
                    break;
                case "--progress" when edit:
                    if (!int.TryParse(value, out int progress) || progress is < 0 or > 100)
                        throw new ArgumentException("--progress requires an integer from 0 to 100.");
                    fields.Progress = progress;
                    break;
                case "--status" when edit:
                    fields.Status = value.ToLowerInvariant();
                    if (fields.Status is not ("running" or "blocked" or "queued"))
                        throw new ArgumentException("--status must be running, blocked or queued.");
                    break;
                case "--state" when verb == "list":
                    command._state = value.ToLowerInvariant();
                    if (command._state is not ("active" or "archived" or "all"))
                        throw new ArgumentException("--state must be active, archived or all.");
                    break;
                default: throw new ArgumentException($"Unknown option '{arg}' for {verb}.");
            }
        }

        if (verb != "list" && command._target.Length == 0)
            throw new ArgumentException(verb == "add" ? "Task name is required." : "Task ID is required.");
        if (verb == "update" && seen.Count == (command._json ? 1 : 0))
            throw new ArgumentException("Specify at least one field to update.");
        return command;
    }

    internal CommandResult Execute(TaskStore store)
    {
        if (_verb == "list")
        {
            var items = store.GetTasks(_state, _fields.Repo, _fields.Kind);
            return new(0, _json ? JsonSerializer.Serialize(items) :
                items.Count == 0 ? "No matching tasks." : string.Join(Environment.NewLine, items.Select(Format)));
        }

        var item = _verb == "add"
            ? store.UpsertTask(new CreateOrUpsertTaskRequest
            {
                Name = _target, Source = "cli", Repo = _fields.Repo, Kind = _fields.Kind,
                Url = _fields.Url, Detail = _fields.Detail, Status = _fields.Status, Progress = _fields.Progress
            })
            : store.PatchActiveTask(_target, _fields);
        if (item is null) return new(1, $"No active task with ID '{_target}'.");
        return new(0, _json ? JsonSerializer.Serialize(item) : Format(item));
    }

    private static string Format(TaskItem task)
    {
        var status = task.Status.ToStatusString();
        if (task.IsSuspended) status += " (suspended)";
        if (task.Progress is int progress) status += $" {progress}%";
        return $"{task.Id}\t{status}\t{task.Repo}\t{task.Name}".ReplaceLineEndings(" ");
    }
}
