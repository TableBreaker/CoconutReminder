using System.IO.Pipes;
using System.Text;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class OrcaPluginSourceTests
{
    private static readonly AgentSession Chat =
        new("orca:local:one", "client", "codex", "Review", AgentState.Working, SourceHandle: "pane-1");

    [TestMethod]
    public async Task KnownPane_UpdatesWithoutCliAndIgnoresOldDuplicateOrMalformedEvents()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var name = $"coconut-test-{Guid.NewGuid():N}";
        int calls = 0;
        var source = new OrcaPluginSource(name, _ =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<AgentSession>>([Chat]);
        });

        await using var batches = source.WatchAsync(stop.Token).GetAsyncEnumerator();
        Assert.IsTrue(await batches.MoveNextAsync());
        Assert.AreEqual(Chat, batches.Current.Single());
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var listening = batches.MoveNextAsync().AsTask();
        await client.ConnectAsync(stop.Token);
        var messages = """
            malformed
            {"paneKey":"pane-1","state":"unknown","receivedAt":10}
            {"paneKey":"pane-1","state":"waiting","receivedAt":20}
            {"paneKey":"pane-1","state":"blocked","receivedAt":21}
            {"paneKey":"pane-1","state":"done","receivedAt":12}
            {"paneKey":"pane-1","state":"working","receivedAt":22}
            {"paneKey":"pane-1","state":"done","receivedAt":23}
            """;
        await client.WriteAsync(Encoding.UTF8.GetBytes(messages + "\n"), stop.Token);
        Assert.IsTrue(await listening);
        Assert.AreEqual(Chat with { State = AgentState.Waiting, SourceTimestamp = 20 }, batches.Current.Single());
        foreach (var (state, time) in new[] { (AgentState.Working, 22), (AgentState.Done, 23) })
        {
            Assert.IsTrue(await batches.MoveNextAsync());
            Assert.AreEqual(Chat with { State = state, SourceTimestamp = time }, batches.Current.Single());
        }
        Assert.AreEqual(1, calls);
        var pending = batches.MoveNextAsync().AsTask();
        stop.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () => await pending);
    }

    [TestMethod]
    public async Task Metadata_ComesFromLocalOptionsAndRefreshesOnTheNextTurn()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var name = $"coconut-test-{Guid.NewGuid():N}";
        int reads = 0;
        var source = new OrcaPluginSource(name, _ => Task.FromResult<IReadOnlyList<AgentSession>>([Chat]),
            session => ++reads == 1 ? session with { Model = "gpt-5.4", Effort = "high" } : session);
        await using var batches = source.WatchAsync(stop.Token).GetAsyncEnumerator();
        Assert.IsTrue(await batches.MoveNextAsync());
        Assert.AreEqual("gpt-5.4", batches.Current.Single().Model);

        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var listening = batches.MoveNextAsync().AsTask();
        await client.ConnectAsync(stop.Token);
        var messages = """
            {"paneKey":"pane-1","state":"working","receivedAt":1}
            {"paneKey":"pane-1","state":"done","receivedAt":2}
            {"paneKey":"pane-1","state":"working","receivedAt":3,"model":"untrusted"}
            """;
        await client.WriteAsync(Encoding.UTF8.GetBytes(messages + "\n"), stop.Token);
        Assert.IsTrue(await listening);
        Assert.AreEqual(AgentState.Done, batches.Current.Single().State);
        Assert.AreEqual(1, reads);
        Assert.IsTrue(await batches.MoveNextAsync());
        Assert.AreEqual(Chat with { SourceTimestamp = 3 }, batches.Current.Single());
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public async Task NewPaneAndReconnect_DiscoverMetadataFromLocalSnapshotOnly()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var name = $"coconut-test-{Guid.NewGuid():N}";
        int calls = 0;
        var other = new AgentSession("orca:local:two", "client", "grok", "资源", AgentState.Working, SourceHandle: "pane-2");
        var source = new OrcaPluginSource(name, _ => Task.FromResult<IReadOnlyList<AgentSession>>(
            ++calls == 1 ? [Chat] : [Chat, other]));

        await using var batches = source.WatchAsync(stop.Token).GetAsyncEnumerator();
        Assert.IsTrue(await batches.MoveNextAsync());
        using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            var listening = batches.MoveNextAsync().AsTask();
            await client.ConnectAsync(stop.Token);
            var message = """{"paneKey":"pane-2","state":"waiting","receivedAt":30,"title":"untrusted"}""";
            await client.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"), stop.Token);
            Assert.IsTrue(await listening);
            Assert.AreEqual(other with { State = AgentState.Waiting, SourceTimestamp = 30 }, batches.Current.Last());
            Assert.AreEqual(2, calls);
        }

        var reconnect = batches.MoveNextAsync().AsTask();
        using var next = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await next.ConnectAsync(stop.Token);
        Assert.IsTrue(await reconnect);
        Assert.AreEqual(3, calls);
        Assert.IsFalse(batches.Current.Any(session => session.Key == other.Key));
        var done = batches.MoveNextAsync().AsTask();
        await next.WriteAsync(Encoding.UTF8.GetBytes("""{"paneKey":"pane-2","state":"done","receivedAt":40}""" + "\n"), stop.Token);
        Assert.IsTrue(await done);
        Assert.AreEqual(other with { State = AgentState.Done, SourceTimestamp = 40 }, batches.Current.Single());
        Assert.AreEqual(3, calls);
    }

    [TestMethod]
    public async Task UnlistedPane_CannotCreateTasksOrCauseRepeatedLookups()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var name = $"coconut-test-{Guid.NewGuid():N}";
        int calls = 0;
        var source = new OrcaPluginSource(name, _ =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<AgentSession>>([Chat]);
        });
        await using var batches = source.WatchAsync(stop.Token).GetAsyncEnumerator();
        Assert.IsTrue(await batches.MoveNextAsync());
        var listening = batches.MoveNextAsync().AsTask();
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(stop.Token);
        var messages = """
            {"paneKey":"remote","state":"working","receivedAt":1}
            {"paneKey":"remote","state":"working","receivedAt":2}
            {"paneKey":"pane-1","state":"done","receivedAt":3}
            """;
        await client.WriteAsync(Encoding.UTF8.GetBytes(messages + "\n"), stop.Token);
        Assert.IsTrue(await listening);
        Assert.AreEqual(Chat, batches.Current.Single());
        Assert.IsTrue(await batches.MoveNextAsync());
        Assert.AreEqual(AgentState.Done, batches.Current.Single().State);
        Assert.AreEqual(2, calls);
    }
}
