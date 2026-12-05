using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Simulation;
using Xunit;

public class SchedulerTests
{
    sealed class RecordingStation : IStation
    {
        public List<string> Trace;
        public StationId Id { get; }
        public int LaneCount => 1;
        public string DisplayName => Id.ToString();
        public LaneState[] Lanes { get; } = new[] { new LaneState() };
        public bool IsHomeDone => true;
        public Action<StationContext> OnTickAction;
        public RecordingStation(StationId id, List<string> trace) { Id = id; Trace = trace; }
        public void Init(StationContext ctx) { }
        public void HomeReset(StationContext ctx) { }
        public void Tick(StationContext ctx) { Trace.Add(Id.ToString()); OnTickAction?.Invoke(ctx); }
        public void OnFault(StationContext ctx) { Trace.Add(Id + ":fault"); }
        public void OnResume(StationContext ctx) { }
    }

    static (TickScheduler s, List<string> trace, VirtualClock c, AlarmCenter a, MachinePhaseMachine m) New(params StationId[] ids)
    {
        var trace = new List<string>();
        var stations = ids.Select(i => (IStation)new RecordingStation(i, trace)).ToArray();
        var c = new VirtualClock();
        var a = new AlarmCenter();
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);   // 只有 Homing/Running 才跑工站，Idle 下什么都没发生
        var s = new TickScheduler(stations, new SimulatedIoBus(new WiringMap()),
            new SimulatedMotionSystem(c), new ScriptedVision(c), new ScriptedDeviceChannel(c),
            c, m, a, 20);
        return (s, trace, c, a, m);
    }

    [Fact]
    public void Stations_TickInDeclarationOrder()
    {
        var (s, trace, _, _, _) = New(StationId.Pick, StationId.NgBelt, StationId.InBelt);
        s.Tick();
        Assert.Equal(new[] { "Pick", "NgBelt", "InBelt" }, trace);
    }

    [Fact]
    public void Tick_AdvancesClockByTickPeriod()
    {
        var (s, _, c, _, _) = New(StationId.Pick);
        s.Tick();
        s.Tick();
        Assert.Equal(TimeSpan.FromMilliseconds(40), c.Now);
    }

    [Fact]
    public void AlarmMidTick_StopsRemainingStations()
    {
        var trace = new List<string>();
        var a = new AlarmCenter();
        var c = new VirtualClock();
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);   // Idle → Faulted 不在转换表，必须从 Running 起跑
        var s1 = new RecordingStation(StationId.Pick, trace)
        { OnTickAction = ctx => ctx.RaiseAlarm(AlarmCatalog.AxisPositionFailed, "boom", 0, 0, AXIS.PickY) };
        var s2 = new RecordingStation(StationId.NgBelt, trace);
        var sch = new TickScheduler(new IStation[] { s1, s2 },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, a, 20);

        var r = sch.Tick();

        Assert.True(r.FaultedMidTick);
        Assert.Equal(MachineState.Faulted, m.Current);
        Assert.Equal(1, r.StationsExecuted);
        Assert.DoesNotContain("NgBelt", trace);
        Assert.Contains("Pick:fault", trace);
        Assert.Contains("NgBelt:fault", trace);
    }

    [Fact]
    public void EStopped_SkipsAllStations()
    {
        var (s, trace, _, _, m) = New(StationId.Pick, StationId.NgBelt);
        m.ForceEmergencyStop();
        var r = s.Tick();
        Assert.Empty(trace);
        Assert.Equal(0, r.StationsExecuted);
        Assert.Equal(MachineState.EStopped, r.State);
    }

    [Fact]
    public void Tick_RecordsMaxDurationPerStation()
    {
        var (s, _, _, _, _) = New(StationId.Pick);
        s.Tick();
        Assert.True(s.MaxTickDuration.ContainsKey(StationId.Pick));
    }

    [Fact]
    public void StuckStation_IsWarned_OnlyAfterThreshold()
    {
        var trace = new List<string>();
        var c = new VirtualClock();
        var st = new RecordingStation(StationId.Pick, trace);  // Step 永不变化
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        var sch = new TickScheduler(new IStation[] { st },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };
        for (int i = 0; i < 5; i++) sch.Tick();
        Assert.Empty(sch.StuckWarnings);      // 首次观测计 1，连续 5 次尚未「超过 5」
        sch.Tick();
        Assert.NotEmpty(sch.StuckWarnings);   // 连续 6 次
    }

    [Fact]
    public void EStopped_DoesNotAccumulateStuckTicks()
    {
        // 急停期间工站不跑、步骤号当然不变。若照样累积，一次十秒停机就会在下次
        // 启动瞬间喷出一堆假的「卡在 step」。停机 tick 必须冻结计数。
        var trace = new List<string>();
        var c = new VirtualClock();
        var st = new RecordingStation(StationId.Pick, trace);
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        var sch = new TickScheduler(new IStation[] { st },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };

        sch.Tick();                                   // 计数 1
        m.ForceEmergencyStop();
        for (int i = 0; i < 20; i++) sch.Tick();       // 全部冻结
        Assert.Empty(sch.StuckWarnings);

        m.EmergencyReleased = true;
        m.TryTransition(MachineState.Idle, out _);
        for (int i = 0; i < 4; i++) sch.Tick();        // 计数回到 5，仍不超阈值
        Assert.Empty(sch.StuckWarnings);
    }

    [Fact]
    public void StuckWarning_IsRecordedOncePerStep()
    {
        var trace = new List<string>();
        var c = new VirtualClock();
        var st = new RecordingStation(StationId.Pick, trace);
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        var sch = new TickScheduler(new IStation[] { st },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };

        for (int i = 0; i < 40; i++) sch.Tick();
        Assert.Single(sch.StuckWarnings);
    }

    sealed class SnapshotProbeSafety : ISafetyEvaluator
    {
        readonly IIoBus _io;
        public bool SawEmergency;
        public SnapshotProbeSafety(IIoBus io) { _io = io; }
        public SafetyResult Evaluate()
        {
            SawEmergency = _io.Read(INPUT.急停);
            return new SafetyResult(false, false, false, false, null);
        }
    }

    [Fact]
    public void Safety_SeesThisTicksSnapshot_NotThePreviousOne()
    {
        // 安全评估必须排在 BeginSnapshot 之后，它判断的是"这一拍"的急停状态。
        // 挪到前面，它读到的就是上一拍的镜像，急停整体晚一拍才生效。
        var c = new VirtualClock();
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        io.BeginSnapshot();                        // 上一拍：急停正常
        var probe = new SnapshotProbeSafety(io);
        var sch = new TickScheduler(new IStation[0], io, new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            new MachinePhaseMachine(), new AlarmCenter(), 20, null, probe);

        io.SetInput(INPUT.急停, false);             // 本拍：急停断开
        sch.Tick();

        Assert.False(probe.SawEmergency);           // 必须看到本拍快照
    }

    [Theory]
    [InlineData(MachineState.Idle)]
    [InlineData(MachineState.Ready)]
    [InlineData(MachineState.Paused)]
    [InlineData(MachineState.Faulted)]
    public void NonHomingAndRunning_DoNotTickStations(MachineState state)
    {
        // Ready 是「已回原待启动」、Paused 是「人工暂停」、Faulted 是「等复位」、Idle 是「未回原」。
        // 这四种状态下跑工站，暂停与故障就形同虚设：门一开料照样流，界面却显示已暂停。
        var trace = new List<string>();
        var c = new VirtualClock();
        var m = new MachinePhaseMachine();
        AdvanceTo(m, state);
        Assert.Equal(state, m.Current);
        var s = new TickScheduler(new IStation[] { new RecordingStation(StationId.Pick, trace), new RecordingStation(StationId.NgBelt, trace) },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };

        var r0 = s.Tick();
        for (int i = 0; i < 39; i++) s.Tick();

        Assert.Empty(trace);
        Assert.Empty(s.StuckWarnings);
        // 停机期间步骤号当然不变，卡步计数必须冻结
        Assert.Equal(0, r0.StationsExecuted);
        Assert.Equal(state, r0.State);
    }

    [Fact]
    public void DuplicateStationId_IsRejected()
    {
        // 两站同名时 _maxTickDuration 与 _laneTracking 会互相覆盖，症状是"某站永远不卡步"或"某站耗时忽大忽小"，
        // 排查时几乎不可能联想到构造参数。构造期就拒绝。
        var c = new VirtualClock();
        var trace = new List<string>();
        var stations = new IStation[] { new RecordingStation(StationId.Pick, trace), new RecordingStation(StationId.Pick, trace) };
        var m = new MachinePhaseMachine();
        Assert.Throws<ArgumentException>(() => new TickScheduler(stations,
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20));
    }

    static void AdvanceTo(MachinePhaseMachine m, MachineState target)
    {
        if (target == MachineState.Idle)
            return;
        Assert.True(m.TryTransition(MachineState.Homing, out _));
        if (target == MachineState.Homing)
            return;

        if (target == MachineState.Faulted)
        {
            Assert.True(m.TryTransition(MachineState.Faulted, out _));
            return;
        }

        Assert.True(m.TryTransition(MachineState.Ready, out _));
        if (target == MachineState.Ready)
            return;

        Assert.True(m.TryTransition(MachineState.Running, out _));
        if (target == MachineState.Paused)
            Assert.True(m.TryTransition(MachineState.Paused, out _));
    }

    [Fact]
    public void TickResult_ReportsCountAndState()
    {
        var (s, _, _, _, m) = New(StationId.Pick, StationId.NgBelt);   // New 里已转到 Homing
        var r = s.Tick();
        Assert.Equal(2, r.StationsExecuted);
        Assert.Equal(MachineState.Homing, r.State);
        Assert.False(r.FaultedMidTick);
    }
}
