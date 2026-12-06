using System;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using MotionSimulator.Simulation;
using Xunit;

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
