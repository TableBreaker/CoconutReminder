using System.IO;
using System.Windows;
using System.Windows.Controls;
using CoconutReminder.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Models;
using CoconutReminder.Services;
using WpfColor = System.Windows.Media.Color;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class TagStoreAndColorTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Init()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CoconutReminder_TagTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void TagStore_FirstRunIsEmptyAndCustomTagsRequireExplicitSave()
    {
        var paths = new DataPaths(_tempDir);
        var persistence = new PersistenceService(paths);
        var store = new TagStore(persistence);

        int changedCount = 0;
        store.TagsChanged += () => changedCount++;

        Assert.IsFalse(File.Exists(paths.TagsFilePath));
        store.LoadFromDisk();

        Assert.IsTrue(File.Exists(paths.TagsFilePath));
        Assert.AreEqual(0, Directory.GetFiles(_tempDir, "*.tmp").Length);
        Assert.AreEqual(1, changedCount);

        Assert.AreEqual(0, store.GetTags().Count);
        Assert.AreEqual(0, persistence.LoadTagsIfExists()!.Tags.Count);
        Assert.IsTrue(store.ResolveVisualStyle("urgent")!.IsFallback);

        store.UpsertTag(new() { Key = "urgent", Label = "紧急", Color = "#C97E6D", HighlightRing = true });
        store.LoadFromDisk();
        var tags = store.GetTags();
        Assert.AreEqual(1, tags.Count);
        Assert.AreEqual("urgent", tags[0].Key);
        Assert.AreEqual("紧急", tags[0].Label);
        Assert.AreEqual("#C97E6D", tags[0].Color);
        Assert.IsTrue(tags[0].HighlightRing);
    }

    [TestMethod]
    public void TagStore_RespectsExistingCustomConfig_WithoutOverwritingUserEditsOrDeletions()
    {
        var paths = new DataPaths(_tempDir);
        var persistence = new PersistenceService(paths);

        // Session 1: load an existing custom MR label, add a tag, then delete MR.
        persistence.SaveTags(new TagStorageDocument
        {
            Tags = [new TagDefinition { Key = "mr_merge", Label = "自定义", Color = "#789ABC" }]
        });
        var store1 = new TagStore(persistence);
        store1.LoadFromDisk();
        Assert.AreEqual("自定义", store1.GetByKey("mr_merge")!.Label);
        Assert.IsNull(store1.GetByKey("mr"));
        Assert.IsFalse(store1.DeleteTag("mr"));

        store1.UpsertTag(new UpsertTagRequest
        {
            Key = "urgent",
            Label = "紧急",
            Color = "#c4653a",
            HighlightRing = true
        });
        Assert.IsTrue(store1.DeleteTag("mr_merge"));

        // Session 2: reload must NOT resurrect deleted mr_merge
        var store2 = new TagStore(persistence);
        store2.LoadFromDisk();
        var tags2 = store2.GetTags();
        Assert.AreEqual(1, tags2.Count);
        Assert.AreEqual("urgent", tags2[0].Key);
        Assert.AreEqual("紧急", tags2[0].Label);
        Assert.AreEqual("#C4653A", tags2[0].Color);
        Assert.IsTrue(tags2[0].HighlightRing);

        // Even an explicitly empty tags list must be preserved on reload
        store2.ReplaceAllTags([]);
        var store3 = new TagStore(persistence);
        store3.LoadFromDisk();
        Assert.AreEqual(0, store3.GetTags().Count);
    }

    [TestMethod]
    public void TagStore_FormerAliasesKeepIndependentStylesAcrossReloadAndDeletion()
    {
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var store = new TagStore(persistence);
        var keys = new[] { "mr_merge", "mr", "merge_mr", "merge-mr", "mr-merge" };
        store.ReplaceAllTags(keys.Select((key, index) => new UpsertTagRequest
        {
            Key = key, Label = $"Label {index}", Color = $"#abcde{index}", HighlightRing = index % 2 == 0
        }));
        var restored = new TagStore(persistence);
        restored.LoadFromDisk();
        Assert.AreEqual(keys.Length, restored.GetTags().Count);
        for (int i = 0; i < keys.Length; i++)
        {
            var style = restored.ResolveVisualStyle(keys[i].ToUpperInvariant())!;
            Assert.AreEqual(keys[i], style.Key);
            Assert.AreEqual($"Label {i}", style.Label);
            Assert.AreEqual($"#ABCDE{i}", style.AccentHex);
            Assert.AreEqual(i % 2 == 0, style.HighlightRing);
            Assert.IsFalse(style.IsFallback);
        }

        Assert.IsTrue(restored.DeleteTag("MR"));
        Assert.IsTrue(restored.ResolveVisualStyle("mr")!.IsFallback);
        Assert.AreEqual("Label 0", restored.GetByKey("mr_merge")!.Label);
    }

    [STATestMethod]
    public void SettingsPanel_CustomTagDraftSurvivesStoreRefreshInSmallWindow()
    {
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var tags = new TagStore(persistence);
        var repos = new RepoStore(persistence);
        tags.LoadFromDisk();
        repos.LoadFromDisk();
        var panel = new SettingsPanel();
        panel.Initialize(tags, repos, _tempDir);
        T Get<T>(string name) => (T)panel.FindName(name);
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.IsFalse(panel.IsOpen);
        panel.Open(SettingsTab.Tags);
        var size = new Size(306, 456);
        panel.Measure(size);
        panel.Arrange(new Rect(size));
        var scroll = Get<ScrollViewer>("SettingsBody");
        Assert.IsTrue(scroll.ActualWidth > 0 && scroll.ActualWidth <= size.Width);
        Assert.AreEqual(0d, scroll.ScrollableWidth);
        Assert.AreEqual("", Get<TextBox>("TagKeyBox").Text);
        Assert.AreEqual("", Get<TextBox>("TagLabelBox").Text);
        Assert.AreEqual(false, Get<CheckBox>("TagHighlightRingCheckBox").IsChecked);
        Get<TextBox>("TagLabelBox").Text = "Release Candidate";
        Assert.AreEqual("release_candidate", Get<TextBox>("TagKeyBox").Text);
        Get<TextBox>("TagKeyBox").Text = "rc";
        Get<CheckBox>("TagHighlightRingCheckBox").IsChecked = true;
        Assert.AreEqual(0, tags.GetTags().Count);

        Get<TextBox>("TagLabelBox").Text = "候选版本";
        tags.UpsertTag(new UpsertTagRequest { Key = "review", Label = "评审", Color = "#ABC" });
        panel.RefreshTags();
        Click("ReposTabButton");
        Get<TextBox>("RepoKeyBox").Text = "web-app";
        panel.RefreshRepos();
        Assert.AreEqual("web-app", Get<TextBox>("RepoKeyBox").Text);
        Click("TagsTabButton");
        Assert.AreEqual("候选版本", Get<TextBox>("TagLabelBox").Text);
        Assert.AreEqual("rc", Get<TextBox>("TagKeyBox").Text);
        Click("TagSaveButton");
        panel.RefreshTags();
        var saved = tags.GetByKey("rc")!;
        Assert.AreEqual("候选版本", saved.Label);
        Assert.IsTrue(saved.HighlightRing);
        Assert.AreEqual("", Get<TextBox>("TagKeyBox").Text);
        Assert.AreEqual(false, Get<CheckBox>("TagHighlightRingCheckBox").IsChecked);
        panel.Close();
        Assert.IsFalse(panel.IsOpen);
    }

    [TestMethod]
    public void TagStore_CrudValidation_NormalizesKeysLabelsColorsAndRejectsInvalid()
    {
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var store = new TagStore(persistence);
        store.LoadFromDisk();

        // Add with #RGB shorthand and empty label (should fallback to normalized key)
        var added = store.UpsertTag(new UpsertTagRequest
        {
            Key = "  Hotfix_P0 ",
            Label = "   ",
            Color = "#f80",
            HighlightRing = false
        });
        Assert.AreEqual("hotfix_p0", added.Key);
        Assert.AreEqual("hotfix_p0", added.Label);
        Assert.AreEqual("#FF8800", added.Color);
        Assert.IsFalse(added.HighlightRing);

        // Editing the same key normalizes case and whitespace.
        store.UpsertTag(new() { Key = "review", Label = "评审", Color = "#789" });
        var updated = store.UpsertTag(new UpsertTagRequest
        {
            Key = " REVIEW ",
            Label = "待评审",
            Color = "#bc6c5e",
            HighlightRing = false
        });
        Assert.AreEqual("review", updated.Key);
        Assert.AreEqual("待评审", updated.Label);
        Assert.AreEqual("#BC6C5E", updated.Color);
        Assert.IsFalse(updated.HighlightRing);
        Assert.AreEqual(2, store.GetTags().Count);

        // Reserved keys must be rejected
        foreach (var reserved in new[] { "", "   ", "general", "GENERAL", "normal", "default", "bad key", "a/b" })
        {
            Assert.ThrowsException<ArgumentException>(() => store.UpsertTag(new UpsertTagRequest
            {
                Key = reserved,
                Label = "Test",
                Color = "#C97E6D"
            }), $"Expected ArgumentException for key '{reserved}'");
        }

        // Invalid color must be rejected
        Assert.ThrowsException<ArgumentException>(() => store.UpsertTag(new UpsertTagRequest
        {
            Key = "review",
            Label = "评审",
            Color = "not-a-color"
        }));

        // Duplicate keys in ReplaceAllTags must fail without mutating existing tags
        Assert.ThrowsException<ArgumentException>(() => store.ReplaceAllTags([
            new UpsertTagRequest { Key = "review", Label = "评审", Color = "#4E7D8B" },
            new UpsertTagRequest { Key = "REVIEW", Label = "重复", Color = "#7FA17B" }
        ]));
        Assert.AreEqual(2, store.GetTags().Count);

        // Delete non-existent returns false
        Assert.IsFalse(store.DeleteTag("does_not_exist"));
        Assert.IsTrue(store.DeleteTag("hotfix_p0"));
        Assert.AreEqual(1, store.GetTags().Count);
    }

    [TestMethod]
    public void ResolveVisualStyle_HandlesGeneralAliasesConfiguredAndFallback()
    {
        var persistence = new PersistenceService(new DataPaths(_tempDir));
        var store = new TagStore(persistence);
        store.LoadFromDisk();

        store.UpsertTag(new UpsertTagRequest
        {
            Key = "review",
            Label = "评审",
            Color = "#4E7D8B",
            HighlightRing = false
        });

        // General / empty / reserved -> null
        Assert.IsNull(store.ResolveVisualStyle(null));
        Assert.IsNull(store.ResolveVisualStyle(""));
        Assert.IsNull(store.ResolveVisualStyle("general"));
        Assert.IsNull(store.ResolveVisualStyle("normal"));
        Assert.IsNull(store.ResolveVisualStyle("default"));

        // Configured custom tag
        var reviewStyle = store.ResolveVisualStyle("REVIEW");
        Assert.IsNotNull(reviewStyle);
        Assert.AreEqual("review", reviewStyle.Key);
        Assert.AreEqual("评审", reviewStyle.Label);
        Assert.AreEqual("#4E7D8B", reviewStyle.AccentHex);
        Assert.IsFalse(reviewStyle.HighlightRing);
        Assert.IsFalse(reviewStyle.IsFallback);

        // Unconfigured custom kind -> warm gray fallback
        var unknownStyle = store.ResolveVisualStyle("deploy_prod");
        Assert.IsNotNull(unknownStyle);
        Assert.AreEqual("deploy_prod", unknownStyle.Key);
        Assert.AreEqual("deploy_prod", unknownStyle.Label);
        Assert.AreEqual("#A39586", unknownStyle.AccentHex);
        Assert.IsFalse(unknownStyle.HighlightRing);
        Assert.IsTrue(unknownStyle.IsFallback);
    }

    [DataTestMethod]
    [DataRow("#c97e6d", true, "#C97E6D")]
    [DataRow("  #AbC  ", true, "#AABBCC")]
    [DataRow("#000", true, "#000000")]
    [DataRow("#fff", true, "#FFFFFF")]
    [DataRow("#4E7D8B", true, "#4E7D8B")]
    [DataRow(null, false, "")]
    [DataRow("", false, "")]
    [DataRow("   ", false, "")]
    [DataRow("C97E6D", false, "")]
    [DataRow("#12", false, "")]
    [DataRow("#1234", false, "")]
    [DataRow("#12345", false, "")]
    [DataRow("#1234567", false, "")]
    [DataRow("#12345678", false, "")]
    [DataRow("#GGGGGG", false, "")]
    [DataRow("red", false, "")]
    public void TagColorHelper_TryNormalizeHex_ValidatesAndExpands(string? input, bool expectedOk, string expectedHex)
    {
        bool ok = TagColorHelper.TryNormalizeHex(input, out var normalized, out _);
        Assert.AreEqual(expectedOk, ok);
        if (expectedOk)
        {
            Assert.AreEqual(expectedHex, normalized);
        }
    }

    [DataTestMethod]
    [DataRow("#C97E6D")] // default terracotta rose
    [DataRow("#FFFF00")] // bright yellow
    [DataRow("#FFF59D")] // pale lemon yellow
    [DataRow("#00FFFF")] // bright cyan
    [DataRow("#A7F3D0")] // light mint cyan
    [DataRow("#FFFFFF")] // pure white
    [DataRow("#F2F2F2")] // near white neutral
    [DataRow("#000000")] // pure black
    [DataRow("#1E3A8A")] // deep blue
    [DataRow("#00FF00")] // neon green
    [DataRow("#FF69B4")] // hot pink
    [DataRow("#D48806")] // amber gold
    [DataRow("#4E7D8B")] // slate teal
    [DataRow("#C4653A")] // burnt orange
    [DataRow("#888888")] // mid neutral gray
    public void TagColorHelper_DeriveVisualStyle_GuaranteesWcagContrastForArbitraryColors(string hex)
    {
        var style = TagColorHelper.DeriveVisualStyle("t", "标签", hex, highlightRing: true);

        Assert.AreEqual(hex.ToUpperInvariant(), style.AccentHex);

        double contrast = TagColorHelper.GetContrastRatio(style.BadgeForegroundColor, style.BadgeBackgroundColor);
        Assert.IsTrue(
            contrast >= 4.8,
            $"Contrast for {hex} was {contrast:F2}:1 (fg={TagColorHelper.ToHex(style.BadgeForegroundColor)}, bg={TagColorHelper.ToHex(style.BadgeBackgroundColor)}), expected >= 4.8:1");

        // Badge background should stay light and harmonious with #FAF6EE
        double bgLum = TagColorHelper.GetRelativeLuminance(style.BadgeBackgroundColor);
        Assert.IsTrue(bgLum >= 0.50, $"Expected soft light badge background for {hex}, got luminance {bgLum:F3}");
    }

    [TestMethod]
    public void TagColorHelper_PureWhiteFallsBackToWarmDarkNeutralText()
    {
        var style = TagColorHelper.DeriveVisualStyle("white_tag", "白标", "#FFFFFF", highlightRing: false);
        Assert.AreEqual(TagColorHelper.WarmDarkNeutralColor, style.BadgeForegroundColor);
        Assert.IsTrue(TagColorHelper.GetContrastRatio(style.BadgeForegroundColor, style.BadgeBackgroundColor) >= 4.8);
    }

    [TestMethod]
    public void TagColorHelper_CustomTagMatchesWarmTerracottaPalette()
    {
        var style = TagColorHelper.DeriveVisualStyle("urgent", "紧急", "#C97E6D", highlightRing: true);
        Assert.AreEqual(WpfColor.FromRgb(0xC9, 0x7E, 0x6D), style.AccentColor);
        Assert.IsTrue(style.BadgeForegroundColor.R > style.BadgeForegroundColor.G);
        Assert.IsTrue(style.BadgeForegroundColor.R > style.BadgeForegroundColor.B);
        Assert.IsTrue(TagColorHelper.GetContrastRatio(style.BadgeForegroundColor, style.BadgeBackgroundColor) >= 4.8);
    }
}
