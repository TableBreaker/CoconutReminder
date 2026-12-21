using CoconutReminder.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class FramePacerTests
{
    [DataTestMethod]
    [DataRow(30.0, 1)]
    [DataRow(59.94, 1)]
    [DataRow(60.0, 1)]
    [DataRow(119.88, 2)]
    [DataRow(120.0, 2)]
    [DataRow(240.0, 4)]
    public void SteadyDisplay_UsesEvenCadenceAndActualElapsedTime(double hz, int stride)
    {
        var pacer = new FramePacer();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        double advanced = 0;
        for (int i = 1; i <= 720; i++)
        {
            var now = TimeSpan.FromSeconds(i / hz);
            bool step = pacer.TryAdvance(now, out double dt);
            Assert.AreEqual(i % stride == 0, step);
            advanced += dt;
            if (step)
            {
                Assert.AreEqual(now.TotalSeconds, advanced, 1e-8);
            }
        }
    }

    [TestMethod]
    public void DuplicateSmallAndMissingFrames_DoNotDoubleStepOrLoseTime()
    {
        var pacer = new FramePacer();
        var start = TimeSpan.FromSeconds(10);
        pacer.TryAdvance(start, out _);
        Assert.IsFalse(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(8), out _));
        Assert.IsFalse(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(8), out _));
        Assert.IsFalse(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(8.1), out _));
        Assert.IsTrue(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(17), out double dt));
        Assert.AreEqual(0.017, dt, 1e-8);
        Assert.IsTrue(pacer.TryAdvance(start + TimeSpan.FromMilliseconds(33), out dt));
        Assert.AreEqual(0.016, dt, 1e-8);
    }

    [TestMethod]
    public void DisplayChange_AdaptsWithoutResetWithMillisecondResolution()
    {
        var pacer = new FramePacer();
        double advanced = 0;
        int seconds = 0;
        foreach (int hz in new[] { 60, 144, 120, 30, 90, 165, 240, 60 })
        {
            int framesInLastSecond = 0;
            for (int i = 0; i < 4 * hz; i++)
            {
                var now = TimeSpan.FromMilliseconds(seconds * 1000 + i * 1000 / hz);
                if (pacer.TryAdvance(now, out double dt))
                {
                    advanced += dt;
                    Assert.AreEqual(now.TotalSeconds, advanced, 1e-8);
                    if (i >= 3 * hz) framesInLastSecond++;
                }
            }
            Assert.AreEqual(Math.Min(hz, 60), framesInLastSecond);
            seconds += 4;
        }
    }

    [TestMethod]
    public void LongSessionAtFractionalRate_DoesNotAccumulateCatchUpFrames()
    {
        var pacer = new FramePacer();
        const int frames = 36_000;
        for (int i = 0; i <= frames; i++)
            pacer.TryAdvance(TimeSpan.FromSeconds(i / 59.94), out _);

        int updates = 0;
        for (int i = 1; i <= 144; i++)
            if (pacer.TryAdvance(TimeSpan.FromSeconds(frames / 59.94 + i / 144d), out _)) updates++;
        Assert.IsTrue(updates is 60 or 61);
    }

    [TestMethod]
    public void StallIsClampedAndResetOrClockRewindBeginsAFreshSequence()
    {
        var pacer = new FramePacer();
        pacer.TryAdvance(TimeSpan.Zero, out _);
        Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromSeconds(3), out double dt));
        Assert.AreEqual(BubblePhysicsEngine.MaxStepDtSeconds, dt);
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.FromMilliseconds(3008), out _));

        pacer.Reset();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.FromSeconds(50), out _));
        Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromMilliseconds(50017), out dt));
        Assert.AreEqual(0.017, dt, 1e-8);
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.FromMilliseconds(8), out _));
    }
}
