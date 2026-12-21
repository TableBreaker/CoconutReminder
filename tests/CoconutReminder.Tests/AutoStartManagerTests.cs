using System.IO;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class AutoStartManagerTests
{
    private const string Exe = @"D:\Apps\Coconut Reminder\CoconutReminder.exe";
    private readonly string _keyPath = $@"Software\CoconutReminder_UnitTest_{Guid.NewGuid():N}";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"CoconutReminder_UnitTest_{Guid.NewGuid():N}");
    private AutoStartManager _manager = null!;
    private PersistenceService _persistence = null!;

    [TestInitialize]
    public void SetUp()
    {
        _manager = new AutoStartManager(_keyPath);
        _persistence = new PersistenceService(new DataPaths(_folder));
    }

    [TestCleanup]
    public void CleanUp()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [TestMethod]
    public void FirstRunAndMissingRegistrationStayOff()
    {
        var state = new WindowStateData();
        Assert.IsFalse(_manager.EnsureFirstRunAutoStartForReleaseExe(state, _persistence, Exe));
        Assert.IsNull(_manager.GetRegisteredCommand());

        // Removing the startup entry outside the app is also an opt-out.
        state.AutoStartInitialized = true;
        Assert.IsFalse(_manager.EnsureFirstRunAutoStartForReleaseExe(state, _persistence, Exe));
        Assert.IsNull(_manager.GetRegisteredCommand());
    }

    [TestMethod]
    public void ExplicitOptInPreservesPortAcrossMoveAndRespectsOptOut()
    {
        var state = new WindowStateData();
        Assert.IsTrue(_manager.SetEnabled(true, state, _persistence, Exe, 19001));
        Assert.AreEqual($"\"{Exe}\" --autostart --port 19001", _manager.GetRegisteredCommand());

        const string moved = @"D:\Moved\CoconutReminder.exe";
        Assert.IsTrue(_manager.EnsureFirstRunAutoStartForReleaseExe(state, _persistence, moved));
        Assert.AreEqual($"\"{moved}\" --autostart --port 19001", _manager.GetRegisteredCommand());
        Assert.IsFalse(_manager.SetEnabled(false, state, _persistence));
        Assert.IsTrue(_persistence.LoadWindowState().AutoStartUserDisabled);
        Assert.IsFalse(_manager.EnsureFirstRunAutoStartForReleaseExe(state, _persistence, moved));
        Assert.IsNull(_manager.GetRegisteredCommand());
    }

    [TestMethod]
    public void OnlyRecognizedLegacyEntriesAreMigratedOrRemoved()
    {
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath);
        const string unrelated = "\"D:\\Other\\Coconut.exe\" --sync";
        key.SetValue("Coconut", unrelated);
        key.SetValue("RepoBubbles", "\"D:\\Old\\RepoBubbles.exe\" --autostart --port=19321");
        Assert.IsTrue(_manager.EnsureFirstRunAutoStartForReleaseExe(new WindowStateData(), _persistence, Exe));
        Assert.AreEqual($"\"{Exe}\" --autostart --port 19321", _manager.GetRegisteredCommand());
        Assert.IsNull(key.GetValue("RepoBubbles"));
        Assert.IsFalse(_manager.HasLegacyEntry());

        _manager.Disable();
        Assert.AreEqual(unrelated, key.GetValue("Coconut"));
    }

    [TestMethod]
    public void UnrelatedCommandWithSameValueNameIsNeverOverwrittenOrDeleted()
    {
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath);
        const string unrelated = "\"D:\\Other\\Helper.exe\" --autostart";
        key.SetValue("CoconutReminder", unrelated);
        var state = new WindowStateData();
        Assert.IsFalse(_manager.EnsureFirstRunAutoStartForReleaseExe(state, _persistence, Exe));
        Assert.IsFalse(_manager.SetEnabled(true, state, _persistence, Exe));
        _manager.Disable();
        Assert.AreEqual(unrelated, _manager.GetRegisteredCommand());
    }
}
