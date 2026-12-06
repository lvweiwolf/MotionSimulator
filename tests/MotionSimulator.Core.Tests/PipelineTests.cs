using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using MotionSimulator.Simulation;
using Xunit;

public class PipelineTests
{
    static ScenarioRunner NewPipeline(out PipelineUpstream up, out PipelineDownstream down)
    {
        up = new PipelineUpstream();
        down = new PipelineDownstream();
        var r = new ScenarioRunner();
        r.AddStation(up);
        r.AddStation(down);
        r.Build();
        r.Home();      // Idle → Homing → Ready，同时清空位置表
        return r;
    }

    [Fact]
    public void Pipeline_UpstreamReleasesBeforeVerdict_DownstreamSeesLateNg()
    {
        var r = NewPipeline(out var up, out var down);
        r.Start();
        var wp = r.Workpieces.Create("WP-1", 0);
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt1, 0, wp));

        int guard = 0;
        while (up.Handed == null && guard++ < 20) r.Step();

        Assert.Same(wp, up.Handed);                     // 已移交
        Assert.Same(wp, down.Seen);                     // 下游拿到同一实例（B11）
        Assert.Equal(WorkpieceState.Pending, down.Seen.State);

        wp.Judge(false, "LCD 不亮");                     // 结论此刻才回来（B12）
        r.Step();
        Assert.Equal(WorkpieceState.Ng, down.Seen.State);
    }

    [Fact]
    public void Pipeline_DownstreamOccupied_UpstreamNeverReleases()
    {
        var r = NewPipeline(out var up, out _);
        r.Start();
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("BLOCK", 0)));
        var wp = r.Workpieces.Create("WP-1", 0);
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt1, 0, wp));

        for (int i = 0; i < 20; i++) r.Step();

        Assert.Null(up.Handed);
        Assert.True(r.Workpieces.TryGet(StationId.LcdBelt1, 0, out var still));
        Assert.Same(wp, still);                         // B14：上游槽位不变
    }

    [Fact]
    public void Alarm_DoesNotClearWorkpieceTable()
    {
        var r = NewPipeline(out _, out _);
        var wp = r.Workpieces.Create("WP-1", 0);
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt1, 0, wp));

        r.Alarms.Raise(EndToEndTests.TestAlarm(StationId.LcdBelt1, 0, 0));   // 复用本文件既有辅助
        r.Step();                                              // 同时覆盖 tick 路径（报警停机那一拍）

        Assert.Single(r.Workpieces.Active);             // B17
        Assert.Same(wp, r.Workpieces.Active[0]);
    }

    [Fact]
    public void Home_ClearsWorkpieceTable()
    {
        var r = NewPipeline(out _, out _);
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt1, 0, r.Workpieces.Create("WP-1", 0)));
        Assert.Single(r.Workpieces.Active);

        r.Home();                                       // Ready → Homing → Ready
        Assert.Empty(r.Workpieces.Active);              // B16
        Assert.Null(r.Workpieces.Find("WP-1"));
    }

    [Fact]
    public void Home_StationPlacedWorkpieceDuringHoming_TableIsEmptyAfterReturn()
    {
        // 工站在回原 tick 上件：第一次清表发生在回原 tick 之前，这一件会在清表之后写回。
        var r = new ScenarioRunner(20);
        r.AddStation(new HomeRepopulatingStation());
        r.Build();

        r.Home();

        Assert.Empty(r.Workpieces.Active);
        // Active 只看槽位；第二次 Clear 同时清了反查索引，这里一并锁住。
        Assert.Null(r.Workpieces.Find("HOME-REPOP"));
    }

    [Fact]
    public void Home_DiscardsJobsTrackedDuringHoming()
    {
        // Homing 期间调度器仍推工站，工站可能在这时登记新的在检作业；回原结束必须一并作废（B16）。
        var r = new ScenarioRunner(20);
        var s = new HomingJobStation();
        r.AddStation(s);
        r.Build();
        r.Home();
        Assert.Equal(1, s.Tracked);
        Assert.Equal(0, s.Queued);
    }

    [Fact]
    public void Home_ClearsBeforeFirstHomingTick()
    {
        // 第一次清表发生在回原 tick 之前：HomeReset 里上件的工件不得活到第一拍。
        var r = new ScenarioRunner(20);
        var s = new HomeResetPlacingStation();
        r.AddStation(s);
        r.Build();
        r.Home();
        Assert.Null(s.SeenOnFirstTick);
    }

    [Fact]
    public void Pipeline_UpstreamBlockedByDownstream_JobStillSettlesVerdict()
    {
        // spec §5.4.3：下游堵塞时检测结果照常经在检队列结算，工件留上游；放开后再移交。
        var up = new PipelineJobUpstream();
        var down = new PipelineDownstream();
        var r = new ScenarioRunner();
        r.AddStation(up);
        r.AddStation(down);
        r.Build();
        r.Home();
        r.Start();

        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("BLOCK", 0)));
        var wp = r.Workpieces.Create("WP-1", 0);
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt1, 0, wp));

        for (int i = 0; i < 10; i++) r.Step();
        Assert.Equal(1, up.Enqueued);            // 作业已登记
        Assert.Equal(0, up.Drained);             // 结论未回，未回收
        Assert.True(r.Workpieces.TryGet(StationId.LcdBelt1, 0, out var still));
        Assert.Same(wp, still);                  // 下游堵塞，工件留上游

        up.JobDone = true;                       // 结论回来了
        r.Step();
        Assert.Equal(1, up.Drained);             // 经在检队列结算（B15 顺序、spec §5.4.3）
        Assert.Equal(WorkpieceState.Ng, wp.State);
        Assert.True(r.Workpieces.TryGet(StationId.LcdBelt1, 0, out var stillNg));
        Assert.Same(wp, stillNg);                // 结算不移动工件

        // 放开下游后正常移交，下游拿到同一实例（B11）且已是 Ng（B12）
        r.Workpieces.TryRemove(StationId.LcdBelt2, 0, out _);
        for (int i = 0; i < 5; i++) r.Step();
        Assert.Same(wp, down.Seen);
        Assert.Equal(WorkpieceState.Ng, down.Seen.State);
    }

    [Fact]
    public void LifecycleHooks_SeeTheSameWorkpieceTable()
    {
        // Init / HomeReset / OnResume 的 ctx 与 tick 一样由 ScenarioRunner.NewContext 构造：
        // 三条路径任何一条漏传 tracker，钩子里的工件 API 就会抛 InvalidOperationException。
        var probe = new LifecycleProbeStation(StationId.LcdBelt1);
        var r = new ScenarioRunner(20);
        r.AddStation(probe);
        r.Build();
        Assert.NotNull(r.Workpieces.Find("INIT"));

        r.Home();
        // HomeReset 里上的件会被 B16 的清表作废，故只断言钩子本身没抛、且拿到的就是 runner 那张表。
        Assert.Empty(probe.Errors);

        r.Start();
        Assert.NotNull(r.Workpieces.Find("RESUME"));
        Assert.Empty(probe.Errors);
    }

    [Fact]
    public void Recorder_FlattensInStationAdditionOrder_NotEnumOrder()
    {
        var up = new PipelineUpstream();      // LcdBelt1，枚举 3
        var down = new PipelineDownstream();  // LcdBelt2，枚举 4
        var r = new ScenarioRunner(20);
        r.AddStation(down);                   // 添加序故意反枚举序：4 在前、3 在后
        r.AddStation(up);
        r.Build();

        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("A", 0)));
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt1, 0, r.Workpieces.Create("B", 0)));
        r.Step();

        // 录制按工站添加顺序展平：先 down(A)，后 up(B)。
        var last = r.Recorder.Records[r.Recorder.Records.Count - 1];
        Assert.Equal(new[] { "A", "B" }, last.Workpieces);
        // 位置表另有一套顺序（StationId 枚举序）：LcdBelt1(B) 在前、LcdBelt2(A) 在后。
        Assert.Equal(new[] { "B", "A" }, r.Workpieces.Active.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void Recorder_FlattensWorkpiecesInStationOrder()
    {
        var r = NewPipeline(out _, out _);
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("A", 0)));
        r.Step();

        var last = r.Recorder.Records[r.Recorder.Records.Count - 1];
        Assert.Equal(2, last.Workpieces.Length);        // 两站 × 各 1 道
        Assert.Equal("", last.Workpieces[0]);           // 上游空
        Assert.Equal("A", last.Workpieces[1]);          // 下游有
    }

    sealed class PipelineUpstream : StepStationBase
    {
        public PipelineUpstream() : base(StationId.LcdBelt1, 1) { }
        public Workpiece Handed;
        protected override void OnHomeReset(StationContext ctx) { SetHomeDone(true); }
        protected override void OnTick(StationContext ctx)
        {
            switch (Lanes[0].Step)
            {
                case 0:
                    if (ctx.Workpiece(0) != null) Goto(0, 10);
                    break;
                case 10:
                    var wp = ctx.Workpiece(0);
                    if (wp != null && ctx.TryTransfer(0, StationId.LcdBelt2, 0))
                    {
                        Handed = wp;
                        Goto(0, 0);
                    }
                    break;
            }
        }
    }

    sealed class PipelineDownstream : StepStationBase
    {
        public PipelineDownstream() : base(StationId.LcdBelt2, 1) { }
        public Workpiece Seen;
        protected override void OnHomeReset(StationContext ctx) { SetHomeDone(true); }
        protected override void OnTick(StationContext ctx) { Seen = ctx.Workpiece(0); }
    }

    /// <summary>生命周期探针：三条钩子各建一件工件并上机，记录任何「表不可用」的异常。</summary>
    sealed class LifecycleProbeStation : IStation
    {
        public LifecycleProbeStation(StationId id)
        {
            Id = id;
            // 三条钩子各占一条流道：HomeReset 先于清表发生，Init 上的件此时还占着 0 道。
            Lanes = new[] { new LaneState(), new LaneState(), new LaneState() };
        }

        public StationId Id { get; }
        public int LaneCount { get { return Lanes.Length; } }
        public string DisplayName { get { return Id.ToString(); } }
        public LaneState[] Lanes { get; }
        public bool IsHomeDone { get { return true; } }
        public List<Exception> Errors { get; } = new List<Exception>();

        public void Init(StationContext ctx) { Place(ctx, "INIT", 0); }

        // HomeReset 拿到的是另一个 StationContext 实例。0 道上 Init 放的件此时还没被清表作废，
        // 能读到它就说明两个钩子共享同一张表，也就是 ScenarioRunner.NewContext 传的是同一个 tracker。
        public void HomeReset(StationContext ctx)
        {
            if (ctx.Workpiece(0) == null)
                Errors.Add(new InvalidOperationException("HomeReset 与 Init 不是同一张表"));
            Place(ctx, "HOMERESET", 1);
        }

        public void Tick(StationContext ctx) { }
        public void OnFault(StationContext ctx) { }
        public void OnResume(StationContext ctx) { Place(ctx, "RESUME", 2); }

        void Place(StationContext ctx, string id, int lane)
        {
            try
            {
                var wp = ctx.CreateWorkpiece(id);
                if (!ctx.TryPlace(lane, wp) || !ReferenceEquals(wp, ctx.Workpiece(lane)))
                    Errors.Add(new InvalidOperationException("钩子里的工件没有落到同一张表：" + id));
            }
            catch (Exception ex)
            {
                Errors.Add(ex);
            }
        }
    }

    /// <summary>只在回原 tick 上件的工站：Homing 状态调度器仍会推站，用来锁住 Home() 返回后的表状态。</summary>
    sealed class HomeRepopulatingStation : StepStationBase
    {
        public HomeRepopulatingStation() : base(StationId.LcdBelt1, 1) { }
        protected override void OnTick(StationContext ctx)
        {
            var wp = ctx.CreateWorkpiece("HOME-REPOP");
            ctx.TryPlace(0, wp);
            SetHomeDone(true);
        }
    }

    /// <summary>回原期间登记在检作业的工站：验证回原结束后队列被清空（B16）。</summary>
    sealed class HomingJobStation : StepStationBase
    {
        public HomingJobStation() : base(StationId.LcdBelt1, 1) { }
        public int Tracked;
        public int Queued => QueuedJobCount(0);
        protected override void OnTick(StationContext ctx)
        {
            if (Tracked == 0)
            {
                TrackJob(0, ctx.CreateWorkpiece("HOME-JOB"), () => true, (c, w) => { });
                Tracked++;
            }
            SetHomeDone(true);
        }
    }

    /// <summary>在 HomeReset 里上件的工站：验证回原第一拍之前位置表已被清空（B16 的顺序）。</summary>
    sealed class HomeResetPlacingStation : StepStationBase
    {
        public HomeResetPlacingStation() : base(StationId.LcdBelt1, 1) { }
        public Workpiece SeenOnFirstTick;
        bool _seen;
        protected override void OnHomeReset(StationContext ctx)
        {
            var wp = ctx.CreateWorkpiece("HOME-RESET");
            ctx.TryPlace(0, wp);
            SetHomeDone(true);
        }
        protected override void OnTick(StationContext ctx)
        {
            if (!_seen)
            {
                _seen = true;
                SeenOnFirstTick = ctx.Workpiece(0);
            }
        }
    }

    /// <summary>下游堵塞时仍照常结算检测结果的工站：TrackJob → Drain 回调判 Ng，与移交解耦（spec §5.4.3）。</summary>
    sealed class PipelineJobUpstream : StepStationBase
    {
        public PipelineJobUpstream() : base(StationId.LcdBelt1, 1) { }
        public bool JobDone;
        public int Enqueued;
        public int Drained;
        protected override void OnHomeReset(StationContext ctx) { SetHomeDone(true); }
        protected override void OnTick(StationContext ctx)
        {
            switch (Lanes[0].Step)
            {
                case 0:
                    if (ctx.Workpiece(0) != null) Goto(0, 10);
                    break;
                case 10:
                    var wp = ctx.Workpiece(0);
                    if (wp == null) break;
                    if (Enqueued == 0)
                    {
                        TrackJob(0, wp, () => JobDone, (c, w) => w.Judge(false, "LCD 不亮"));
                        Enqueued++;
                    }
                    Drained += DrainCompletedJobs(ctx, 0);
                    if (ctx.TryTransfer(0, StationId.LcdBelt2, 0)) Goto(0, 0);
                    break;
            }
        }
    }
}
