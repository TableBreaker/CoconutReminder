using System.Diagnostics;
using System.IO;
using System.Text;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class AgentSessionTests
{
    private static async Task<IReadOnlyList<AgentSession>> Parse(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await OrcaCliSource.ParseAsync(stream, CancellationToken.None);
    }

    [TestMethod]
    public async Task MissingCli_ProducesNoSessionChanges()
    {
        var missing = new ProcessStartInfo(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.exe"));
        var updates = await OrcaCliSource.ReadAsync(missing, CancellationToken.None);
        Assert.AreEqual(0, updates.Count);
    }

    [TestMethod]
    public async Task LocalSnapshot_UsesStableIdsAndRepoInsteadOfBranch()
    {
        var sessions = await Parse("""
            {"ok":true,"result":{"agents":[
              {"hostId":"local","orcaSessionId":"a","kind":"chat","agent":"codex","state":"working",
               "workspace":"release","repo":"client","title":"检查资源","lastAssistantMessage":"private",
               "paneKey":"pane-1","updatedAt":12345},
              {"hostId":"local","orcaSessionId":"b","agent":"grok","state":"waiting","workspace":"effect"},
              {"hostId":"local","orcaSessionId":"c","state":"blocked"},
              {"hostId":"local","orcaSessionId":"d","state":"done"},
              {"hostId":"local","orcaSessionId":null,"state":"working"},
              {"hostId":"local","orcaSessionId":"unknown","state":"paused"},
              {"hostId":"ssh:remote","orcaSessionId":"a","state":"working"}
            ],"truncated":false,"hostScope":{"hostIds":["local"],"omittedHostIds":[]}}}
            """);

        Assert.AreEqual(4, sessions.Count);
        Assert.AreEqual(new AgentSession("orca:local:a", "client", "codex", "检查资源", AgentState.Working,
            SourceHandle: "pane-1", SourceTimestamp: 12345), sessions[0]);
        Assert.AreEqual("effect", sessions[1].Repo);
        Assert.AreEqual(AgentState.Waiting, sessions[1].State);
        Assert.AreEqual(AgentState.Waiting, sessions[2].State);
        Assert.AreEqual(AgentState.Done, sessions[3].State);
    }

    [TestMethod]
    public async Task PartialOrFailedRead_DoesNotFinishUnobservedSessions()
    {
        RepoDefinition[] repos = [];
        var agents = new AgentSessions();
        agents.Apply([new("orca:local:a", "client", "codex", null, AgentState.Working)], repos);
        var original = agents.Active.Single();
        Assert.IsFalse(agents.Apply(await Parse("""
            {"ok":false,"result":{"agents":[{"hostId":"local","orcaSessionId":"a","state":"done"}]}}
            """), repos));
        Assert.IsFalse(agents.Apply(await Parse("""{"ok":true,"result":{"agents":[],"truncated":true}}"""), repos));
        Assert.AreSame(original, agents.Active.Single());
    }

    [TestMethod]
    public void RepeatedSnapshots_DeduplicateAndPreserveTimeUntilExplicitEnd()
    {
        RepoDefinition[] repos = [];
        var agents = new AgentSessions();
        var running = new AgentSession("a", "client", "codex", "Review", AgentState.Working);
        var done = running with { State = AgentState.Done };
        Assert.IsFalse(agents.Apply([done], repos));
        Assert.IsTrue(agents.Apply([running, running], repos));
        var first = agents.Active.Single();
        var start = first.CreatedAt;
        Assert.IsNull(first.Progress);
        Assert.IsFalse(agents.Apply([running], repos));
        Assert.IsTrue(agents.Apply([running with { State = AgentState.Waiting, Title = "New" }], repos));
        Assert.AreEqual(BubbleTaskStatus.Blocked, first.Status);
        StringAssert.Contains(first.Name, "New");
        Assert.IsTrue(agents.Apply([running], repos));
        Assert.AreEqual(BubbleTaskStatus.Running, first.Status);
        Assert.AreSame(first, agents.Active.Single());
        Assert.AreEqual(start, first.CreatedAt);
        Assert.IsTrue(agents.Apply([done], repos));
        Assert.AreEqual(0, agents.Active.Count);
        Assert.IsFalse(agents.Apply([done], repos));
        Assert.IsTrue(agents.Apply([running], repos));
        Assert.AreNotEqual(first.Id, agents.Active.Single().Id);
    }

    [TestMethod]
    public async Task WorktreeAlias_WinsOverSharedRepoNameOnlyWhenConfigured()
    {
        var sessions = await Parse("""
            {"ok":true,"result":{"agents":[
              {"hostId":"local","orcaSessionId":"a","state":"working","repo":"client","worktreeId":"id::E:/work/client2/sub"},
              {"hostId":"local","orcaSessionId":"b","state":"working","repo":"client","worktreeId":"id::E:/work/scratch"}
            ]}}
            """);
        var agents = new AgentSessions();
        agents.Apply(sessions, [new() { Key = "second", Aliases = [@"E:\work\client2"] }]);
        CollectionAssert.AreEquivalent(new[] { "second", "client" }, agents.Active.Select(t => t.Repo).ToArray());
    }
}
