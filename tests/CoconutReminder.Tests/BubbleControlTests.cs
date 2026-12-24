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
    public void Suspend_HidesAnimatedRingsAndRestoresLatestProgressAndTag()
    {
        var tag = TagColorHelper.DeriveVisualStyle("mr_merge", "MR", "#C97E6D", highlightRing: true);
        var bubble = new BubbleControl(_ => tag);
        var item = new TaskItem { Id = "mr", Name = "MR !1284：背包排序", Kind = "mr_merge" };
        bubble.BindTask(item);
        var arc = (Path)bubble.FindName("ProgressArc");
        var shape = arc.Data;
        var rotation = (System.Windows.Media.RotateTransform)bubble.FindName("ArcRotate");
        var meta = (TextBlock)bubble.FindName("MetaText");
        var elapsed = meta.Text;
        Assert.AreEqual(Visibility.Visible, ((Ellipse)bubble.FindName("TagDoubleRing")).Visibility);

        item.IsSuspended = true;
        bubble.BindTask(item);
        bubble.SetDiameter(64.1);
        bubble.SetDiameter(BubblePhysicsEngine.SuspendedDiameter);
        bubble.UpdateFrameAnimation(0.1, 1, DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.AreEqual(64d, bubble.Diameter);
        Assert.AreEqual(0d, rotation.Angle);
        Assert.AreEqual(Visibility.Visible, ((StackPanel)bubble.FindName("SuspendedContent")).Visibility);
        Assert.AreEqual("!1284", ((TextBlock)bubble.FindName("SuspendedNumber")).Text);
        Assert.AreEqual("背包排序", ((TextBlock)bubble.FindName("SuspendedName")).Text);
        foreach (var element in new[] { "ActiveContent", "TrackRing", "ProgressArc", "GlowRing", "BlockedRing", "TagDoubleRing", "TagGlowRing" })
        {
            Assert.AreEqual(Visibility.Collapsed, ((UIElement)bubble.FindName(element)).Visibility, element);
        }

        item.Progress = 78;
        bubble.BindTask(item);
        Assert.AreSame(shape, arc.Data);
        Assert.AreEqual(elapsed, meta.Text);

        item.IsSuspended = false;
        bubble.BindTask(item);
        bubble.SetDiameter(132);
        Assert.AreEqual(Visibility.Collapsed, ((StackPanel)bubble.FindName("SuspendedContent")).Visibility);
        Assert.AreEqual(Visibility.Visible, ((Grid)bubble.FindName("ActiveContent")).Visibility);
        Assert.AreEqual(Visibility.Visible, ((Ellipse)bubble.FindName("TagDoubleRing")).Visibility);
        Assert.AreEqual(Visibility.Visible, arc.Visibility);
        Assert.AreNotSame(shape, arc.Data);
        Assert.AreEqual(item.Name, ((TextBlock)bubble.FindName("NameText")).Text);
        StringAssert.StartsWith(meta.Text, "78%");
    }

    [STATestMethod]
    public void Suspended_RefreshesLinkTitleAndProjectColorAndCanArchiveDirectly()
    {
        var theme = RepoPalette.FromHex("repo", "Project", "#7E93A6");
        var bubble = new BubbleControl(repoThemeResolver: _ => theme);
        var item = new TaskItem { Id = "review", Name = "检查\r\n单元测试运行情况", Status = BubbleTaskStatus.Blocked, IsSuspended = true };
        bubble.BindTask(item);
        bubble.SetDiameter(64);
        bubble.Measure(new Size(64, 64));
        bubble.Arrange(new Rect(0, 0, 64, 64));
        var name = (TextBlock)bubble.FindName("SuspendedName");
        var number = (TextBlock)bubble.FindName("SuspendedNumber");
        Assert.AreEqual("检查 单元测试运行情况", name.Text);
        Assert.IsTrue(name.ActualWidth > 0 && name.ActualWidth <= bubble.Diameter - 10);
        Assert.AreEqual(TextTrimming.CharacterEllipsis, name.TextTrimming);
        Assert.AreEqual(Visibility.Collapsed, number.Visibility);
        Assert.AreEqual(Visibility.Collapsed, ((Ellipse)bubble.FindName("BlockedRing")).Visibility);

        item.Url = "https://example.com/org/app/-/merge_requests/42/diffs?view=inline";
        bubble.BindTask(item);
        Assert.AreEqual(Visibility.Visible, number.Visibility);
        Assert.AreEqual("!42", number.Text);
        item.Name = "!42 登录校验";
        bubble.BindTask(item);
        Assert.AreEqual("登录校验", name.Text);
        item.Url = null;
        item.Name = "地图烘焙";
        bubble.BindTask(item);
        Assert.AreEqual("地图烘焙", name.Text);
        Assert.AreEqual(Visibility.Collapsed, number.Visibility);

        theme = RepoPalette.FromHex("repo", "Project", "#849B85");
        bubble.RefreshVisual();
        Assert.AreEqual(theme.TextColor, ((System.Windows.Media.SolidColorBrush)((Path)bubble.FindName("PauseIcon")).Fill).Color);
        bubble.EnterArchivingVisual(BubbleTaskStatus.Done);
        Assert.AreEqual(Visibility.Collapsed, ((StackPanel)bubble.FindName("SuspendedContent")).Visibility);
        Assert.AreEqual(Visibility.Visible, ((StackPanel)bubble.FindName("ArchiveOverlay")).Visibility);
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
    public void SuspendedHover_InSmallWindowKeepsCenterAndActionsAccessible()
    {
        WithBoard((board, store, _) =>
        {
            const double width = 328, height = 312;
            board.Measure(new Size(width, height));
            board.Arrange(new Rect(0, 0, width, height));
            store.UpsertTask(new()
            {
                Id = "mr", Name = "!42 Pending review", Detail = new string('W', 180),
                IsSuspended = true, Url = "https://example.com/app/-/merge_requests/42"
            });
            store.UpdateNormalizedPositions(new Dictionary<string, (double, double)> { ["mr"] = (0.5, 0.5) });
            board.Sync("all");
            var bubble = (BubbleControl)((Canvas)board.FindName("BubbleCanvas")).Children[0];
            bubble.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
            board.UpdateLayout();

            var card = (Grid)board.FindName("HoverCard");
            var scroll = (ScrollViewer)board.FindName("HoverInfoScroll");
            var resume = (Button)board.FindName("HoverSuspendButton");
            Assert.IsTrue(Canvas.GetTop(card) > height / 2);
            Assert.IsTrue(scroll.ScrollableHeight > 0);
            Assert.IsTrue(resume.ActualHeight > 0);
            Assert.IsTrue(resume.TranslatePoint(new Point(0, resume.ActualHeight), board).Y <= height);
        });
    }

    [STATestMethod]
    public void Bow_HitsBubbleBetweenPulledPositionAndOrigin()
    {
        WithBoard((board, store, _) =>
        {
            const double width = 712, height = 980;
            board.Measure(new Size(width, height));
            board.Arrange(new Rect(0, 0, width, height));
            store.UpsertTask(new() { Id = "cue", Name = "Client" });
            store.UpsertTask(new() { Id = "target", Name = "Other" });
            store.UpsertTask(new() { Id = "mr", Name = "Review", IsSuspended = true });
            store.UpdateNormalizedPositions(new Dictionary<string, (double, double)>
            {
                ["cue"] = (244 / width, 160 / height),
                ["target"] = (228 / width, 296 / height),
                ["mr"] = (116 / width, 590 / height)
            });
            board.Sync("all");
            board.UpdateLayout();
            var canvas = (Canvas)board.FindName("BubbleCanvas");
            var bubbles = canvas.Children.OfType<BubbleControl>().ToDictionary(b => b.TaskId);
            var cue = bubbles["cue"];
            var target = bubbles["target"];
            double TargetY() => target.TranslatePoint(new Point(target.Diameter / 2, target.Diameter / 2), canvas).Y;
            void Tick(int frames)
            {
                for (int i = 0; i < frames; ++i)
                    board.AdvanceFrame(1.0 / 60, DateTimeOffset.UnixEpoch);
                board.UpdateLayout();
            }

            var start = new Point(244, 160);
            var end = start + new Vector(-24, 270);
            Assert.IsTrue(board.BeginAim(cue, start));
            canvas.Children.OfType<BowGuide>().Single().Aim(end);
            Tick(6);
            var before = TargetY();
            Assert.AreEqual(296, before, 4, "Aiming must not push the target.");
            board.ReleaseAim(end);
            Tick(12);
            Assert.IsTrue(TargetY() < before - 65, $"Target did not receive the impact: {before:F1} -> {TargetY():F1}");
        });
    }

    [STATestMethod]
    public void Bow_ReleasesFromTheClippedPositionAtFullPowerNearTheWall()
    {
        WithBoard((board, store, _) =>
        {
            board.Measure(new Size(400, 520));
            board.Arrange(new Rect(0, 0, 400, 520));
            store.UpsertTask(new() { Id = "mr", Name = "Review", IsSuspended = true });
            store.UpdateNormalizedPositions(new Dictionary<string, (double, double)> { ["mr"] = (0.8, 0.5) });
            board.Sync("all");
            board.UpdateLayout();
            var canvas = (Canvas)board.FindName("BubbleCanvas");
            var bubble = (BubbleControl)canvas.Children[0];
            Assert.IsTrue(board.BeginAim(bubble, new Point(320, 260)));
            var bow = canvas.Children.OfType<BowGuide>().Single();
            bow.Aim(new Point(720, 260));
            double displayedX = bow.DrawnCenter.X;
            Assert.AreEqual(358, displayedX, 0.01);
            board.ReleaseAim(new Point(720, 260));
            Assert.AreEqual(displayedX, bow.Body.X, 0.01);
            Assert.AreEqual(-2000, bow.Body.Vx, 0.01);
            board.AdvanceFrame(1.0 / 60, DateTimeOffset.UnixEpoch);
            Assert.IsTrue(bow.Body.X < displayedX - 20);
        });
    }

    [STATestMethod]
    public void Bow_DragIsVisualOnlyAndReleasesOnceOppositeThePointerMotion()
    {
        WithBoard((board, store, _) =>
        {
            var canvas = (Canvas)board.FindName("BubbleCanvas");
            board.Measure(new Size(440, 520));
            board.Arrange(new Rect(0, 0, 440, 520));
            store.UpsertTask(new() { Id = "mr", Name = "Review", IsSuspended = true, Status = "blocked" });
            store.UpdateNormalizedPositions(new Dictionary<string, (double, double)> { ["mr"] = (0.5, 0.5) });
            board.Sync("all");
            var bubble = (BubbleControl)canvas.Children[0];
            board.UpdateLayout();
            var start = new Point(230, 245);
            var end = start + new Vector(162, 216);
            void Hover() => bubble.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
            Hover();
            Assert.IsTrue(board.BeginAim(bubble, start));
            Assert.IsFalse(board.BeginAim(bubble, start));
            var bow = canvas.Children.OfType<BowGuide>().Single();
            Assert.IsFalse(bow.IsHitTestVisible);
            Assert.IsTrue(bow.Body.IsAiming);
            Assert.IsFalse(bow.Body.IsHovered);
            bow.Aim(start + new Vector(0, 138));
            Assert.AreEqual(-1000, bow.Velocity.Y, 0.01);
            bow.Aim(start + new Vector(0, 180));
            Assert.AreEqual(-1318.18, bow.Velocity.Y, 0.01);
            bow.Aim(start + new Vector(324, 432));
            Assert.AreEqual(2000, bow.Velocity.Length, 0.01);
            board.UpdateLayout();
            Assert.AreEqual(382, bubble.TranslatePoint(new Point(32, 32), canvas).X, 0.01);
            bow.Aim(end);
            board.AdvanceFrame(0.05, DateTimeOffset.UnixEpoch);
            board.UpdateLayout();
            Assert.AreEqual(220, bow.Body.X);
            Assert.AreEqual(260, bow.Body.Y);
            Assert.AreEqual(382, bubble.TranslatePoint(new Point(32, 32), canvas).X, 0.01);
            Assert.AreEqual(476, bubble.TranslatePoint(new Point(32, 32), canvas).Y, 0.01);
            board.SavePositions();
            Assert.AreEqual(0.5, store.GetById("mr")!.NormX);

            board.ReleaseAim(end);
            Assert.AreEqual(1, canvas.Children.Count);
            Assert.IsFalse(bow.Body.IsAiming);
            Assert.AreEqual(382, bow.Body.X, 0.01);
            Assert.AreEqual(476, bow.Body.Y, 0.01);
            Assert.AreEqual(-1200, bow.Body.Vx, 0.01);
            Assert.AreEqual(-1600, bow.Body.Vy, 0.01);
            Assert.IsFalse(board.CancelAim());
            Hover();
            Assert.IsFalse(bow.Body.IsHovered);
            Assert.IsTrue(bubble.TaskData.IsSuspended);
            Assert.AreEqual(BubbleTaskStatus.Blocked, bubble.TaskData.Status);
        });
    }

    [DataTestMethod]
    [DataRow(67d, 115d, 18d, 38d)]
    [DataRow(32d, 78d, 60d, 180d)]
    [DataRow(32d, 78d, 64.35d, 270d)]
    [DataRow(75.5d, 121d, 89d, 160d)]
    public void Bow_StringEndsAtOuterTangent(double radius, double span, double bend, double pull)
    {
        var tip = new Point(span, bend);
        var contact = BowGuide.OuterTangent(tip, pull, radius);
        var radial = contact - new Point(0, pull);
        Assert.AreEqual(radius, radial.Length, 1e-8);
        Assert.AreEqual(0, Vector.Multiply(radial, tip - contact), 1e-8);
        Assert.IsTrue(radial.X > 0 && radial.Y > 0);
    }

    [STATestMethod]
    public void Bow_ShortClickLostCaptureAndRemovalDoNotLaunch()
    {
        WithBoard((board, store, _) =>
        {
            board.Measure(new Size(400, 520));
            board.Arrange(new Rect(0, 0, 400, 520));
            store.UpsertTask(new() { Id = "mr", Name = "Review", IsSuspended = true });
            board.Sync("all");
            var canvas = (Canvas)board.FindName("BubbleCanvas");
            var bubble = (BubbleControl)canvas.Children[0];
            Assert.IsTrue(board.BeginAim(bubble, new Point(24, 25)));
            var body = canvas.Children.OfType<BowGuide>().Single().Body;
            board.ReleaseAim(new Point(26, 28));
            Assert.IsFalse(body.IsAiming);
            Assert.AreEqual(1, canvas.Children.Count);

            Assert.IsTrue(board.BeginAim(bubble, new Point()));
            var bow = canvas.Children.OfType<BowGuide>().Single();
            bow.Aim(new Point(1200, -1600));
            Assert.AreEqual(2000, bow.Velocity.Length, 0.01);
            bubble.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                { RoutedEvent = System.Windows.Input.Mouse.LostMouseCaptureEvent });
            Assert.IsFalse(body.IsAiming);
            Assert.AreEqual(1, canvas.Children.Count);

            Assert.IsTrue(board.BeginAim(bubble, new Point()));
            canvas.Children.OfType<BowGuide>().Single().Aim(new Point(160, 0));
            board.Remove("mr");
            board.AdvanceFrame(1.0 / 60, DateTimeOffset.UnixEpoch);
            Assert.IsFalse(body.IsAiming);
            Assert.AreEqual(0, canvas.Children.Count);
            Assert.AreEqual(0.0, body.Vx);
            Assert.AreEqual(0.0, body.Vy);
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

    [STATestMethod]
    public void AgentBadge_ShrinksToAnIconThenYieldsToTheTitleAndGrowsBack()
    {
        var bubble = new BubbleControl();
        var item = new TaskItem { Id = "chat", Name = "Review", Agent = new("codex", "gpt-5.4", "xhigh") };
        bubble.BindTask(item);
        var badge = (AgentBadge)bubble.FindName("AgentLine");
        var model = (TextBlock)badge.FindName("ModelText");
        var icon = (Image)badge.FindName("Logo");
        var effort = (Border)badge.FindName("EffortBadge");
        var row = (Grid)badge.FindName("Row");
        void Resize(double size)
        {
            bubble.SetDiameter(size);
            bubble.Measure(new Size(size, size));
            bubble.Arrange(new Rect(0, 0, size, size));
            bubble.UpdateLayout();
        }

        Resize(136);
        Assert.AreEqual("GPT-5.4", model.Text);
        Assert.AreEqual(Visibility.Visible, effort.Visibility);
        Assert.IsNotNull(icon.Source);
        Assert.IsTrue(icon.ActualHeight > 0);
        Resize(92);
        Assert.AreEqual(Visibility.Visible, row.Visibility);
        Assert.AreEqual(Visibility.Collapsed, model.Visibility);
        Assert.AreEqual(Visibility.Collapsed, effort.Visibility);
        item.Name = "Review a deliberately long two-line title";
        bubble.BindTask(item);
        Resize(92);
        Assert.AreEqual(Visibility.Collapsed, row.Visibility);
        item.Name = "Review";
        bubble.BindTask(item);
        Resize(76);
        Assert.AreEqual(Visibility.Collapsed, row.Visibility);
        Resize(136);
        Assert.AreEqual(Visibility.Visible, row.Visibility);
        Assert.AreEqual(Visibility.Visible, model.Visibility);

        item.Agent = new("grok");
        bubble.BindTask(item);
        Resize(136);
        Assert.AreEqual("Grok", model.Text);
        Assert.AreEqual(Visibility.Collapsed, effort.Visibility);
        item.Agent = new("future-cli", "Test Model");
        bubble.BindTask(item);
        Resize(136);
        Assert.AreEqual(Visibility.Collapsed, icon.Visibility);
        StringAssert.Contains(model.Text, "future-cli");
        item.Agent = null;
        item.Source = "codex";
        bubble.BindTask(item);
        Assert.AreEqual(Visibility.Collapsed, badge.Visibility);
    }

    [STATestMethod]
    public void AgentBadge_HoverKeepsFullModelAndEffortWhenTheBubbleIsSmall()
    {
        WithBoard((board, _, repos) =>
        {
            var agents = new AgentSessions();
            board.AgentTasks = agents.Active;
            var chat = new AgentSession("one", "demo", "agy", "Review", AgentState.Working,
                Model: "gemini-3.1-pro", Effort: "medium");
            agents.Apply([chat], repos.GetRepos());
            board.Sync("all");
            var bubble = (BubbleControl)((Canvas)board.FindName("BubbleCanvas")).Children[0];
            bubble.SetDiameter(92);
            bubble.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
            var hover = (AgentBadge)board.FindName("HoverAgentLine");
            Assert.AreEqual(Visibility.Visible, hover.Visibility);
            Assert.AreEqual("Antigravity", ((TextBlock)board.FindName("HoverStatusText")).Text);
            Assert.IsNotNull(((Image)hover.FindName("Logo")).Source);
            Assert.AreEqual("Gemini 3.1 Pro", ((TextBlock)hover.FindName("ModelText")).Text);
            Assert.AreEqual("medium", ((Border)hover.FindName("EffortBadge")).ToolTip);
            Assert.AreEqual(Visibility.Collapsed, ((TextBlock)board.FindName("HoverMetaText")).Visibility);
        });
    }

    [STATestMethod]
    public void AgentBubbles_AreReadOnlyAndShareProjectFiltersWithManualTasks()
    {
        WithBoard((board, store, repos) =>
        {
            store.UpsertTask(new() { Id = "a", Repo = "other", Name = "Manual" });
            repos.UpsertRepo(new() { Key = "client", Aliases = ["frontend"], Color = "#778899" });
            var agents = new AgentSessions();
            board.AgentTasks = agents.Active;
            var a = new AgentSession("a", "frontend", "codex", "Review", AgentState.Working);
            var b = a with { Key = "b", State = AgentState.Waiting };
            agents.Apply([a, b], repos.GetRepos());
            board.Sync("all");
            var canvas = (Canvas)board.FindName("BubbleCanvas");
            Assert.AreEqual(3, canvas.Children.Count);
            var filters = ProjectFilters.Build([], board.ActiveTasks(), "client");
            Assert.AreEqual(2, filters.Counts["client"]);
            board.Sync("client");
            var bubbles = canvas.Children.OfType<BubbleControl>().ToArray();
            Assert.AreEqual(2, bubbles.Length);
            var running = bubbles.Single(x => x.TaskData.Status == BubbleTaskStatus.Running);
            running.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
            Assert.AreEqual(Visibility.Collapsed, ((Grid)board.FindName("HoverActions")).Visibility);
            agents.Apply([a with { State = AgentState.Waiting }, b with { State = AgentState.Done }], repos.GetRepos());
            board.Sync("client");
            Assert.AreSame(running, canvas.Children.OfType<BubbleControl>().Single());
            Assert.AreEqual(BubbleTaskStatus.Blocked, running.TaskData.Status);
            agents.Apply([a with { State = AgentState.Done }], repos.GetRepos());
            board.Sync("all");
            Assert.AreEqual("a", canvas.Children.OfType<BubbleControl>().Single().TaskId);
            Assert.AreEqual((1, 0), store.GetCounts());
            Assert.AreEqual("Manual", store.GetTasks().Single().Name);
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
