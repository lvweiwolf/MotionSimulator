using MotionSimulator.Core.Io;
using MotionSimulator.Simulation;
using Xunit;

public class IoBusTests
{
    static SimulatedIoBus NewBus(WiringMap map = null)
        => new SimulatedIoBus(map ?? new WiringMap());

    [Fact]
    public void Read_ReturnsWhatWasSet()
    {
        var bus = NewBus();
        bus.SetInput(INPUT.急停, true);
        bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.急停));
    }

    [Fact]
    public void InputSet_AfterSnapshot_NotVisibleUntilNextSnapshot()
    {
        var bus = NewBus();
        bus.SetInput(INPUT.急停, false);
        bus.BeginSnapshot();
        bus.SetInput(INPUT.急停, true);
        Assert.False(bus.Read(INPUT.急停));
        bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.急停));
    }

    [Fact]
    public void Write_NotVisibleUntilCommit()
    {
        var bus = NewBus();
        bus.BeginSnapshot();
        bus.Write(OUTPUT.启动按钮灯, true);
        Assert.False(bus.ReadOutput(OUTPUT.启动按钮灯));
        bus.Commit();
        Assert.True(bus.ReadOutput(OUTPUT.启动按钮灯));
    }

    [Fact]
    public void WiringMap_PropagatesOutputToInput_OnCommit()
    {
        var map = new WiringMap();
        map.Link(OUTPUT.给下游流道1出料请求, INPUT.下游流道1要料请求);
        var bus = NewBus(map);
        bus.SetInput(INPUT.下游流道1要料请求, false);
        bus.BeginSnapshot();
        bus.Write(OUTPUT.给下游流道1出料请求, true);
        bus.Commit();
        bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.下游流道1要料请求));
    }

    [Fact]
    public void WiringMap_DoesNotPropagate_BeforeCommit()
    {
        var map = new WiringMap();
        map.Link(OUTPUT.给下游流道1出料请求, INPUT.下游流道1要料请求);
        var bus = NewBus(map);
        bus.BeginSnapshot();
        bus.Write(OUTPUT.给下游流道1出料请求, true);
        bus.BeginSnapshot();
        Assert.False(bus.Read(INPUT.下游流道1要料请求));
    }

    [Fact]
    public void ScheduledInput_AppliesAtTick()
    {
        var bus = NewBus();
        bus.ScheduleInput(3, INPUT.启动, true);
        bus.SetInputChangeTick(2); bus.BeginSnapshot();
        Assert.False(bus.Read(INPUT.启动));
        bus.SetInputChangeTick(3); bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.启动));
    }

    [Fact]
    public void WiringMap_LinksAreEnumerable()
    {
        var map = new WiringMap();
        map.Link(OUTPUT.给下游流道1出料请求, INPUT.下游流道1要料请求);
        Assert.Single(map.Links);
        Assert.Equal(OUTPUT.给下游流道1出料请求, map.Links[0].From);
    }

    [Fact]
    public void ScheduledInput_SameTickSamePoint_LastScheduledWins()
    {
        var bus = NewBus();
        bus.ScheduleInput(3, INPUT.启动, true);
        bus.ScheduleInput(3, INPUT.启动, false);
        bus.SetInputChangeTick(3);
        bus.BeginSnapshot();
        Assert.False(bus.Read(INPUT.启动));
    }
}
