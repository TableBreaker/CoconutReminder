using CoconutReminder.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class FramePacerTests
{
    [DataTestMethod]
    [DataRow(30.0)]
    [DataRow(59.951)]
    [DataRow(60.0)]
    [DataRow(119.998)]
    [DataRow(120.0)]
    [DataRow(144.0)]
    [DataRow(240.0)]
    [DataRow(360.0)]
    public void EveryDistinctDisplayTimestampAdvancesPresentation(double hz)
    {
        var pacer = new FramePacer();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        double elapsed = 0;
        for (int i = 1; i <= 720; i++)
        {
            var now = TimeSpan.FromSeconds(i / hz);
            Assert.IsTrue(pacer.TryAdvance(now, out double dt));
            elapsed += dt;
            Assert.AreEqual(now.TotalSeconds, elapsed, 1e-8);
            Assert.IsFalse(pacer.TryAdvance(now, out _));
        }
    }

    [TestMethod]
    public void UnevenIntervalsAndDisplayChangesKeepTheirOwnFrameTimes()
    {
        var pacer = new FramePacer();
        int now = 0;
        pacer.TryAdvance(TimeSpan.Zero, out _);
        foreach (int interval in new[] { 18, 15, 17, 8, 9, 8, 7, 6, 7, 4, 4, 5, 33, 16, 17 })
        {
            now += interval;
            Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromMilliseconds(now), out double dt));
            Assert.AreEqual(interval / 1000.0, dt, 1e-9);
        }
    }

    [TestMethod]
    public void DuplicateAndTinyDeltasDoNotConsumeTime()
    {
        var pacer = new FramePacer();
        var start = TimeSpan.FromSeconds(10);
        pacer.TryAdvance(start, out _);
        Assert.IsTrue(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(8), out var dt));
        Assert.AreEqual(0.008, dt, 1e-9);
        Assert.IsFalse(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(8), out dt));
        Assert.AreEqual(0.0, dt);
        Assert.IsFalse(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(8.1), out dt));
        Assert.AreEqual(0.0, dt);
        Assert.IsTrue(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(17), out dt));
        Assert.AreEqual(0.009, dt, 1e-9);
    }

    [TestMethod]
    public void LongSessionAtFractionalRate_DoesNotAccumulateCatchUpFrames()
    {
        var pacer = new FramePacer();
        const int frames = 36_000;
        for (int i = 0; i <= frames; i++)
            pacer.TryAdvance(TimeSpan.FromSeconds(i / 59.94), out _);

        for (int i = 1; i <= 144; i++)
        {
            Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromSeconds(frames / 59.94 + i / 144d), out double dt));
            Assert.AreEqual(1.0 / 144, dt, 1e-6);
        }
    }

    [TestMethod]
    public void StallIsClampedAndResetOrClockRewindBeginsAFreshSequence()
    {
        var pacer = new FramePacer();
        pacer.TryAdvance(TimeSpan.Zero, out _);
        Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromSeconds(3), out double dt));
        Assert.AreEqual(BubblePhysicsEngine.MaxStepDtSeconds, dt);
        Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromMilliseconds(3008), out dt));
        Assert.AreEqual(0.008, dt, 1e-9);

        pacer.Reset();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.FromSeconds(50), out _));
        Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromMilliseconds(50017), out dt));
        Assert.AreEqual(0.017, dt, 1e-9);
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromMilliseconds(8), out dt));
        Assert.AreEqual(0.008, dt, 1e-9);
    }
}
