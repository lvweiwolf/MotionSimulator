using System;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Stations;
using MotionSimulator.Simulation;
using Xunit;

public class DummyStationTests
{
    static (DummyStation s, StationContext ctx, SimulatedIoBus io, VirtualClock c) New()
    {
        var io = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            io, null, null, null, new AlarmCenter(), null);
        var s = new DummyStation(StationId.NgBelt, 1, INPUT.启动, OUTPUT.启动按钮灯);
        s.Init(ctx);
        return (s, ctx, io, c);
    }

    [Fact]
    public void HomeDone_IsTrueAfterReset()
    {
        var (s, ctx, _, _) = New();
        s.HomeReset(ctx);
        Assert.True(s.IsHomeDone);
    }

    [Fact]
    public void WaitsForTrigger_BeforeResponding()
    {
        var (s, ctx, io, _) = New();
        s.HomeReset(ctx);
        io.SetInput(INPUT.启动, false);
        io.BeginSnapshot();
        s.Tick(ctx);
        Assert.Equal(0, s.Lanes[0].Step);
        Assert.False(io.ReadOutput(OUTPUT.启动按钮灯));
    }

    [Fact]
    public void FullSequence_RespondsThenClears()
    {
        var (s, ctx, io, c) = New();
        s.HomeReset(ctx);
        io.SetInput(INPUT.启动, true);
        io.BeginSnapshot();
        s.Tick(ctx);                       // 0 -> 10
        Assert.Equal(10, s.Lanes[0].Step);

        io.BeginSnapshot(); s.Tick(ctx);   // 10：写输出并转 20
        io.Commit();
        Assert.True(io.ReadOutput(OUTPUT.启动按钮灯));
        Assert.Equal(20, s.Lanes[0].Step);

        for (int i = 0; i < 9; i++) { c.Advance(TimeSpan.FromMilliseconds(20)); s.Tick(ctx); }
        Assert.Equal(20, s.Lanes[0].Step);  // 9 tick = 180ms，还差一次

        c.Advance(TimeSpan.FromMilliseconds(20));
        s.Tick(ctx);                        // 满 200ms：20 -> 30。本 tick 只做跳转，30 步的写入还没发生
        Assert.Equal(30, s.Lanes[0].Step);
        io.Commit();
        Assert.True(io.ReadOutput(OUTPUT.启动按钮灯));

        s.Tick(ctx);                        // 30：写 false 并转 40
        io.Commit();
        Assert.False(io.ReadOutput(OUTPUT.启动按钮灯));
        Assert.Equal(40, s.Lanes[0].Step);
    }

    [Fact]
    public void BothLanes_Advance()
    {
        var io = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.LcdBelt1, 0, c.Now, 20,
            io, null, null, null, new AlarmCenter(), null);
        var s = new DummyStation(StationId.LcdBelt1, 2, INPUT.启动, OUTPUT.启动按钮灯);
        s.Init(ctx);
        s.HomeReset(ctx);
        io.SetInput(INPUT.启动, true);
        io.BeginSnapshot(); s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        Assert.Equal(10, s.Lanes[1].Step);
    }
}
