using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using CoconutReminder.Controls;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Path = System.Windows.Shapes.Path;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class BubbleControlTests
{
    [STATestMethod]
    public void BindTask_PreservesUnchangedVisualsAndUpdatesProgressAndStatus()
    {
        var bubble = new BubbleControl();
        var item = new TaskItem { Id = "build", Repo = "proj", Name = "first", Progress = 10 };
        bubble.BindTask(item);
        var body = (Ellipse)bubble.FindName("BubbleBody");
        var arc = (Path)bubble.FindName("ProgressArc");
        var fill = body.Fill;
        var shape = arc.Data;

        item.LastHeartbeatAt = item.LastHeartbeatAt.AddSeconds(1);
        bubble.BindTask(item);
        Assert.AreEqual(item.LastHeartbeatAt, bubble.TaskData.LastHeartbeatAt);
        Assert.AreSame(fill, body.Fill);
        Assert.AreSame(shape, arc.Data);

        item.Name = "second";
        item.Progress = 42;
        bubble.BindTask(item);
        Assert.AreSame(fill, body.Fill);
        Assert.AreNotSame(shape, arc.Data);
        Assert.AreEqual("second", ((TextBlock)bubble.FindName("NameText")).Text);
        StringAssert.StartsWith(((TextBlock)bubble.FindName("MetaText")).Text, "42%");

        item.Status = BubbleTaskStatus.Blocked;
        bubble.BindTask(item);
        Assert.AreEqual(Visibility.Collapsed, arc.Visibility);
        Assert.AreEqual(L.Get("Str_Status_Blocked"), ((TextBlock)bubble.FindName("MetaText")).Text);
    }

    [STATestMethod]
    public void Board_TracksProjectChangesAndRefreshesStylesWithoutReplacingBubbles()
    {
        WithBoard((board, store, repos) =>
        {
            var canvas = (Canvas)board.FindName("BubbleCanvas");
            store.UpsertTask(new() { Id = "build", Name = "Build", Repo = "client" });
            board.Sync("server");
            Assert.AreEqual(0, canvas.Children.Count);

            board.Upsert(store.PatchTask("build", new() { Repo = "server" })!);
            var bubble = (BubbleControl)canvas.Children[0];
            board.Upsert(store.PatchTask("build", new() { Progress = 64 })!);
            repos.UpsertRepo(new() { Key = "server", DisplayName = "后端", Color = "#778899" });
            board.RefreshStyles();
            Assert.AreEqual(1, canvas.Children.Count);
            Assert.AreSame(bubble, canvas.Children[0]);
            Assert.AreEqual(64, bubble.TaskData.Progress);
            Assert.AreEqual("后端", ((TextBlock)bubble.FindName("RepoText")).Text);

            board.Upsert(store.PatchTask("build", new() { Repo = "client" })!);
            Assert.AreEqual(0, canvas.Children.Count);
            StringAssert.Contains(((TextBlock)board.FindName("EmptyTitleText")).Text, "后端");
        });
    }

    [STATestMethod]
    public void Board_SavesPositionsForVisibleProjectOnly()
    {
        WithBoard((board, store, _) =>
        {
            board.Measure(new Size(360, 500));
            board.Arrange(new Rect(0, 0, 360, 500));
            store.UpsertTask(new() { Id = "a", Name = "A", Repo = "client" });
            store.UpsertTask(new() { Id = "b", Name = "B", Repo = "server" });
            board.Sync("client");
            board.SavePositions();

            var visible = store.GetById("a")!;
            Assert.IsTrue(visible.NormX is > 0 and < 1 && visible.NormY is > 0 and < 1);
            Assert.IsNull(store.GetById("b")!.NormX);
            board.Sync("all");
            var canvas = (Canvas)board.FindName("BubbleCanvas");
            Assert.AreEqual(2, canvas.Children.Count);
            board.Remove("a");
            Assert.AreEqual("b", ((BubbleControl)canvas.Children[0]).TaskId);
        });
    }

    private static void WithBoard(Action<BubbleBoard, TaskStore, RepoStore> test)
    {
        var directory = Directory.CreateTempSubdirectory("CoconutBoard_");
        var board = new BubbleBoard();
        try
        {
            var persistence = new PersistenceService(new DataPaths(directory.FullName));
            var repos = new RepoStore(persistence);
            var store = new TaskStore(persistence, repoStore: repos);
            board.Initialize(store, new TagStore(persistence), repos);
            test(board, store, repos);
        }
        finally
        {
            board.Stop();
            directory.Delete(recursive: true);
        }
    }
}
