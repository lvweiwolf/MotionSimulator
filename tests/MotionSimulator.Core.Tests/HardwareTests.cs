// 硬件抽象层测试：时钟、运动、视觉与设备通道共用「发起 + 每 tick 轮询」的同一套机制，
// 因此合并在一个文件里，按子系统分段。各测试类保持独立，失败时仍能定位到具体子系统。

using System;
using System.Diagnostics;
using System.Threading;
using MotionSimulator.Core.Clock;
using MotionSimulator.Simulation;
using Xunit;
using MotionSimulator.Core.Motion;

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

public class MotionTests
{
    static (SimulatedMotionSystem m, VirtualClock c) New()
    {
        var c = new VirtualClock();
        return (new SimulatedMotionSystem(c), c);
    }

    [Fact]
    public void Move_CompletesAfterDuration()
    {
        var (m, c) = New();
        m.SetMoveDuration(TimeSpan.FromMilliseconds(200));
        m.Enable(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 100, 1);
        c.Advance(TimeSpan.FromMilliseconds(199));
        m.Poll();
        Assert.False(m.IsMoveDone(AXIS.PickY));
        c.Advance(TimeSpan.FromMilliseconds(1));
        m.Poll();
        Assert.True(m.IsMoveDone(AXIS.PickY));
        Assert.Equal(100, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void Move_Fault_IsReported()
    {
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.InjectFault(AXIS.PickY, AxisFaultKind.PositionFailed);
        m.MoveAbsolute(AXIS.PickY, 50, 1);
        c.Advance(TimeSpan.FromMilliseconds(300));
        m.Poll();
        Assert.True(m.IsMoveFaulted(AXIS.PickY, out var k));
        Assert.Equal(AxisFaultKind.PositionFailed, k);
    }

    [Fact]
    public void Home_Completes_AndZeroesPosition()
    {
        var (m, c) = New();
        m.SetHomeDuration(TimeSpan.FromMilliseconds(500));
        m.Enable(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 30, 1);
        c.Advance(TimeSpan.FromMilliseconds(300)); m.Poll();
        m.StartHome(AXIS.PickY, 5000);
        c.Advance(TimeSpan.FromMilliseconds(500)); m.Poll();
        Assert.True(m.IsHomeDone(AXIS.PickY));
        Assert.Equal(0, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void Home_TimesOut_WhenDurationExceedsTimeout()
    {
        var (m, c) = New();
        m.SetHomeDuration(TimeSpan.FromMilliseconds(2000));
        m.Enable(AXIS.PickY);
        m.StartHome(AXIS.PickY, 500);
        c.Advance(TimeSpan.FromMilliseconds(600)); m.Poll();
        Assert.True(m.IsHomeFaulted(AXIS.PickY, out var k));
        Assert.Equal(AxisFaultKind.HomeTimeout, k);
    }

    [Fact]
    public void FaultThenRetry_SucceedsOnSecondAttempt()
    {
        // B8：遗留 AxMoveClass 定位失败后重试一次才报警，仿真必须支持"第一次失败、第二次成功"
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.InjectFault(AXIS.PickY, AxisFaultKind.PositionFailed);
        m.MoveAbsolute(AXIS.PickY, 50, 1);
        c.Advance(TimeSpan.FromMilliseconds(300)); m.Poll();
        Assert.True(m.IsMoveFaulted(AXIS.PickY, out _));

        m.ClearAlarm(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 50, 1);
        c.Advance(TimeSpan.FromMilliseconds(300)); m.Poll();
        Assert.True(m.IsMoveDone(AXIS.PickY));
        Assert.False(m.IsMoveFaulted(AXIS.PickY, out _));
        Assert.Equal(50, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void EmergencyStop_ClearsMotionState()
    {
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 100, 1);
        m.EmergencyStop();
        c.Advance(TimeSpan.FromSeconds(10)); m.Poll();
        Assert.False(m.IsMoveDone(AXIS.PickY));
        Assert.Equal(0, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void InjectedFault_SurvivesClearAlarm()
    {
        // ClearAlarm 是"清已发生的报警"，不是"清下一次动作会遇到的故障"。
        // 若它连带清掉 PendingFault，"注入→复位→重试"这条时序里故障会被无声抹掉，
        // 重试变成"从没失败过"。
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.InjectFault(AXIS.PickY, AxisFaultKind.HomeSensorMissing);
        m.ClearAlarm(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 50, 1);
        c.Advance(TimeSpan.FromMilliseconds(300)); m.Poll();
        Assert.True(m.IsMoveFaulted(AXIS.PickY, out var k));
        Assert.Equal(AxisFaultKind.HomeSensorMissing, k);
        Assert.False(m.IsMoveDone(AXIS.PickY));
    }

    [Fact]
    public void StartHome_NonPositiveTimeout_Throws()
    {
        var (m, _) = New();
        Assert.Throws<ArgumentOutOfRangeException>(() => m.StartHome(AXIS.PickY, 0));
    }

    [Fact]
    public void MoveDuringHome_AbortsHomeAndCompletes()
    {
        // 回原未完成时下发定位：home 必须被中止，否则 PollAxis 的 home 分支会 return，
        // move 永远不完成，且 home 完成时会把位置写成 0、静默吞掉定位目标
        var (m, c) = New();
        m.SetHomeDuration(TimeSpan.FromMilliseconds(2000));
        m.Enable(AXIS.PickY);
        m.StartHome(AXIS.PickY, 5000);
        m.MoveAbsolute(AXIS.PickY, 100, 1);
        c.Advance(TimeSpan.FromMilliseconds(500)); m.Poll();
        Assert.True(m.IsMoveDone(AXIS.PickY));
        Assert.False(m.IsHomeDone(AXIS.PickY));
        Assert.Equal(100, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void Stop_AfterHomeDone_ClearsHomeDone()
    {
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.StartHome(AXIS.PickY, 5000);
        c.Advance(TimeSpan.FromMilliseconds(500)); m.Poll();
        Assert.True(m.IsHomeDone(AXIS.PickY));
        m.Stop(AXIS.PickY);
        Assert.False(m.IsHomeDone(AXIS.PickY));
    }
}

public class VisionDeviceTests
{
    [Fact]
    public void Vision_CompletesAfterScriptedDuration()
    {
        var c = new VirtualClock();
        var v = new ScriptedVision(c);
        v.Enqueue("条码", TimeSpan.FromMilliseconds(100), true, "SN123");
        var job = v.Start("条码", "default");
        Assert.False(job.IsCompleted);
        c.Advance(TimeSpan.FromMilliseconds(100)); v.Poll();
        Assert.True(job.IsCompleted);
        Assert.True(job.Success);
        Assert.Equal("SN123", job.Result);
    }

    [Fact]
    public void Vision_Failure_ExposesReason()
    {
        var c = new VirtualClock();
        var v = new ScriptedVision(c);
        v.Enqueue("条码", TimeSpan.FromMilliseconds(50), false, "no code");
        var job = v.Start("条码", "default");
        c.Advance(TimeSpan.FromMilliseconds(50)); v.Poll();
        Assert.True(job.IsCompleted);
        Assert.False(job.Success);
        Assert.True(job.TryGetFailure(out var reason));
        Assert.Equal("no code", reason);
        Assert.Null(job.Result);
    }

    [Fact]
    public void Device_Timeout_IsReported()
    {
        var c = new VirtualClock();
        var d = new ScriptedDeviceChannel(c);
        d.Enqueue("dust,1,SN", TimeSpan.FromMilliseconds(5000), true, "OK");
        var job = d.Start("dust,1,SN", 1000);
        c.Advance(TimeSpan.FromMilliseconds(1000)); d.Poll();
        Assert.True(job.IsCompleted);
        Assert.True(job.TimedOut);
        Assert.False(job.Success);
        Assert.Equal("", job.Payload);
    }

    [Fact]
    public void Device_Success_ReturnsPayload()
    {
        var c = new VirtualClock();
        var d = new ScriptedDeviceChannel(c);
        d.Enqueue("cmd", TimeSpan.FromMilliseconds(200), true, "RESULT");
        var job = d.Start("cmd", 5000);
        c.Advance(TimeSpan.FromMilliseconds(200)); d.Poll();
        Assert.True(job.IsCompleted);
        Assert.True(job.Success);
        Assert.Equal("RESULT", job.Payload);
    }

    [Fact]
    public void UnscriptedCall_FailsFast_RatherThanHanging()
    {
        // 不推进时钟、不调 Poll：未脚本化必须在 Start 返回时已完成，
        // 否则"漏写脚本"会在仿真里表现为一次正常（但缓慢）的失败，掩盖问题
        var v = new ScriptedVision(new VirtualClock());
        var job = v.Start("未脚本化", "default");
        Assert.True(job.IsCompleted);
        Assert.False(job.Success);
        Assert.True(job.TryGetFailure(out var reason));
        Assert.StartsWith("未脚本化: ", reason);
    }

    [Fact]
    public void UnscriptedDeviceCall_FailsFast()
    {
        var d = new ScriptedDeviceChannel(new VirtualClock());
        var job = d.Start("未脚本化", 1000);
        Assert.True(job.IsCompleted);
        Assert.False(job.Success);
        Assert.False(job.TimedOut);
        Assert.True(job.TryGetFailure(out var reason));
        Assert.StartsWith("未脚本化: ", reason);
    }
}
