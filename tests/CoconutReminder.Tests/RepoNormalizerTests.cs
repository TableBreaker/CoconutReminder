using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Models;
using CoconutReminder.Services;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class RepoNormalizerTests
{
    [DataTestMethod]
    [DataRow(@"D:\code\my-service\", "my-service")]
    [DataRow(@"D:\code\my-service", "my-service")]
    [DataRow(@"d:/code/web-app/", "web-app")]
    [DataRow(@"/home/dev/api-server/", "api-server")]
    [DataRow("docs", "docs")]
    [DataRow("  web-app  ", "web-app")]
    [DataRow("MyService", "MyService")]
    [DataRow(@"C:\", "other")]
    [DataRow("", "other")]
    [DataRow("   ", "other")]
    public void Normalize_ZeroConfig_ExtractsLeafOrPreservesShortName(string input, string expected)
    {
        var actual = RepoNormalizer.Normalize(input);
        Assert.AreEqual(expected, actual);
    }

    [DataTestMethod]
    [DataRow("web-app", "web-app")]
    [DataRow("WEB-APP", "web-app")]
    [DataRow("frontend", "web-app")]
    [DataRow(@"D:\work\web-app", "web-app")]
    [DataRow(@"d:/work/web-app/", "web-app")]
    [DataRow(@"D:\work\web-app\src\App.tsx", "web-app")]
    [DataRow(@"d:/work/web-app/packages/ui/", "web-app")]
    [DataRow(@"D:\work\api-server", "api-server")]
    [DataRow(@"D:\work\api-server\Controllers\HealthController.cs", "api-server")]
    [DataRow("backend", "api-server")]
    [DataRow(@"D:\other\unconfigured-repo\", "unconfigured-repo")]
    [DataRow("mobile-app", "mobile-app")]
    public void Normalize_WithConfiguredRepos_MatchesKeysAliasesAndSubpaths(string input, string expected)
    {
        IReadOnlyList<RepoDefinition> repos =
        [
            new RepoDefinition
            {
                Key = "web-app",
                DisplayName = "Web App",
                Color = "#7E93A6",
                Aliases = [@"D:\work\web-app", "frontend", "web_app"],
                Pinned = true
            },
            new RepoDefinition
            {
                Key = "api-server",
                DisplayName = "API Server",
                Color = "#849B85",
                Aliases = [@"D:\work\api-server", "backend"],
                Pinned = true
            }
        ];

        var actual = RepoNormalizer.Normalize(input, repos);
        Assert.AreEqual(expected, actual);
    }

    [TestMethod]
    public void Normalize_LongestSubpathAliasWinsOverParentAlias()
    {
        IReadOnlyList<RepoDefinition> repos =
        [
            new RepoDefinition
            {
                Key = "monorepo",
                DisplayName = "Monorepo",
                Color = "#7E93A6",
                Aliases = [@"D:\work\platform"]
            },
            new RepoDefinition
            {
                Key = "billing",
                DisplayName = "Billing",
                Color = "#C2956B",
                Aliases = [@"D:\work\platform\services\billing"]
            }
        ];

        Assert.AreEqual("billing", RepoNormalizer.Normalize(@"D:\work\platform\services\billing\Program.cs", repos));
        Assert.AreEqual("monorepo", RepoNormalizer.Normalize(@"D:\work\platform\README.md", repos));
    }
}

[TestClass]
public sealed class RepoStoreAndPaletteTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Init()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CoconutReminder_RepoTests_{Guid.NewGuid():N}");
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
    public void RepoStore_FirstRunInitializesEmptyList_AndWritesAtomically()
    {
        var paths = new DataPaths(_tempDir);
        var persistence = new PersistenceService(paths);
        var store = new RepoStore(persistence);

        int changedCount = 0;
        store.ReposChanged += () => changedCount++;

        Assert.IsFalse(File.Exists(paths.ReposFilePath));
        store.LoadFromDisk();

        Assert.IsTrue(File.Exists(paths.ReposFilePath));
        Assert.AreEqual(0, Directory.GetFiles(_tempDir, "*.tmp").Length);
        Assert.AreEqual(1, changedCount);
        Assert.AreEqual(0, store.GetRepos().Count);
    }

    [TestMethod]
    public void RepoStore_CrudPersistenceAndValidation()
    {
        var paths = new DataPaths(_tempDir);
        var persistence = new PersistenceService(paths);
        var store = new RepoStore(persistence);
        store.LoadFromDisk();

        int events = 0;
        store.ReposChanged += () => events++;

        var created = store.UpsertRepo(new UpsertRepoRequest
        {
            Key = "  Web-App ",
            DisplayName = "",
            Color = "#7e93a6",
            Aliases = [@"D:\workspace\web-app", "frontend", "FRONTEND"],
            Pinned = true
        });

        Assert.AreEqual("web-app", created.Key);
        Assert.AreEqual("web-app", created.DisplayName);
        Assert.AreEqual("#7E93A6", created.Color);
        Assert.AreEqual(2, created.Aliases.Count);
        Assert.IsTrue(created.Pinned);
        Assert.AreEqual(1, events);

        // Update existing in place
        var updated = store.UpsertRepo(new UpsertRepoRequest
        {
            Key = "WEB-APP",
            DisplayName = "Web Portal",
            Color = "#abc",
            Aliases = [@"D:\workspace\web-app"],
            Pinned = false
        });
        Assert.AreEqual("Web Portal", updated.DisplayName);
        Assert.AreEqual("#AABBCC", updated.Color);
        Assert.IsFalse(updated.Pinned);
        Assert.AreEqual(1, store.GetRepos().Count);

        // Reload from disk verifies persistence
        var reloaded = new RepoStore(persistence);
        reloaded.LoadFromDisk();
        var loadedRepo = reloaded.GetByKey("web-app");
        Assert.IsNotNull(loadedRepo);
        Assert.AreEqual("Web Portal", loadedRepo.DisplayName);
        Assert.AreEqual("#AABBCC", loadedRepo.Color);
        Assert.AreEqual("web-app", reloaded.NormalizeRepo(@"D:\workspace\web-app\src\index.ts"));

        // Invalid keys & colors throw ArgumentException
        foreach (var badKey in new[] { "", "  ", "all", "ALL", "bad key", "a/b", "a\\b" })
        {
            Assert.ThrowsException<ArgumentException>(() => store.UpsertRepo(new UpsertRepoRequest
            {
                Key = badKey,
                Color = "#7E93A6"
            }), $"Expected rejection for key '{badKey}'");
        }

        Assert.ThrowsException<ArgumentException>(() => store.UpsertRepo(new UpsertRepoRequest
        {
            Key = "api-server",
            Color = "not-hex"
        }));

        // Duplicate keys in ReplaceAllRepos fail without mutating state
        Assert.ThrowsException<ArgumentException>(() => store.ReplaceAllRepos([
            new UpsertRepoRequest { Key = "api", Color = "#849B85" },
            new UpsertRepoRequest { Key = "API", Color = "#C2956B" }
        ]));
        Assert.AreEqual(1, store.GetRepos().Count);

        // Delete
        Assert.IsFalse(store.DeleteRepo("missing"));
        Assert.IsTrue(store.DeleteRepo("web-app"));
        Assert.AreEqual(0, store.GetRepos().Count);
    }

    [TestMethod]
    public void RepoPalette_PreservesCuratedFourClassicTonesWhenHexMatches()
    {
        var slate = RepoPalette.FromHex("p1", "P1", "#7E93A6");
        Assert.AreEqual("#ECEFEA", slate.GradientMidHex);
        Assert.AreEqual("#4A5F72", slate.TextHex);
        Assert.AreEqual("#D8E0E4", slate.TrackHex);

        var sage = RepoPalette.FromHex("p2", "P2", "#849B85");
        Assert.AreEqual("#EEF1E8", sage.GradientMidHex);
        Assert.AreEqual("#4D6650", sage.TextHex);

        var mauve = RepoPalette.FromHex("p3", "P3", "#A48996");
        Assert.AreEqual("#F2EAEB", mauve.GradientMidHex);
        Assert.AreEqual("#6E5160", mauve.TextHex);

        var apricot = RepoPalette.FromHex("p4", "P4", "#C2956B");
        Assert.AreEqual("#F4EBDC", apricot.GradientMidHex);
        Assert.AreEqual("#7C5634", apricot.TextHex);
    }

    [TestMethod]
    public void RepoPalette_UnconfiguredReposUseDeterministicHashAcrossCalls()
    {
        var t1 = RepoPalette.GetTheme("web-app");
        var t2 = RepoPalette.GetTheme("WEB-APP");
        Assert.AreEqual(t1.AccentHex, t2.AccentHex);
        Assert.AreEqual(t1.GradientMidHex, t2.GradientMidHex);

        var poolHexes = RepoPalette.MorandiPresets.Select(p => p.Hex).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.IsTrue(poolHexes.Contains(t1.AccentHex));

        var other = RepoPalette.GetTheme("other");
        Assert.AreEqual("#A39586", other.AccentHex);
    }

    [DataTestMethod]
    [DataRow("#7E93A6")]
    [DataRow("#849B85")]
    [DataRow("#A48996")]
    [DataRow("#C2956B")]
    [DataRow("#B87D6D")]
    [DataRow("#B8985E")]
    [DataRow("#6E9494")]
    [DataRow("#A39586")]
    [DataRow("#FFFF00")]
    [DataRow("#00FFFF")]
    [DataRow("#FFFFFF")]
    [DataRow("#000000")]
    [DataRow("#3B82F6")]
    [DataRow("#FF69B4")]
    public void RepoPalette_FromHex_GuaranteesWcagContrastForArbitraryColors(string hex)
    {
        var theme = RepoPalette.FromHex("demo", "Demo", hex);

        Assert.AreEqual(hex.ToUpperInvariant(), theme.AccentHex);
        double badgeContrast = TagColorHelper.GetContrastRatio(theme.TextColor, theme.BadgeBgColor);
        Assert.IsTrue(
            badgeContrast >= 4.5,
            $"Badge contrast for {hex} was {badgeContrast:F2}:1 (text={theme.TextHex}, bg={theme.BadgeBgHex}), expected >= 4.5:1");

        double midContrast = TagColorHelper.GetContrastRatio(theme.TextColor, theme.GradientMidColor);
        Assert.IsTrue(
            midContrast >= 4.5,
            $"Bubble body contrast for {hex} was {midContrast:F2}:1, expected >= 4.5:1");
    }
}
