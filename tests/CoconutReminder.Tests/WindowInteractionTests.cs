using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using CoconutReminder.Controls;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class WindowInteractionTests
{
    // Exercise the compiled XAML on a dedicated STA without starting App, the tray, or the HTTP server.
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("CoconutWindow_");
        public TaskStore Store { get; }
        public MainWindow Window { get; }
        public WindowStateData State { get; } = new() { Topmost = false };

        public Fixture()
        {
            var persistence = new PersistenceService(new DataPaths(_dir.FullName));
            Store = new TaskStore(persistence);
            Window = new MainWindow(Store, new TagStore(persistence), new RepoStore(persistence),
                persistence, State, 17890, true);
        }

        public ArchiveDrawer History => Get<ArchiveDrawer>("History");
        public T Get<T>(string name) => (T)(Window.FindName(name)
            ?? Get<BubbleBoard>("Board").FindName(name)
            ?? History.FindName(name)
            ?? Get<ManualTaskPanel>("TaskEditor").FindName(name)
            ?? throw new InvalidOperationException(name));
        public void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        public void Drain() => Window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        public void Dispose()
        {
            Window.AllowRealCloseAndClose();
            _dir.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void WindowsSnap_ClearsDockWithoutDisablingFutureManualAutoHide()
    {
        using var f = new Fixture();
        f.State.EdgeAutoHide = true;
        f.State.EdgeDocked = true;

        Assert.IsFalse(f.Window.YieldToWindowsSnap(isArranged: false));
        Assert.IsTrue(f.State.EdgeDocked);
        Assert.IsTrue(f.Window.YieldToWindowsSnap(isArranged: true));
        Assert.IsFalse(f.State.EdgeDocked);
        Assert.IsTrue(f.State.EdgeAutoHide);
        Assert.IsTrue(f.Window.YieldToWindowsSnap(isArranged: true));
        Assert.IsFalse(f.Window.YieldToWindowsSnap(isArranged: false));
        Assert.IsFalse(f.State.EdgeDocked);
    }

    [STATestMethod]
    public void HiddenWindow_RemovesCompletedBubblesAndShowsRerun()
    {
        using var f = new Fixture();
        var canvas = f.Get<Canvas>("BubbleCanvas");
        f.Store.UpsertTask(new() { Id = "build", Name = "first" });
        f.Drain();
        f.Store.CompleteTask("build", BubbleTaskStatus.Done);
        f.Drain();
        Assert.AreEqual(0, canvas.Children.Count);
        f.Store.UpsertTask(new() { Id = "build", Name = "rerun" });
        f.Drain();
        Assert.AreEqual(1, canvas.Children.Count);
        var bubble = (BubbleControl)canvas.Children[0];
        Assert.IsFalse(bubble.IsArchiving);
        Assert.AreEqual("rerun", bubble.TaskData.Name);
    }

    [STATestMethod]
    public void Bow_CancelsForDialogsResizeAndExternalCompletion()
    {
        using var f = new Fixture();
        var board = f.Get<BubbleBoard>("Board");
        var canvas = f.Get<Canvas>("BubbleCanvas");
        var root = (FrameworkElement)f.Window.Content;
        void Layout(double width)
        {
            root.Measure(new Size(width, 660));
            root.Arrange(new Rect(0, 0, width, 660));
            root.UpdateLayout();
        }
        f.Store.UpsertTask(new() { Id = "mr", Name = "Review", IsSuspended = true });
        f.Drain();
        Layout(400);
        var bubble = (BubbleControl)canvas.Children[0];
        void Aim()
        {
            Assert.IsTrue(board.BeginAim(bubble, new Point(120, 120)));
            canvas.Children.OfType<BowGuide>().Single().Aim(new Point(230, 190));
        }

        Aim();
        Layout(450);
        Assert.IsFalse(board.CancelAim());
        Assert.AreEqual(1, canvas.Children.Count);
        Aim();
        f.Window.OpenSettingsModal();
        Assert.IsFalse(board.CancelAim());
        f.Get<SettingsPanel>("SettingsOverlay").Close();
        Aim();
        f.Store.CompleteTask("mr", BubbleTaskStatus.Done);
        f.Drain();
        Assert.AreEqual(0, canvas.Children.Count);
        Assert.IsFalse(board.CancelAim());
    }

    [STATestMethod]
    public void Hover_SuspendsInPlaceKeepsUpdatesAndResumesLatestStatus()
    {
        using var f = new Fixture();
        f.Store.UpsertTask(new()
        {
            Id = "mr", Name = "!1284 背包排序", Kind = "mr_merge", Status = "blocked",
            Url = "https://example.com/app/-/merge_requests/1284"
        });
        f.Drain();
        var canvas = f.Get<Canvas>("BubbleCanvas");
        var bubble = (BubbleControl)canvas.Children[0];
        var toggle = f.Get<Button>("HoverSuspendButton");
        void Hover() => bubble.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = Mouse.MouseEnterEvent });

        Hover();
        Assert.AreEqual(L.Get("Str_Hover_Suspend"), toggle.Content);
        f.Click("HoverSuspendButton");
        f.Drain();
        Assert.IsTrue(bubble.TaskData.IsSuspended);
        Assert.AreEqual(BubbleTaskStatus.Blocked, bubble.TaskData.Status);
        Assert.AreEqual(Visibility.Collapsed, f.Get<Grid>("HoverCard").Visibility);
        Hover();
        Assert.AreEqual(L.Get("Str_Hover_Resume"), toggle.Content);
        Assert.AreEqual(Visibility.Visible, f.Get<Button>("HoverOpenUrlButton").Visibility);
        Assert.AreEqual("!1284 背包排序", f.Get<TextBlock>("HoverTitleText").Text);
        StringAssert.StartsWith(f.Get<TextBlock>("HoverElapsedText").Text, L.Format("Str_Hover_SuspendedFor", ""));

        f.Store.PatchTask("mr", new() { Status = "running", Progress = 85, Detail = "CI" });
        f.Drain();
        Assert.IsTrue(bubble.TaskData.IsSuspended);
        Assert.AreEqual("CI", f.Get<TextBlock>("HoverDetailText").Text);
        StringAssert.Contains(f.Get<TextBlock>("HoverStatusText").Text, "85%");
        f.Click("HoverSuspendButton");
        f.Drain();
        Assert.AreSame(bubble, canvas.Children[0]);
        Assert.IsFalse(bubble.TaskData.IsSuspended);
        Assert.AreEqual(BubbleTaskStatus.Running, bubble.TaskData.Status);
        Assert.AreEqual(85, bubble.TaskData.Progress);
    }

    [STATestMethod]
    public void ManualTask_StartsSuspendedCanArchiveDirectlyAndResetsForNextTask()
    {
        using var f = new Fixture();
        f.Click("AddTaskButton");
        var suspended = f.Get<CheckBox>("AddSuspendedCheckBox");
        f.Get<TextBox>("AddNameBox").Text = "Review";
        f.Get<ComboBox>("AddStatusCombo").SelectedIndex = 1;
        suspended.IsChecked = true;
        f.Click("ConfirmAddButton");
        f.Drain();
        var canvas = f.Get<Canvas>("BubbleCanvas");
        var bubble = (BubbleControl)canvas.Children[0];
        Assert.AreEqual(BubblePhysicsEngine.SuspendedDiameter, bubble.Diameter);
        Assert.AreEqual(BubbleTaskStatus.Queued, bubble.TaskData.Status);
        Assert.IsTrue(bubble.TaskData.IsSuspended);
        bubble.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = Mouse.MouseEnterEvent });
        f.Click("HoverCompleteButton");
        f.Drain();
        Assert.AreEqual(0, canvas.Children.Count);
        Assert.AreEqual(BubbleTaskStatus.Done, f.Store.GetTasks("archived").Single().Status);
        f.Click("AddTaskButton");
        Assert.AreEqual(false, suspended.IsChecked);
    }

    [STATestMethod]
    public void FilteredArchive_RequiresExplicitConfirmationOfTotal()
    {
        using var f = new Fixture();
        f.Store.UpsertTask(new() { Name = "one", Status = "done" });
        f.Store.UpsertTask(new() { Name = "two", Status = "done" });
        f.Drain();
        f.Get<TextBox>("ArchiveSearchBox").Text = "one";
        f.History.Open();
        Assert.AreEqual(1, f.Get<ItemsControl>("ArchiveItemsControl").Items.Count);
        f.Click("ClearArchiveButton");
        Assert.AreEqual(2, f.Store.GetCounts().ArchivedCount);
        StringAssert.Contains(f.Get<TextBlock>("ClearArchivePrompt").Text, "2");
        f.Click("CancelClearButton");
        Assert.AreEqual(2, f.Store.GetCounts().ArchivedCount);
        f.Click("ClearArchiveButton");
        f.Click("ConfirmClearButton");
        Assert.AreEqual(0, f.Store.GetCounts().ArchivedCount);
    }

    [STATestMethod]
    public void Progress_DoesNotRebuildArchiveOrFilters()
    {
        using var f = new Fixture();
        for (int i = 0; i < 23; i++) f.Store.UpsertTask(new() { Name = "build" + i, Status = "done" });
        f.Store.UpsertTask(new() { Id = "run", Name = "running", Repo = "web" });
        f.Drain();
        f.History.Open();
        var cards = f.Get<ItemsControl>("ArchiveItemsControl").Items;
        Assert.AreEqual(20, cards.Count);
        f.Click("ShowMoreButton");
        Assert.AreEqual(23, cards.Count);
        var firstCard = cards[0];
        var filters = f.Get<WrapPanel>("FilterPillsPanel").Children;
        var filter = filters[1];
        f.Store.PatchTask("run", new() { Progress = 65 });
        f.Drain();
        Assert.AreSame(firstCard, cards[0]);
        Assert.AreSame(filter, filters[1]);
        f.Store.PatchTask("run", new() { Repo = "docs" });
        f.Drain();
        Assert.AreEqual("docs", ((Button)filters[1]).Tag);
        f.Click("ClearArchiveButton");
        Assert.IsTrue(f.History.HandleEscape());
        Assert.IsTrue(f.History.IsOpen);
        Assert.IsTrue(f.History.HandleEscape());
        Assert.IsFalse(f.History.IsOpen);
        Assert.AreEqual(23, f.Store.GetCounts().ArchivedCount);
    }

    [STATestMethod]
    public void EmptyState_OpensCompactEditorAndSubmitsTaskByName()
    {
        using var f = new Fixture();
        f.Click("EmptyAddButton");
        var editor = f.Get<ManualTaskPanel>("TaskEditor");
        Assert.IsTrue(editor.IsOpen);
        Assert.IsFalse(f.Get<Expander>("MoreOptions").IsExpanded);
        f.Click("ConfirmAddButton");
        Assert.IsTrue(editor.IsOpen);
        f.Get<TextBox>("AddNameBox").Text = "  构建项目  ";
        f.Click("ConfirmAddButton");
        Assert.IsFalse(editor.IsOpen);
        var item = f.Store.GetTasks("active").Single();
        Assert.AreEqual("构建项目", item.Name);
        Assert.AreEqual("other", item.Repo);
        Assert.AreEqual("general", item.Kind);
        f.Click("AddTaskButton");
        f.Window.OpenSettingsModal();
        Assert.IsFalse(editor.IsOpen);
        Assert.IsTrue(f.Get<SettingsPanel>("SettingsOverlay").IsOpen);
    }

    [STATestMethod]
    public void Header_ButtonsAlignAtMinimumSizeAndToggleMaximization()
    {
        using var f = new Fixture();
        var root = (FrameworkElement)f.Window.Content;
        root.Measure(new Size(f.Window.MinWidth, f.Window.MinHeight));
        root.Arrange(new Rect(0, 0, f.Window.MinWidth, f.Window.MinHeight));
        var buttons = f.Get<StackPanel>("HeaderActions").Children.OfType<Button>().ToList();
        Assert.AreEqual(6, buttons.Count);
        var origin = buttons[0].TranslatePoint(new Point(), root);
        foreach (var button in buttons)
        {
            var pos = button.TranslatePoint(new Point(), root);
            Assert.AreEqual(origin.Y, pos.Y, 0.01);
            Assert.AreEqual(26d, button.ActualWidth);
            Assert.IsTrue(pos.X + button.ActualWidth <= root.ActualWidth);
        }
        f.Click("MaximizeButton");
        Assert.AreEqual(WindowState.Maximized, f.Window.WindowState);
        f.Click("MaximizeButton");
        Assert.AreEqual(WindowState.Normal, f.Window.WindowState);
        bool exitRequested = false;
        f.Window.ExitRequested += () => exitRequested = true;
        f.Click("ExitButton");
        Assert.IsTrue(exitRequested);
    }

    [STATestMethod]
    public void WindowChrome_UsesOpaqueSquareWindowsStyleWithoutTransparentMargin()
    {
        using var f = new Fixture();
        Assert.IsFalse(f.Window.AllowsTransparency);
        Assert.AreEqual(WindowStyle.SingleBorderWindow, f.Window.WindowStyle);
        Assert.AreEqual(ResizeMode.CanResize, f.Window.ResizeMode);

        var chrome = WindowChrome.GetWindowChrome(f.Window);
        Assert.IsNotNull(chrome);
        Assert.AreEqual(new CornerRadius(0), chrome.CornerRadius);
        Assert.IsTrue(chrome.ResizeBorderThickness.Left > 0);
        Assert.IsTrue(chrome.CaptionHeight > 0);

        var frame = f.Get<Grid>("WindowFrame");
        var border = f.Get<Border>("BoardBorder");
        Assert.AreEqual(new Thickness(0), frame.Margin);
        Assert.AreEqual(new CornerRadius(0), border.CornerRadius);
        Assert.AreEqual(new Thickness(1), border.BorderThickness);
        Assert.IsTrue(WindowChrome.GetIsHitTestVisibleInChrome(f.Get<StackPanel>("HeaderActions")));
        Assert.IsTrue(WindowChrome.GetIsHitTestVisibleInChrome(f.History));
        Assert.IsTrue(WindowChrome.GetIsHitTestVisibleInChrome(f.Get<ManualTaskPanel>("TaskEditor")));
        Assert.IsTrue(WindowChrome.GetIsHitTestVisibleInChrome(f.Get<SettingsPanel>("SettingsOverlay")));

        f.Click("MaximizeButton");
        Assert.AreEqual(new Thickness(0), border.BorderThickness);
        f.Click("MaximizeButton");
        Assert.AreEqual(new Thickness(1), border.BorderThickness);

        Assert.AreEqual((330, 480), WindowBoundsHelper.ComputeMinTrackSize(1.0, 1.0));
        Assert.AreEqual((413, 600), WindowBoundsHelper.ComputeMinTrackSize(1.25, 1.25));
        Assert.AreEqual((495, 720), WindowBoundsHelper.ComputeMinTrackSize(1.5, 1.5));
        Assert.AreEqual((330, 480), WindowBoundsHelper.ComputeMinTrackSize(0, double.NaN));
    }
}
