using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using MotionSimulator.Simulation;
using Xunit;

public class EndToEndTests
{
    static ScenarioRunner NewScenario()
    {
        var r = new ScenarioRunner(20);
        r.AddStation(new DummyStation(StationId.Pick, 1, INPUT.启动, OUTPUT.启动按钮灯));
        r.AddStation(new DummyStation(StationId.LcdBelt1, 2, INPUT.启动, OUTPUT.LCD测试1_1光源开启));
        r.Build();
        return r;
    }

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
    public void FullCycle_ReachesAllStates_UnderOneVirtualSecond()
    {
        var r = NewScenario();
        Assert.Equal(MachineState.Idle, r.Machine.Current);

        r.Home();
        Assert.Equal(MachineState.Ready, r.Machine.Current);

        r.Start();
        Assert.Equal(MachineState.Running, r.Machine.Current);
        r.RunUntil(() => r.Clock.Now > TimeSpan.FromMilliseconds(300), 100);

        // 报警 → Faulted（工站报警由报警中心置位，调度器下一拍检测到）
        r.Alarms.Raise(TestAlarm(StationId.Pick, 0, 0));
        r.Step();
        Assert.Equal(MachineState.Faulted, r.Machine.Current);

        // Faulted 只能回 Idle，且不能直接起机
        Assert.True(r.Machine.TryTransition(MachineState.Idle, out _));
        Assert.False(r.Machine.TryTransition(MachineState.Running, out _));

        r.Alarms.Clear();
        r.Home();
        Assert.Equal(MachineState.Ready, r.Machine.Current);
        r.Start();
        Assert.Equal(MachineState.Running, r.Machine.Current);

        r.Pause();
        Assert.Equal(MachineState.Paused, r.Machine.Current);
        r.Resume();
        Assert.Equal(MachineState.Running, r.Machine.Current);

        Assert.True(r.Clock.Now < TimeSpan.FromSeconds(1),
            $"虚拟时间应小于 1 秒，实际 {r.Clock.Now}");
    }

    [Fact]
    public void EmergencyStop_OverridesRunning_AndRequiresHoming()
    {
        var r = NewScenario();
        r.Home(); r.Start();

        r.Io.SetInput(INPUT.急停, false);
        r.Step();
        Assert.Equal(MachineState.EStopped, r.Machine.Current);

        r.Io.SetInput(INPUT.急停, true);
        r.Step();                                    // 释放沿，置 EmergencyReleased
        Assert.True(r.Machine.EmergencyReleased);
        Assert.Equal(MachineState.EStopped, r.Machine.Current);   // 不自动恢复

        Assert.True(r.Machine.TryTransition(MachineState.Idle, out _));
        Assert.False(r.Machine.TryTransition(MachineState.Running, out _));   // 必须先回原
        r.Home();
        Assert.Equal(MachineState.Ready, r.Machine.Current);
    }

    static AlarmRecord TestAlarm(StationId station, int lane, int step) => new AlarmRecord
    {
        Code = AlarmCatalog.AxisPositionFailed,
        Message = "测试注入",
        Station = station,
        Lane = lane,
        Step = step,
        At = TimeSpan.Zero,
        AxisPositions = new double[0],
        InputSnapshot = new bool[0],
        LegacyCode = 250
    };

    [Fact]
    public void TwoRuns_ProduceIdenticalRecords()
    {
        var a = NewScenario(); a.Home(); a.Start();
        a.RunUntil(() => a.StepRecords().Count > 100, 500);
        a.Alarms.Raise(TestAlarm(StationId.Pick, 0, 0));
        for (int i = 0; i < 5; i++) a.Step();

        var b = NewScenario(); b.Home(); b.Start();
        b.RunUntil(() => b.StepRecords().Count > 100, 500);
        b.Alarms.Raise(TestAlarm(StationId.Pick, 0, 0));
        for (int i = 0; i < 5; i++) b.Step();

        // 两次运行的报警序列完全相同，累积记法也照样一致，纯比对分辨不出记法差别：
        // "本拍新增"的定义就是一条报警只落在它出现的那一拍，必须单独钉住。
        var withAlarm = a.StepRecords().Where(x => x.Alarms.Length > 0).ToArray();
        Assert.True(withAlarm.Length == 1, "报警应只出现在新增它的那一拍，实际出现在 " + withAlarm.Length + " 拍（共 " + a.StepRecords().Count + " 拍记录）");
        Assert.True(new ReplayPlayer(a.Recorder.Records).Matches(new ReplayPlayer(b.Recorder.Records)));
    }

    [Fact]
    public void PauseResume_ContinuesFromCurrentStep()
    {
        var r = NewScenario();
        r.Home(); r.Start();
        r.Io.SetInput(INPUT.启动, true);
        r.RunUntil(() => r.Io.ReadOutput(OUTPUT.启动按钮灯), 50);
        var before = r.StepRecords().Last().Steps.ToArray();
        Assert.Contains(before, s => s > 0);   // 前提：确实已经推进过步骤，且灯已亮
        r.Pause();
        // 安全输出必须在暂停当场熄灭：TurnOffAll 只写缓冲，不在这里提交就没有任何 tick 会替它提交。
        Assert.False(r.Io.ReadOutput(OUTPUT.启动按钮灯));
        r.Resume();
        r.Step();                              // 恢复后再跑一拍
        var after = r.StepRecords().Last().Steps.ToArray();

        // B1：从当前步继续，不得回到 0 重头开始
        for (int i = 0; i < before.Length; i++)
            Assert.True(after[i] >= before[i], $"lane{i} 步骤从 {before[i]} 倒退到 {after[i]}");
    }

    [Fact]
    public void Home_DoesNotBecomeReady_UntilEveryStationDone()
    {
        var r = new ScenarioRunner(20);
        r.AddStation(new DummyStation(StationId.Pick, 1, INPUT.启动, OUTPUT.启动按钮灯));
        r.AddStation(new DelayedHomeStation(StationId.LcdBelt1, 2, homeTicks: 50));
        r.Build();

        r.Machine.TryTransition(MachineState.Homing, out _);
        foreach (var s in r.Stations) s.HomeReset(null);

        for (int i = 0; i < 20; i++) r.Step();
        Assert.False(r.Stations[1].IsHomeDone);
        Assert.NotEqual(MachineState.Ready, r.Machine.Current);   // 慢站未完成，不得 Ready

        for (int i = 0; i < 40; i++) r.Step();
        Assert.True(r.Stations[1].IsHomeDone);
        Assert.Equal(MachineState.Ready, r.Machine.Current);
    }

    [Fact]
    public void Stations_FollowRegistryOrder()
    {
        // 注册表自称执行顺序的唯一权威，但没有任何机制强制实例数组遵循它：AddStation 可以按任意顺序调。
        // 这条测试把"照 All 的顺序造站"这个用法钉住 —— 顺序错了不会报警，只会让整机节拍悄悄变掉。
        var r = new ScenarioRunner(20);
        foreach (var d in StationRegistry.All)
            r.AddStation(new DummyStation(d.Id, d.Lanes, INPUT.启动, OUTPUT.启动按钮灯));
        r.Build();

        Assert.Equal(StationRegistry.All.Select(d => d.Id), r.Stations.Select(s => s.Id));
        Assert.Equal(StationRegistry.TotalInstances, r.Stations.Sum(s => s.LaneCount));
    }

    [Fact]
    public void Build_WithNoStations_IsRejected()
    {
        // 空工站集会让回原完成判据空真，整机第一拍就以"全部已回原"的假象进入待启动。
        var r = new ScenarioRunner(20);
        Assert.Throws<InvalidOperationException>(() => r.Build());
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

        r.Alarms.Raise(TestAlarm(StationId.LcdBelt1, 0, 0));   // 复用本文件既有辅助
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
        // HomeReset 里上的件会被 B16 的清表作废，故只断言钩子本身没抛（probe 在钩子内已核对表可读）。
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

    [Fact]
    public void Step_AdvancesExactlyOneTick()
    {
        var r = NewScenario();
        r.Home();
        var before = r.Clock.Now;
        var n0 = r.Recorder.Records.Count;

        var result = r.Step();

        Assert.Equal(r.TickMs, (int)(r.Clock.Now - before).TotalMilliseconds);
        Assert.Equal(1, r.Recorder.Records.Count - n0);
        Assert.Equal(result.Tick, r.Recorder.Records[r.Recorder.Records.Count - 1].Tick);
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
        public void HomeReset(StationContext ctx) { Place(ctx, "HOMERESET", 1); }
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

    sealed class DelayedHomeStation : StepStationBase
    {
        readonly int _homeTicks;
        int _remaining;
        public DelayedHomeStation(StationId id, int lanes, int homeTicks) : base(id, lanes)
        {
            _homeTicks = homeTicks;
            _remaining = homeTicks;
        }
        protected override void OnHomeReset(StationContext ctx) { _remaining = _homeTicks; }
        protected override void OnTick(StationContext ctx)
        {
            if (_remaining-- <= 0) SetHomeDone(true);
        }
    }
}
