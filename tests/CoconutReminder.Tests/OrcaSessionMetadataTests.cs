using System.IO;
using System.Text.Json;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class OrcaSessionMetadataTests
{
    private static readonly AgentSession Chat = new("orca:local:one", "project", "codex", "First prompt", AgentState.Working);

    [TestMethod]
    public void Read_UsesOnlyMatchingLocalSessionAndDoesNotModifyOrCreateFiles()
    {
        var temp = Directory.CreateTempSubdirectory("CoconutOptions_");
        try
        {
            var path = Path.Combine(temp.FullName, "sessions.db");
            var reader = new OrcaSessionMetadata(path);
            Assert.AreEqual(Chat, reader.Read(Chat));
            Assert.IsFalse(File.Exists(path));

            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                db.Open();
                using var query = db.CreateCommand();
                query.CommandText = """
                    CREATE TABLE agent_session_records (session_id TEXT PRIMARY KEY, record_json TEXT);
                    INSERT INTO agent_session_records VALUES
                      ('one','{"provider":"codex","conversationName":"Short title","options":{"model":"gpt-5.4","effort":"xhigh"}}'),
                      ('two','{"provider":"grok","options":{"model":"gemini-3.1-pro","effort":"medium"}}'),
                      ('three','{"provider":"grok","options":{}}'),
                      ('invalid','not valid JSON');
                    """;
                query.ExecuteNonQuery();
            }

            var before = File.ReadAllBytes(path);
            Assert.AreEqual(Chat with { Title = "Short title", Model = "gpt-5.4", Effort = "xhigh" }, reader.Read(Chat));
            var grok = Chat with { Key = "orca:local:two", Agent = "grok" };
            Assert.AreEqual(grok with { Model = "gemini-3.1-pro", Effort = "medium" }, reader.Read(grok));
            foreach (var unmatched in new[]
            {
                Chat with { Agent = "grok" }, Chat with { Key = "orca:remote:one" },
                Chat with { Key = "orca:local:missing" }, Chat with { Key = "orca:local:invalid" },
                Chat with { State = AgentState.Done }, grok with { Key = "orca:local:three" }
            })
                Assert.AreEqual(unmatched, reader.Read(unmatched));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.AreEqual(1, temp.GetFiles().Length);
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void ModelOnlyChange_UpdatesOneTransientBubbleAndPreservesItsTimer()
    {
        var sessions = new AgentSessions();
        Assert.IsTrue(sessions.Apply([Chat], []));
        var item = sessions.Active.Single();
        var start = item.CreatedAt;
        Assert.AreEqual(Chat.Title, item.Name);
        Assert.AreEqual("codex", item.Agent!.Harness);

        var model = Chat with { Model = "gpt-5.4", Effort = "high" };
        Assert.IsTrue(sessions.Apply([model], []));
        Assert.IsFalse(sessions.Apply([model], []));
        Assert.IsTrue(sessions.Apply([model with { Effort = "xhigh" }], []));
        Assert.AreSame(item, sessions.Active.Single());
        Assert.AreEqual(start, item.CreatedAt);
        Assert.AreEqual(new AgentInfo("codex", "gpt-5.4", "xhigh"), item.Clone().Agent);
        Assert.IsFalse(JsonSerializer.Serialize(item).Contains("gpt-5.4"));
        Assert.IsTrue(sessions.Apply([Chat], []));
        Assert.IsNull(item.Agent.Model);
        Assert.IsNull(item.Agent.Effort);
    }
}
