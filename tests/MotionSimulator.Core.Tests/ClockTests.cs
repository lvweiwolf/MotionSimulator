using System;
using System.Diagnostics;
using System.Threading;
using MotionSimulator.Core.Clock;
using MotionSimulator.Simulation;
using Xunit;

public class ClockTests
{
    [Fact]
    public void SystemClock_IsMonotonic()
    {
        var c = new SystemClock();
        var t0 = c.Now;
        Thread.Sleep(15);
        Assert.True(c.Now > t0);
    }

    [Fact]
    public void SystemClock_Advance_IsNoOp()
    {
        var c = new SystemClock();
        var t0 = c.Now;
        c.Advance(TimeSpan.FromHours(1));
        Assert.True(c.Now - t0 < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void VirtualClock_StartsAtZero_ByDefault()
        => Assert.Equal(TimeSpan.Zero, new VirtualClock().Now);

    [Fact]
    public void VirtualClock_Advance_MovesNow()
    {
        var c = new VirtualClock();
        c.Advance(TimeSpan.FromMilliseconds(20));
        c.Advance(TimeSpan.FromMilliseconds(20));
        Assert.Equal(TimeSpan.FromMilliseconds(40), c.Now);
    }

    [Fact]
    public void VirtualClock_IsIndependentOfWallClock()
    {
        var c = new VirtualClock();
        c.Advance(TimeSpan.FromHours(5));
        Thread.Sleep(5);
        Assert.Equal(TimeSpan.FromHours(5), c.Now);
    }

    [Fact]
    public void VirtualClock_StartsAtGivenValue()
        => Assert.Equal(TimeSpan.FromSeconds(7), new VirtualClock(TimeSpan.FromSeconds(7)).Now);

    [Fact]
    public void VirtualClock_AdvanceZero_LeavesNowUnchanged()
    {
        var c = new VirtualClock(TimeSpan.FromSeconds(3));
        c.Advance(TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(3), c.Now);
    }

    [Fact]
    public void VirtualClock_AdvanceNegative_ThrowsAndDoesNotMoveNow()
    {
        var c = new VirtualClock(TimeSpan.FromSeconds(3));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => c.Advance(TimeSpan.FromSeconds(-1)));
        Assert.Equal(TimeSpan.FromSeconds(3), c.Now);
    }

    [Fact]
    public void VirtualClock_SetNow_AssignsDirectly()
    {
        var c = new VirtualClock();
        c.SetNow(TimeSpan.FromMinutes(2));
        Assert.Equal(TimeSpan.FromMinutes(2), c.Now);
        c.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(3), c.Now);
    }

    [Fact]
    public void VirtualClock_HourLongSequence_CompletesWithoutRealTime()
    {
        var sw = Stopwatch.StartNew();
        IClock c = new VirtualClock();
        for (int i = 0; i < 36000; i++)
            c.Advance(TimeSpan.FromMilliseconds(100));

        Assert.Equal(TimeSpan.FromHours(1), c.Now);
        Assert.True(sw.ElapsedMilliseconds < 5000,
            "虚拟推进 1 小时不应消耗真实时间：防止有人把 VirtualClock 改成带 Thread.Sleep " +
            "或墙钟等待的实现。这里只要求量级正确（毫秒 vs 秒），不要求精确耗时；" +
            "实际耗时 " + sw.ElapsedMilliseconds + "ms。");
    }

    [Fact]
    public void VirtualClock_AdvanceOverflow_ThrowsAndDoesNotMoveNow()
    {
        var start = TimeSpan.MaxValue - TimeSpan.FromSeconds(1);
        var c = new VirtualClock(start);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => c.Advance(TimeSpan.FromSeconds(2)));
        Assert.Equal(start, c.Now);
    }
}
