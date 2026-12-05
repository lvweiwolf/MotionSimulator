using System;
using MotionSimulator.Core.Motion;
using MotionSimulator.Simulation;
using Xunit;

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
