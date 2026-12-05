using System;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Clock;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Stations;
using MotionSimulator.Simulation;
using Xunit;

public class StationContractTests
{
    sealed class ProbeStation : StepStationBase
    {
        public ProbeStation() : base(StationId.NgBelt, 1) { }
        public int Ticks;
        public void GotoFromTest(int lane, int step) { Goto(lane, step); }
        protected override void OnTick(StationContext ctx)
        {
            Ticks++;
            switch (Lanes[0].Step)
            {
                case 0: Goto(0, 10); break;
                case 10:
                    if (StepElapsed(ctx, 0, 200)) Goto(0, 20);
                    break;
            }
        }
    }

    static (ProbeStation s, StationContext ctx, VirtualClock c) New(int tickMs = 20)
    {
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(
            StationId.NgBelt, 0, c.Now, tickMs,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new ProbeStation();
        s.Init(ctx);
        return (s, ctx, c);
    }

    [Fact]
    public void Init_SetsLaneCount_AndZeroStep()
    {
        var (s, _, _) = New();
        Assert.Single(s.Lanes);
        Assert.Equal(0, s.Lanes[0].Step);
    }

    [Fact]
    public void StepElapsed_UsesTickCount_NotWallClock()
    {
        var (s, ctx, _) = New(20);
        // 200ms / 20ms = 10 ticks
        s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        for (int i = 0; i < 9; i++) s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        s.Tick(ctx);
        Assert.Equal(20, s.Lanes[0].Step);
    }

    [Fact]
    public void Goto_ResetsStepTimer()
    {
        var (s, ctx, _) = New(20);
        s.Tick(ctx);
        for (int i = 0; i < 5; i++) s.Tick(ctx);
        s.Lanes[0].Step = 0;   // 手动回到 0，模拟重新进入
        s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        for (int i = 0; i < 9; i++) s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
    }

    [Fact]
    public void TicksFor_IsAtLeastOne()
    {
        var (_, ctx, _) = New(20);
        Assert.Equal(1, ctx.TicksFor(1));
        Assert.Equal(10, ctx.TicksFor(200));
        Assert.Equal(100, ctx.TicksFor(2000));
    }

    [Fact]
    public void Lanes_AdvanceIndependently()
    {
        var s = new DualProbe();
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.LcdBelt1, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        s.Init(ctx);
        s.Lanes[0].Step = 10;
        s.Lanes[1].Step = 10;
        s.Tick(ctx);   // 注册步骤变更
        s.Tick(ctx);   // 20ms = 1 tick，lane0 到期；lane1 不在 DualProbe 的处理范围
        Assert.Equal(0, s.Lanes[0].Step);
        Assert.Equal(10, s.Lanes[1].Step);
    }

    sealed class DualProbe : StepStationBase
    {
        public DualProbe() : base(StationId.LcdBelt1, 2) { }
        protected override void OnTick(StationContext ctx)
        {
            if (StepElapsed(ctx, 0, 20)) Goto(0, 0);
        }
    }

    [Fact]
    public void RaiseAlarm_ReachesCenter()
    {
        var center = new AlarmCenter();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 7, TimeSpan.Zero, 20,
            bus, null, null, null, center, null);
        ctx.RaiseAlarm(AlarmCatalog.AxisPositionFailed, "定位失败", 1, 7, AXIS.PickY);
        Assert.True(center.HasActive);
        Assert.Equal(7, center.Records[0].Step);
        Assert.Equal(1, center.Records[0].Lane);
        Assert.Equal(250, center.Records[0].LegacyCode);   // 250 + (int)AXIS.PickY
    }

    [Fact]
    public void RaiseAlarm_AxisCodeWithoutAxis_Throws()
    {
        // 轴类报警不给轴就算不出遗留号，6xxx 在新 UI 里没有对照项，
        // 现场按 250 查历史会对不上——必须在开发期炸，不能静默记成 6004
        var center = new AlarmCenter();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 7, TimeSpan.Zero, 20,
            bus, null, null, null, center, null);
        Assert.Throws<ArgumentException>(
            () => ctx.RaiseAlarm(AlarmCatalog.AxisPositionFailed, "定位失败", 0, 7));
    }

    [Fact]
    public void Goto_SameStep_ResetsTimer()
    {
        // 同一步号重发 Goto 应当重新起算计时——对应遗留每次重试回原步号都调 Time1.Now()
        var (s, ctx, _) = New(20);
        s.Tick(ctx);
        for (int i = 0; i < 8; i++) s.Tick(ctx);
        s.GotoFromTest(0, 10);  // 步号不变，但重新起算
        for (int i = 0; i < 9; i++) s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        s.Tick(ctx);
        Assert.Equal(20, s.Lanes[0].Step);
    }

    sealed class DirectWriteProbe : StepStationBase
    {
        public DirectWriteProbe() : base(StationId.NgBelt, 1) { }
        protected override void OnTick(StationContext ctx)
        {
            if (Lanes[0].Step == 0) { Lanes[0].Step = 10; return; }
            if (Lanes[0].Step == 10 && StepElapsed(ctx, 0, 20)) Lanes[0].Step = 20;
        }
    }

    [Fact]
    public void Lanes_AdvancedByDirectWrite_StartsWithTimer()
    {
        // 子类直接写 Step 不走 Goto 时，Tick 开头的兜底必须在 OnTick 之前同步计时起点
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new DirectWriteProbe();
        s.Init(ctx);
        s.Tick(ctx);   // tick1: 0 -> 10
        s.Tick(ctx);   // tick2: 10, 未满 1 tick
        Assert.Equal(10, s.Lanes[0].Step);
        s.Tick(ctx);   // tick3: 满 1 tick -> 20
        Assert.Equal(20, s.Lanes[0].Step);
    }

    sealed class AlarmProbe : StepStationBase
    {
        public AlarmProbe() : base(StationId.NgBelt, 2) { }
        protected override void OnTick(StationContext ctx)
        {
            if (Lanes[1].Step == 5) return;
            Goto(1, 5);
            RaiseAlarm(AlarmCatalog.AxisPositionFailed, "定位失败", 1, AXIS.PickY);
        }
    }

    [Fact]
    public void RaiseAlarm_FromBase_TakesStepFromLane()
    {
        var center = new AlarmCenter();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 0, TimeSpan.Zero, 20,
            bus, null, null, null, center, null);
        var s = new AlarmProbe();
        s.Init(ctx);
        s.Tick(ctx);
        Assert.Equal(5, center.Records[0].Step);
        Assert.Equal(1, center.Records[0].Lane);
        Assert.Equal(250 + (int)AXIS.PickY, center.Records[0].LegacyCode);
    }

    sealed class WaitProbe : StepStationBase
    {
        public WaitProbe() : base(StationId.NgBelt, 1) { }
        public bool Satisfied;
        public bool Expired;
        protected override void OnTick(StationContext ctx)
        {
            if (Lanes[0].Step != 0) return;
            if (WaitUntil(ctx, "w", () => ctx.In(INPUT.启动), 100, out var timedOut))
            {
                Satisfied = true;
                Goto(0, 1);
            }
            else if (timedOut)
            {
                Expired = true;
                Goto(0, 2);
            }
        }
    }

    [Fact]
    public void WaitUntil_Succeeds_WhenConditionBecomesTrue()
    {
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new WaitProbe();
        s.Init(ctx);
        s.Tick(ctx);
        Assert.False(s.Satisfied);
        bus.SetInput(INPUT.启动, true);
        bus.BeginSnapshot();
        s.Tick(ctx);
        Assert.True(s.Satisfied);
        Assert.Equal(1, s.Lanes[0].Step);
    }

    [Fact]
    public void WaitUntil_TimesOut_AfterTicksNotWallClock()
    {
        // 100ms / 20ms = 5 ticks；时钟一次都不推进，靠工站自己的 tick 计数到期
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new WaitProbe();
        s.Init(ctx);
        for (int i = 0; i < 5; i++) s.Tick(ctx);
        Assert.False(s.Expired);
        s.Tick(ctx);
        Assert.True(s.Expired);
        Assert.Equal(2, s.Lanes[0].Step);
    }
}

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
