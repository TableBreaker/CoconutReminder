using System.IO;
using Microsoft.Data.Sqlite;

namespace CoconutReminder.Services;

// Orca's native chats store the selected model and effort separately from the status feed.
// The local schema is optional. Only look up a session already identified by the local CLI.
internal sealed class OrcaSessionMetadata
{
    private readonly string _path;

    internal OrcaSessionMetadata(string? path = null)
    {
        var profile = Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH");
        if (string.IsNullOrWhiteSpace(profile))
            profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "orca");
        _path = path ?? Path.Combine(profile, "agent-session-domain.db");
    }

    internal AgentSession Read(AgentSession session)
    {
        if (session.State == AgentState.Done ||
            !session.Key.StartsWith(OrcaCliSource.LocalKeyPrefix, StringComparison.Ordinal) ||
            !File.Exists(_path)) return session;

        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _path,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
                DefaultTimeout = 1
            }.ToString());
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT json_extract(record_json, '$.conversationName'),
                       json_extract(record_json, '$.options.model'),
                       json_extract(record_json, '$.options.effort')
                FROM agent_session_records
                WHERE session_id = $id AND json_extract(record_json, '$.provider') = $agent
                """;
            query.Parameters.AddWithValue("$id", session.Key[OrcaCliSource.LocalKeyPrefix.Length..]);
            query.Parameters.AddWithValue("$agent", session.Agent);
            using var row = query.ExecuteReader();
            if (!row.Read()) return session;

            string? Text(int i) => row.GetValue(i) is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
            return session with
            {
                Title = Text(0) ?? session.Title,
                Model = Text(1) ?? session.Model,
                Effort = Text(2) ?? session.Effort
            };
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException
                                   or TypeInitializationException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Missing, busy or incompatible local store: the normal status feed still works.
            return session;
        }
    }
}
