using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Stations;
using MotionSimulator.Simulation;
using Xunit;

/// <summary>
/// 步骤跳转追踪：现场排查"为什么卡在这步"时，需要知道最近几次跳转从哪里来、去了哪里、
/// 在上一步停留了多久。历史必须由基类统一记录，否则每个工站各写一份必然漏。
/// </summary>
public class StepTransitionTests
{
    static (ProbeStation s, StationContext ctx) New()
    {
        var bus = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new ProbeStation();
        s.Init(ctx);
        return (s, ctx);
    }

    [Fact]
    public void Goto_RecordsTransition()
    {
        var (s, ctx) = New();
        s.Tick(ctx);                       // tick1：0 -> 10

        var t = s.RecentTransitions(0);
        Assert.Single(t);
        Assert.Equal(0, t[0].From);
        Assert.Equal(10, t[0].To);
        Assert.Equal(1, t[0].AtTick);
    }

    [Fact]
    public void Goto_RecordsElapsedTicksInPreviousStep()
    {
        // ProbeStation 在第 10 步停 200ms（10 tick）才跳走，记录的停留时长必须与之一致
        var (s, ctx) = New();
        for (int i = 0; i < 11; i++) s.Tick(ctx);

        var t = s.RecentTransitions(0);
        Assert.Equal(2, t.Count);
        Assert.Equal(0, t[0].From);
        Assert.Equal(10, t[0].To);
        Assert.Equal(10, t[1].From);
        Assert.Equal(20, t[1].To);
        Assert.Equal(10, t[1].ElapsedTicks);
    }

    [Fact]
    public void Goto_SameStep_DoesNotRecordTransition()
    {
        // 同一步号重发 Goto 只重置计时，不是跳转；若记成 from==to 的记录，
        // 现场看历史会以为工站在原地打转
        var (s, ctx) = New();
        s.Tick(ctx);                       // 0 -> 10
        int before = s.RecentTransitions(0).Count;
        s.GotoFromTest(0, 10);
        Assert.Equal(before, s.RecentTransitions(0).Count);
    }

    [Fact]
    public void DirectStepWrite_RecordsTransition()
    {
        // 子类绕过 Goto 直接写 Lanes[i].Step 时，基类只能在下一拍开头发现变化，
        // 与 StepEnteredTick 的既有语义一致（见 Lanes_AdvancedByDirectWrite_StartsWithTimer）。
        // 历史同样要记下来，否则真实工站混用两种写法就会漏掉一半。
        var bus = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new DirectWriteProbe();
        s.Init(ctx);
        s.Tick(ctx);                       // tick1：直接写 0 -> 10，本拍尚未被基类察觉
        Assert.Empty(s.RecentTransitions(0));

        s.Tick(ctx);                       // tick2：基类在 OnTick 前补记 0 -> 10
        var t = s.RecentTransitions(0);
        Assert.Single(t);
        Assert.Equal(0, t[0].From);
        Assert.Equal(10, t[0].To);
    }

    [Fact]
    public void History_KeepsOnlyMostRecent_AndStaysInOrder()
    {
        // 环形缓冲：超出容量后丢弃最旧的，但读出来必须仍是旧->新的时间顺序
        var bus = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new CountingProbe();
        s.Init(ctx);
        for (int i = 0; i < 12; i++) s.Tick(ctx);

        var t = s.RecentTransitions(0);
        Assert.Equal(StepStationBase.TransitionCapacity, t.Count);
        // 共 12 次跳转，保留最后 8 次：4->5 ... 11->12
        Assert.Equal(4, t[0].From);
        Assert.Equal(12, t[t.Count - 1].To);
        for (int i = 1; i < t.Count; i++)
            Assert.True(t[i].AtTick > t[i - 1].AtTick, "历史必须按时间递增排列");
    }

    [Fact]
    public void HomeReset_ClearsHistory()
    {
        var (s, ctx) = New();
        s.Tick(ctx);
        Assert.NotEmpty(s.RecentTransitions(0));

        s.HomeReset(ctx);
        Assert.Empty(s.RecentTransitions(0));
    }

    [Fact]
    public void History_IsPerLane()
    {
        var bus = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.LcdBelt1, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new DualLaneProbe();
        s.Init(ctx);
        s.Tick(ctx);

        Assert.Single(s.RecentTransitions(0));
        Assert.Empty(s.RecentTransitions(1));
    }

    [Fact]
    public void RecentTransitions_RejectsLaneOutOfRange()
    {
        var (s, _) = New();
        Assert.Throws<ArgumentOutOfRangeException>(() => s.RecentTransitions(1));
    }

    /// <summary>
    /// 步骤号用 enum 而不是散落的 const int：枚举把一站的步骤集中声明，
    /// 且值重复能被下面的测试抓住（const int 撞号时编译器只在其进入同一个 switch 才报）。
    /// </summary>
    [Fact]
    public void DummyStation_StepEnum_HasNoDuplicateValues()
    {
        var values = Enum.GetValues(typeof(DummyStation.Steps))
            .Cast<object>()
            .Select(v => new { Name = v.ToString(), Value = Convert.ToInt32(v) })
            .ToArray();

        Assert.NotEmpty(values);
        var dup = values.GroupBy(v => v.Value).Where(g => g.Count() > 1).ToArray();
        Assert.True(dup.Length == 0,
            "步骤号重复会让工站跳错步：" + string.Join("；",
                dup.Select(g => g.Key + " 被 " + string.Join("/", g.Select(v => v.Name)) + " 共用")));
    }

    sealed class ProbeStation : StepStationBase
    {
        public ProbeStation() : base(StationId.NgBelt, 1) { }
        public void GotoFromTest(int lane, int step) { Goto(lane, step); }
        protected override void OnTick(StationContext ctx)
        {
            switch (Lanes[0].Step)
            {
                case 0: Goto(0, 10); break;
                case 10:
                    if (StepElapsed(ctx, 0, 200)) Goto(0, 20);
                    break;
            }
        }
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

    sealed class CountingProbe : StepStationBase
    {
        public CountingProbe() : base(StationId.NgBelt, 1) { }
        protected override void OnTick(StationContext ctx)
        {
            Goto(0, Lanes[0].Step + 1);
        }
    }

    sealed class DualLaneProbe : StepStationBase
    {
        public DualLaneProbe() : base(StationId.LcdBelt1, 2) { }
        protected override void OnTick(StationContext ctx)
        {
            Goto(0, Lanes[0].Step + 1);
        }
    }
}
