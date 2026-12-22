using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using CoconutReminder.Controls;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WpfButton = System.Windows.Controls.Button;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class LocalizationTests
{
    private static readonly Regex PlaceholderRegex = new(@"\{[0-9]+\}", RegexOptions.Compiled);

    [TestCleanup]
    public void Cleanup()
    {
        L.Apply(AppLanguage.Auto);
    }

    [TestMethod]
    public void Dictionaries_HaveIdenticalKeysNonEmptyValuesAndMatchingPlaceholders()
    {
        var zh = L.ZhCnStrings;
        var en = L.EnUsStrings;

        var missingInEn = zh.Keys.Except(en.Keys).ToList();
        var missingInZh = en.Keys.Except(zh.Keys).ToList();

        Assert.AreEqual(0, missingInEn.Count, $"Keys missing in en-US: {string.Join(", ", missingInEn)}");
        Assert.AreEqual(0, missingInZh.Count, $"Keys missing in zh-CN: {string.Join(", ", missingInZh)}");

        foreach (var key in zh.Keys)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(zh[key]), $"Empty zh-CN value for {key}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(en[key]), $"Empty en-US value for {key}");

            var zhPlaceholders = PlaceholderRegex.Matches(zh[key]).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            var enPlaceholders = PlaceholderRegex.Matches(en[key]).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            CollectionAssert.AreEqual(zhPlaceholders, enPlaceholders, $"Placeholder mismatch for key {key}");
        }
    }

    [TestMethod]
    public void AppLanguage_ResolvesAutoAndExplicitPreferences()
    {
        Assert.AreEqual(AppLanguage.ZhCn, AppLanguage.ResolveEffective(AppLanguage.Auto, new CultureInfo("zh-CN")));
        Assert.AreEqual(AppLanguage.ZhCn, AppLanguage.ResolveEffective(AppLanguage.Auto, new CultureInfo("zh-TW")));
        Assert.AreEqual(AppLanguage.EnUs, AppLanguage.ResolveEffective(AppLanguage.Auto, new CultureInfo("en-US")));
        Assert.AreEqual(AppLanguage.EnUs, AppLanguage.ResolveEffective(AppLanguage.Auto, new CultureInfo("ja-JP")));

        Assert.AreEqual(AppLanguage.EnUs, AppLanguage.ResolveEffective("en", new CultureInfo("zh-CN")));
        Assert.AreEqual(AppLanguage.ZhCn, AppLanguage.ResolveEffective("zh-Hans", new CultureInfo("en-US")));
        Assert.AreEqual(AppLanguage.Auto, AppLanguage.NormalizePreference("unknown-lang"));
    }

    [TestMethod]
    public void SwitchingLanguage_UpdatesLabelsErrorsAndFiresEvent()
    {
        int notifications = 0;
        void OnChanged() => notifications++;
        L.LanguageChanged += OnChanged;
        try
        {
            L.Apply(AppLanguage.ZhCn);
            Assert.AreEqual("等待/阻塞", BubbleTaskStatus.Blocked.ToDisplayLabel());
            Assert.IsFalse(TagStore.TryNormalizeTagKey("", out _, out var zhErr));
            StringAssert.Contains(zhErr, "不能为空");

            L.Apply(AppLanguage.EnUs);
            Assert.AreEqual("Blocked", BubbleTaskStatus.Blocked.ToDisplayLabel());
            Assert.IsFalse(TagStore.TryNormalizeTagKey("", out _, out var enErr));
            StringAssert.Contains(enErr, "empty");
            Assert.IsTrue(notifications >= 1);
        }
        finally
        {
            L.LanguageChanged -= OnChanged;
        }
    }

    [TestMethod]
    public void WindowStateData_PersistsLanguageAndDefaultsMissingFieldToAuto()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"CoconutReminder_LangTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new DataPaths(tempDir);
            var persistence = new PersistenceService(paths);

            // Legacy JSON without a "language" property
            File.WriteAllText(paths.WindowStateFilePath, """{"width":400,"height":660,"topmost":true}""");
            var legacyState = persistence.LoadWindowState();
            Assert.AreEqual(AppLanguage.Auto, legacyState.Language);

            legacyState.Language = AppLanguage.EnUs;
            persistence.SaveWindowState(legacyState);

            var reloaded = persistence.LoadWindowState();
            Assert.AreEqual(AppLanguage.EnUs, reloaded.Language);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [STATestMethod]
    public void SettingsPanel_LanguageButtonsEmitSelectionAndRefreshLive()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"CoconutReminder_SettingsLang_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var persistence = new PersistenceService(new DataPaths(tempDir));
            var tags = new TagStore(persistence);
            var repos = new RepoStore(persistence);
            var panel = new SettingsPanel();
            panel.Initialize(tags, repos, tempDir);

            string? selected = null;
            panel.LanguageSelected += lang =>
            {
                selected = lang;
                L.Apply(lang);
                panel.RefreshLanguage();
            };

            L.Apply(AppLanguage.ZhCn);
            panel.Open(SettingsTab.Tags);
            Assert.AreEqual("新增标签", ((TextBlock)panel.FindName("TagFormModeText")).Text);

            var enBtn = (WpfButton)panel.FindName("LangEnButton");
            enBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.AreEqual(AppLanguage.EnUs, selected);
            Assert.AreEqual("New Tag", ((TextBlock)panel.FindName("TagFormModeText")).Text);
            Assert.AreEqual("0 items", ((TextBlock)panel.FindName("SettingsCountText")).Text);

            var zhBtn = (WpfButton)panel.FindName("LangZhButton");
            zhBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.AreEqual(AppLanguage.ZhCn, selected);
            Assert.AreEqual("新增标签", ((TextBlock)panel.FindName("TagFormModeText")).Text);
            Assert.AreEqual("0 项", ((TextBlock)panel.FindName("SettingsCountText")).Text);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
