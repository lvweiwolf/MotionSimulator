using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using MotionSimulator.Simulation;
using Xunit;

public class WorkpieceTests
{
    [Fact]
    public void Judge_True_MovesPendingToPass()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(true, null);
        Assert.Equal(WorkpieceState.Pass, wp.State);
    }

    [Fact]
    public void Judge_False_RecordsFirstReasonOnly()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(false, "LCD 不亮");
        wp.Judge(false, "第二项也失败");
        Assert.Equal(WorkpieceState.Ng, wp.State);
        Assert.Equal("LCD 不亮", wp.NgReason);
    }

    [Fact]
    public void Judge_False_AfterPass_StillRecordsReason()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(true, null);                        // 第一站通过
        wp.Judge(false, "第二站 LCD 不亮");           // 后站才发现问题
        Assert.Equal(WorkpieceState.Ng, wp.State);
        Assert.Equal("第二站 LCD 不亮", wp.NgReason);  // 早先没写过原因，这里必须写
    }

    [Fact]
    public void Judge_True_DoesNotRevertNgToPass()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(false, "LCD 不亮");
        wp.Judge(true, null);
        Assert.Equal(WorkpieceState.Ng, wp.State);
    }

    [Fact]
    public void Scrap_OverridesAnyState()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(true, null);
        wp.Scrap("外观不良");
        Assert.Equal(WorkpieceState.Scrapped, wp.State);

        // 作废是终态：之后再判通过或失败都不改变状态，也不写入 NgReason
        wp.Judge(false, "作废后又报失败");
        Assert.Equal(WorkpieceState.Scrapped, wp.State);
        Assert.Null(wp.NgReason);
        wp.Judge(true, null);
        Assert.Equal(WorkpieceState.Scrapped, wp.State);

        // 从 Ng 报废同样成立
        var wp2 = new Workpiece("WP-2", 0);
        wp2.Judge(false, "LCD 不亮");
        wp2.Scrap("报废");
        Assert.Equal(WorkpieceState.Scrapped, wp2.State);
    }

    [Fact]
    public void RecordTest_AppendsWithoutChangingState()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.RecordTest("LCD测试1", "LCD测试", true, "OK", 42);
        wp.RecordTest("LCD测试1", "亮点", false, "有亮点", 43);
        Assert.Equal(2, wp.Tests.Count);
        Assert.Equal(WorkpieceState.Pending, wp.State);
        Assert.Equal("LCD测试1", wp.Tests[0].Station);
        Assert.Equal("LCD测试", wp.Tests[0].Item);
        Assert.True(wp.Tests[0].Pass);
        Assert.Equal("OK", wp.Tests[0].Detail);
        Assert.Equal(42, wp.Tests[0].AtTick);
        Assert.False(wp.Tests[1].Pass);
        Assert.Equal(43, wp.Tests[1].AtTick);          // 追加顺序
    }

    [Fact]
    public void SetCodeAndProCode_AreReadBack()
    {
        var wp = new Workpiece("WP-1", 7);
        wp.SetCode("SN-123");
        wp.SetProCode("PRO-9");
        Assert.Equal("SN-123", wp.Code);
        Assert.Equal("PRO-9", wp.ProCode);
        Assert.Equal(7, wp.CreatedTick);
    }
}

public class WorkpieceTrackerTests
{
    static WorkpieceTracker NewTracker()
    {
        return new WorkpieceTracker(new[] { (StationId.LcdBelt1, 2), (StationId.BlackBelt, 2) });
    }

    [Fact]
    public void Create_MakesWorkpieceFindable()
    {
        var t = NewTracker();
        var wp = t.Create("WP-1", 0);
        Assert.Same(wp, t.Find("WP-1"));
        Assert.Empty(t.Active);            // 创建不等于上机
    }

    [Fact]
    public void Create_RejectsDuplicateAndBlankId()
    {
        var t = NewTracker();
        t.Create("WP-1", 0);
        Assert.Throws<ArgumentException>(() => t.Create("WP-1", 5));
        Assert.Throws<ArgumentException>(() => t.Create(null, 0));
        Assert.Throws<ArgumentException>(() => t.Create("", 0));
    }

    [Fact]
    public void TryPlace_OccupiedSlot_ReturnsFalseAndKeepsFirst()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a));
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, b));
        Assert.True(t.TryGet(StationId.LcdBelt1, 0, out var got));
        Assert.Same(a, got);               // 槽位内容未被覆盖
        Assert.Same(b, t.Find("B"));       // B 仍在 _byId，只是没上机
    }

    [Fact]
    public void TryPlace_SameWorkpieceAgain_ReturnsFalse()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a));
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, a));        // 同名槽位
        Assert.False(t.TryPlace(StationId.LcdBelt1, 1, a));        // 换槽位也不行
        Assert.Single(t.Active);
    }

    [Fact]
    public void TryPlace_UnknownStation_Throws()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        Assert.Throws<ArgumentException>(() => t.TryPlace(StationId.CamBelt, 0, a));
    }

    [Fact]
    public void TryPlace_LaneOutOfRange_Throws()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryPlace(StationId.LcdBelt1, 2, a));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryPlace(StationId.LcdBelt1, -1, a));
    }

    [Fact]
    public void TryGet_EmptySlot_ReturnsFalse()
    {
        var t = NewTracker();
        Assert.False(t.TryGet(StationId.LcdBelt1, 0, out var wp));
        Assert.Null(wp);
    }

    [Fact]
    public void TryRemove_ClearsSlotButKeepsFindable()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        Assert.True(t.TryRemove(StationId.LcdBelt1, 0, out var got));
        Assert.Same(a, got);
        Assert.False(t.TryLocate("A", out _, out _));
        Assert.Same(a, t.Find("A"));       // _byId 只增不减
        Assert.Empty(t.Active);
    }

    [Fact]
    public void Active_IsOrderedByStationThenLane()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0); var c = t.Create("C", 0);
        t.TryPlace(StationId.BlackBelt, 1, c);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.TryPlace(StationId.LcdBelt1, 1, b);
        Assert.Equal(new[] { "A", "B", "C" }, t.Active.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void Clear_EmptiesSlotsAndIndex()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.Clear();
        Assert.Empty(t.Active);
        Assert.Null(t.Find("A"));
    }

    [Fact]
    public void TryLocate_Placed_ReturnsStationAndLane()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.BlackBelt, 1, a);
        Assert.True(t.TryLocate("A", out var station, out var lane));
        Assert.Equal(StationId.BlackBelt, station);
        Assert.Equal(1, lane);
    }

    [Fact]
    public void TryGetAndTryRemove_ValidateStationAndLane()
    {
        var t = NewTracker();
        Assert.Throws<ArgumentException>(() => t.TryGet(StationId.CamBelt, 0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryGet(StationId.LcdBelt1, 5, out _));
        Assert.Throws<ArgumentException>(() => t.TryRemove(StationId.CamBelt, 0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryRemove(StationId.LcdBelt1, 5, out _));
    }

    [Fact]
    public void TryRemove_EmptySlot_ReturnsFalse()
    {
        var t = NewTracker();
        Assert.False(t.TryRemove(StationId.LcdBelt1, 0, out var got));
        Assert.Null(got);
    }

    [Fact]
    public void Clear_KeepsStationRegistration()
    {
        var t = NewTracker();
        t.Clear();
        Assert.Throws<ArgumentException>(
            () => t.TryPlace(StationId.CamBelt, 0, t.Create("X", 0)));   // 回原不清注册表
        Assert.Throws<ArgumentOutOfRangeException>(
            () => t.TryPlace(StationId.LcdBelt1, 5, t.Create("Y", 0)));
    }

    [Fact]
    public void Clear_DropsReverseIndex()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.Clear();
        // Clear 后旧工件作废（_byId 已清），重新 Create 一个同 ID 的新工件必须能上机，
        // 说明 _placement 没有把旧引用扣住。
        var a2 = t.Create("A", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a2));
    }

    [Fact]
    public void Active_OrdersByLaneWithinSameStation()
    {
        var t = NewTracker();
        var low = t.Create("LOW", 0); var high = t.Create("HIGH", 0);
        t.TryPlace(StationId.LcdBelt1, 1, high);      // 先放高流道
        t.TryPlace(StationId.LcdBelt1, 0, low);       // 后放低流道
        Assert.Equal(new[] { "LOW", "HIGH" }, t.Active.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void TryPlace_Failed_DoesNotRecordPlacement()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, b));      // 目标被占
        Assert.False(t.TryLocate("B", out _, out _));            // 失败不得留下反向索引
        Assert.Single(t.Active);
    }

    [Fact]
    public void TryPlace_AlreadyPlacedToOccupiedSlot_KeepsOriginalPlacement()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.TryPlace(StationId.BlackBelt, 0, b);
        Assert.False(t.TryPlace(StationId.BlackBelt, 0, a));     // a 想挪过去，目标被占
        Assert.True(t.TryGet(StationId.LcdBelt1, 0, out var still));
        Assert.Same(a, still);                                   // 原槽位不变
        Assert.True(t.TryLocate("A", out var st, out var ln));
        Assert.Equal(StationId.LcdBelt1, st);                    // 反向索引仍指原处
        Assert.Equal(0, ln);
    }

    [Fact]
    public void TryPlace_ForeignWorkpiece_ReturnsFalse()
    {
        var t = NewTracker();
        var foreign = new Workpiece("X", 0);                     // 不是本 tracker 造的
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, foreign));
        Assert.Empty(t.Active);

        // 同一个 ID 也不能用另一个实例顶替，否则 ID 唯一性会被绕过
        var real = t.Create("Y", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, real));
        t.TryRemove(StationId.LcdBelt1, 0, out _);
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, new Workpiece("Y", 0)));
    }

    [Fact]
    public void RegisterStation_RejectsDuplicateAndNonPositiveLaneCount()
    {
        var t = NewTracker();
        Assert.Throws<ArgumentException>(() => t.RegisterStation(StationId.LcdBelt1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.RegisterStation(StationId.Pick, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.RegisterStation(StationId.Pick, -1));
    }
}

public class StepStationJobQueueTests
{
    sealed class JobStation : StepStationBase
    {
        public JobStation() : base(StationId.NgBelt, 2) { }
        public List<string> Fired = new List<string>();
        public void Track(int lane, Workpiece wp, Func<bool> done, Action<StationContext, Workpiece> cb)
            => TrackJob(lane, wp, done, cb);
        public int Drain(StationContext ctx, int lane) => DrainCompletedJobs(ctx, lane);
        protected override void OnTick(StationContext ctx) { }
    }

    static StationContext NewContext(WorkpieceTracker t)
    {
        var c = new VirtualClock();
        return new StationContext(StationId.NgBelt, 0, c.Now, 20,
            new SimulatedIoBus(new WiringMap()), null, null, null, new AlarmCenter(), null, t);
    }

    static (JobStation s, StationContext ctx, WorkpieceTracker t) NewJobStation()
    {
        var t = new WorkpieceTracker();
        var ctx = NewContext(t);
        var s = new JobStation();
        s.Init(ctx);
        return (s, ctx, t);
    }

    [Fact]
    public void Drain_ReturnsZero_WhileNotCompleted()
    {
        var (s, ctx, t) = NewJobStation();
        var done = false;
        s.Track(0, t.Create("A", 0), () => done, (c, w) => { });
        Assert.Equal(0, s.Drain(ctx, 0));
    }

    [Fact]
    public void Drain_FiresCallbackWithSameWorkpiece()
    {
        var (s, initCtx, t) = NewJobStation();
        var wp = t.Create("A", 0);
        var done = false; var seen = (Workpiece)null; var seenCtx = (StationContext)null;
        s.Track(0, wp, () => done, (c, w) => { seen = w; seenCtx = c; });
        done = true;

        // 真实调度每 tick 都会新建 ctx：这里换一个实例，证明回调拿到的是本次传入的那个，
        // 而不是 Init 时暂存下来的 _current（那样这里会收到过期的 initCtx）。
        var ctx = NewContext(t);
        Assert.NotSame(initCtx, ctx);
        Assert.Equal(1, s.Drain(ctx, 0));
        Assert.Same(wp, seen);
        Assert.Same(ctx, seenCtx);
    }

    [Fact]
    public void Drain_FiresInStartOrder_WhenCompletingOutOfOrder()
    {
        var (s, ctx, t) = NewJobStation();
        var done = new[] { false, false, false };
        s.Track(0, t.Create("A", 0), () => done[0], (c, w) => s.Fired.Add("A"));
        s.Track(0, t.Create("B", 0), () => done[1], (c, w) => s.Fired.Add("B"));
        s.Track(0, t.Create("C", 0), () => done[2], (c, w) => s.Fired.Add("C"));

        done[2] = true;                        // C 先完成（后发先至）
        Assert.Equal(0, s.Drain(ctx, 0));      // A 未完，C 不得越过
        Assert.Empty(s.Fired);

        done[0] = true;
        Assert.Equal(1, s.Drain(ctx, 0));
        Assert.Equal(new[] { "A" }, s.Fired.ToArray());

        done[1] = true;
        Assert.Equal(2, s.Drain(ctx, 0));      // B、C 一起放出，仍按发起序
        Assert.Equal(new[] { "A", "B", "C" }, s.Fired.ToArray());
    }

    [Fact]
    public void Drain_IsLaneScoped()
    {
        var (s, ctx, t) = NewJobStation();
        var done = true;
        s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
        Assert.Equal(0, s.Drain(ctx, 1));
        Assert.Empty(s.Fired);
        Assert.Equal(1, s.Drain(ctx, 0));      // lane 1 的调用不得动 lane 0 的队列
    }

    [Fact]
    public void HomeReset_ClearsQueue_AndNoCallbackFires()
    {
        var (s, ctx, t) = NewJobStation();
        var done = true;                       // 已完成但尚未回收，回原时必须被清掉而不是被放出
        s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
        s.HomeReset(ctx);
        Assert.Empty(s.Fired);                 // 清队列不得触发任何回调
        Assert.Equal(0, s.Drain(ctx, 0));
        Assert.Empty(s.Fired);
    }

    [Fact]
    public void OnFault_KeepsQueue()
    {
        var (s, ctx, t) = NewJobStation();
        var done = true;                       // 已完成但尚未回收，报警期间同样不得被提前放出
        s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
        s.OnFault(ctx);
        Assert.Empty(s.Fired);                 // 报警期间不触发回调，队列留待恢复后回收
        Assert.Equal(1, s.Drain(ctx, 0));
        Assert.Equal(new[] { "A" }, s.Fired.ToArray());
    }
}

public class SchedulerWorkpieceWiringTests
{
    sealed class TrackerProbeStation : IStation
    {
        public TrackerProbeStation(StationId id, int lanes)
        {
            Id = id;
            LaneCount = lanes;
            Lanes = new LaneState[lanes];
            for (int i = 0; i < lanes; i++) Lanes[i] = new LaneState();
        }
        public StationId Id { get; }
        public int LaneCount { get; }
        public string DisplayName { get { return Id.ToString(); } }
        public LaneState[] Lanes { get; }
        public bool IsHomeDone { get { return true; } }
        /// <summary>工站在 Tick 里造出的工件，供用例观测 ctx 是否真的拿到了 tracker。</summary>
        public Workpiece CreatedWorkpiece;
        public void Init(StationContext ctx) { }
        public void HomeReset(StationContext ctx) { }
        /// <summary>每 tick 都会造同一个 ID 的工件，因此本桩只允许 tick 一次：
        /// 第二次会在 WorkpieceTracker.Create 里因 ID 重复抛 ArgumentException。</summary>
        public void Tick(StationContext ctx) { CreatedWorkpiece = ctx.CreateWorkpiece("P1"); }
        public void OnFault(StationContext ctx) { }
        public void OnResume(StationContext ctx) { }
    }

    static TickScheduler NewScheduler(WorkpieceTracker t, TrackerProbeStation probe = null)
    {
        var c = new VirtualClock();
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);   // 只有 Homing/Running 才跑工站
        return new TickScheduler(new IStation[] { probe ?? new TrackerProbeStation(StationId.NgBelt, 1) },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20,
            workpieces: t);
    }

    [Fact]
    public void Scheduler_RegistersStationsWithTracker()
    {
        // 用 2 流道的站：注册时若把流道数写死成 1，1 号流道会不存在，下面第一条断言先红。
        var t = new WorkpieceTracker();
        NewScheduler(t, new TrackerProbeStation(StationId.NgBelt, 2));

        // 注册了，且流道数取自工站声明的 LaneCount（不是写死的 1）
        Assert.True(t.TryPlace(StationId.NgBelt, 1, t.Create("Y", 0)));
        // 越界流道仍拒绝
        Assert.Throws<ArgumentOutOfRangeException>(
            () => t.TryPlace(StationId.NgBelt, 2, t.Create("Z", 0)));
        // 未注册站仍拒绝
        Assert.Throws<ArgumentException>(
            () => t.TryPlace(StationId.CamBelt, 0, t.Create("X", 0)));
    }

    [Fact]
    public void Scheduler_Workpieces_IsSameInstance()
    {
        var t = new WorkpieceTracker();
        Assert.Same(t, NewScheduler(t).Workpieces);
    }

    [Fact]
    public void Scheduler_NullTracker_WorkpiecesIsNull()
    {
        Assert.Null(NewScheduler(null).Workpieces);
    }

    [Fact]
    public void Scheduler_PassesTrackerToStationContext()
    {
        // 属性相等测不到「每拍 ctx 有没有带上 tracker」——NewContext 忘了补第 11 参时，前三个用例全绿。
        // 用「工站里能建出工件」来观测：ctx 的 Workpieces 为 null 时 CreateWorkpiece 会抛 InvalidOperationException。
        var t = new WorkpieceTracker();
        var probe = new TrackerProbeStation(StationId.NgBelt, 1);
        var sch = NewScheduler(t, probe);
        sch.Tick();
        Assert.NotNull(probe.CreatedWorkpiece);
        Assert.Same(probe.CreatedWorkpiece, t.Find("P1"));
    }
}
