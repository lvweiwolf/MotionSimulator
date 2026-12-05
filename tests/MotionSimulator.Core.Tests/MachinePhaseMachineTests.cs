using MotionSimulator.Core.Machine;
using Xunit;

public class MachinePhaseMachineTests
{
    static MachinePhaseMachine New() => new MachinePhaseMachine();

    [Fact]
    public void Starts_Idle() => Assert.Equal(MachineState.Idle, New().Current);

    [Fact]
    public void Idle_CanGoTo_Homing() => Assert.True(New().TryTransition(MachineState.Homing, out _));

    [Fact]
    public void Homing_CanAbort_BackToIdle()
    {
        // 回原被安全门打断时退回未回原：回原没有可续跑的中间态，恢复只能是重头来。
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        Assert.True(m.TryTransition(MachineState.Idle, out _));
        Assert.Equal(MachineState.Idle, m.Current);
    }

    [Fact]
    public void Idle_CannotGoTo_Running_Directly()
    {
        var m = New();
        Assert.False(m.TryTransition(MachineState.Running, out var reason));
        Assert.False(string.IsNullOrEmpty(reason));
        Assert.Equal(MachineState.Idle, m.Current);
    }

    [Fact]
    public void FullHappyPath_Idle_Homing_Ready_Running()
    {
        var m = New();
        Assert.True(m.TryTransition(MachineState.Homing, out _));
        Assert.True(m.TryTransition(MachineState.Ready, out _));
        Assert.True(m.TryTransition(MachineState.Running, out _));
        Assert.Equal(MachineState.Running, m.Current);
    }

    [Fact]
    public void Running_CanPause_AndResume()
    {
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
        Assert.True(m.TryTransition(MachineState.Paused, out _));
        Assert.True(m.TryTransition(MachineState.Running, out _));
    }

    [Fact]
    public void Faulted_GoesTo_Idle_NotReady()
    {
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Faulted, out _);
        Assert.True(m.TryTransition(MachineState.Idle, out _));
        Assert.False(m.TryTransition(MachineState.Running, out _));
    }

    [Fact]
    public void EStopped_CannotLeave_BeforePhysicalRelease()
    {
        var m = New();
        m.ForceEmergencyStop();
        Assert.Equal(MachineState.EStopped, m.Current);
        Assert.False(m.TryTransition(MachineState.Idle, out _));
    }

    [Fact]
    public void EStopped_LeavesToIdle_AfterRelease_ButMustHomeBeforeRunning()
    {
        var m = New();
        m.ForceEmergencyStop();
        m.EmergencyReleased = true;
        Assert.True(m.TryTransition(MachineState.Idle, out _));
        Assert.False(m.TryTransition(MachineState.Running, out _));
        Assert.True(m.TryTransition(MachineState.Homing, out _));
    }

    [Fact]
    public void ForceEmergencyStop_WorksFromAnyState()
    {
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
        m.ForceEmergencyStop();
        Assert.Equal(MachineState.EStopped, m.Current);
    }

    [Fact]
    public void Transitioned_Fires_WithFromAndTo()
    {
        var m = New();
        MachineState? from = null, to = null;
        m.Transitioned += (f, t) => { from = f; to = t; };
        m.TryTransition(MachineState.Homing, out _);
        Assert.Equal(MachineState.Idle, from);
        Assert.Equal(MachineState.Homing, to);
    }

    [Fact]
    public void EmergencyReleased_PresetBeforeEmergencyStop_DoesNotAllowImmediateExit()
    {
        var m = New();
        m.EmergencyReleased = true;
        m.ForceEmergencyStop();
        Assert.False(m.TryTransition(MachineState.Idle, out _));
        m.EmergencyReleased = true;
        Assert.True(m.TryTransition(MachineState.Idle, out _));
    }

    [Fact]
    public void ForceEmergencyStop_FromEStopped_DoesNotClearReleased()
    {
        var m = New();
        m.ForceEmergencyStop();
        m.EmergencyReleased = true;
        m.ForceEmergencyStop();
        Assert.True(m.EmergencyReleased);
    }

    [Fact]
    public void EmergencyReleased_PresetBeforeFaultToEStop_DoesNotAllowImmediateExit()
    {
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Faulted, out _);
        m.EmergencyReleased = true;
        Assert.True(m.TryTransition(MachineState.EStopped, out _));
        Assert.False(m.TryTransition(MachineState.Idle, out _));
    }
}
