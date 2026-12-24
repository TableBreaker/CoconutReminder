using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Services;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class TaskKindNormalizerTests
{
    [DataTestMethod]
    [DataRow(null, "general")]
    [DataRow("", "general")]
    [DataRow("   ", "general")]
    [DataRow("general", "general")]
    [DataRow("GENERAL", "general")]
    [DataRow(" Default ", "general")]
    [DataRow("normal", "general")]
    [DataRow(" Review-1 ", "review-1")]
    [DataRow("mr_merge", "mr_merge")]
    [DataRow("MR_MERGE", "mr_merge")]
    [DataRow("mr", "mr")]
    [DataRow(" MR ", "mr")]
    [DataRow("merge_mr", "merge_mr")]
    [DataRow("merge-mr", "merge-mr")]
    [DataRow("mr-merge", "mr-merge")]
    public void Normalize_OnlyMapsReservedNamesAndKeepsCustomKeysDistinct(string? input, string expected)
    {
        Assert.AreEqual(expected, TaskKindNormalizer.Normalize(input));
    }

    [TestMethod]
    public void TryGetSafeHttpUrl_AllowsOnlyHttpAndHttps()
    {
        Assert.IsTrue(TaskKindNormalizer.TryGetSafeHttpUrl("https://example.com/org/web-app/-/merge_requests/123", out var httpsUrl));
        Assert.AreEqual("https://example.com/org/web-app/-/merge_requests/123", httpsUrl);

        Assert.IsTrue(TaskKindNormalizer.TryGetSafeHttpUrl("http://127.0.0.1:8080/mr/1", out _));
        Assert.IsFalse(TaskKindNormalizer.TryGetSafeHttpUrl("file:///C:/Windows/System32/cmd.exe", out _));
        Assert.IsFalse(TaskKindNormalizer.TryGetSafeHttpUrl("javascript:alert(1)", out _));
        Assert.IsFalse(TaskKindNormalizer.TryGetSafeHttpUrl("   ", out _));
    }
}
