using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Logging;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Simulation;
using Xunit;

public class SafetyTests
{
    class RecordingLogSink : ILogSink
    {
        public readonly List<LogEntry> Entries = new List<LogEntry>();

        public void Write(LogEntry entry) => Entries.Add(entry);

        public int CountOf(LogLevel level) => Entries.Count(e => e.Level == level);
    }

    static (SafetyEvaluator s, SimulatedIoBus io, MachinePhaseMachine m, AlarmCenter a, RecordingLogSink log, VirtualClock c) New()
    {
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        io.SetInput(INPUT.前安全门, true);
        io.SetInput(INPUT.后安全门, true);
        io.SetInput(INPUT.左安全门, true);
        io.SetInput(INPUT.右安全门, true);
        var m = new MachinePhaseMachine();
        var a = new AlarmCenter();
        var log = new RecordingLogSink();
        var c = new VirtualClock();
        var motion = new SimulatedMotionSystem(c);
        return (new SafetyEvaluator(io, motion, m, c, log), io, m, a, log, c);
    }

    static SafetyResult Eval(SafetyEvaluator s, SimulatedIoBus io)
    {
        io.BeginSnapshot();   // Evaluate 只读快照；每 tick 由调度器负责刷新
        return s.Evaluate();
    }

    static void ToRunning(MachinePhaseMachine m)
    {
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
    }

    [Fact]
    public void AllSafe_NothingHappens()
    {
        var t = New();
        t.m.TryTransition(MachineState.Homing, out _);
        var r = Eval(t.s, t.io);
        Assert.False(r.ShouldEStop);
        Assert.False(r.ShouldPause);
        Assert.Equal(MachineState.Homing, t.m.Current);
    }

    [Fact]
    public void EmergencyStop_ForcesEStopped()
    {
        var t = New();
        ToRunning(t.m);
        t.io.SetInput(INPUT.急停, false);
        var r = Eval(t.s, t.io);
        Assert.True(r.ShouldEStop);
        Assert.Equal(MachineState.EStopped, t.m.Current);
    }

    [Fact]
    public void DoorOpen_WhileRunning_PausesWithoutAlarm()
    {
        var t = New();
        ToRunning(t.m);
        t.io.SetInput(INPUT.前安全门, false);
        var r = Eval(t.s, t.io);
        Assert.True(r.ShouldPause);
        Assert.Equal(MachineState.Paused, t.m.Current);
        Assert.False(t.a.HasActive);
    }

    [Fact]
    public void EmergencyRelease_SetsFlag_ButDoesNotResume()
    {
        var t = New();
        t.m.ForceEmergencyStop();
        t.io.SetInput(INPUT.急停, false); Eval(t.s, t.io);
        t.io.SetInput(INPUT.急停, true);  Eval(t.s, t.io);
        Assert.True(t.m.EmergencyReleased);
        Assert.Equal(MachineState.EStopped, t.m.Current);
    }

    [Fact]
    public void RepeatedEmergency_WhileHeld_KeepsReleasedFalse()
    {
        // 第一次急停松开后 EmergencyReleased = true；第二次急停按住期间若不清零，
        // 操作员可以在急停还没松开时就把整机拉回 Idle —— 安全逻辑失效最典型的形态。
        var t = New();
        t.io.SetInput(INPUT.急停, false); Eval(t.s, t.io);      // 第一次急停
        t.io.SetInput(INPUT.急停, true);  Eval(t.s, t.io);      // 松开
        Assert.True(t.m.EmergencyReleased);
        t.io.SetInput(INPUT.急停, false); Eval(t.s, t.io);      // 第二次急停，仍按住
        Assert.False(t.m.EmergencyReleased);
        Assert.False(t.m.TryTransition(MachineState.Idle, out _));
    }

    [Fact]
    public void SafeOutputs_TurnOffAll()
    {
        var io = new SimulatedIoBus(new WiringMap());
        foreach (var o in SafeOutputs.All) io.Write(o, true);
        io.Commit();
        SafeOutputs.TurnOffAll(io);   // 只写不提交
        io.Commit();                  // 由调度器在 tick 末尾做的这一步
        foreach (var o in SafeOutputs.All) Assert.False(io.ReadOutput(o));
    }

    [Fact]
    public void EmergencyStop_TurnsOffSafeOutputs()
    {
        var t = New();
        ToRunning(t.m);
        foreach (var o in SafeOutputs.All) t.io.Write(o, true);
        t.io.Commit();

        t.io.SetInput(INPUT.急停, false);
        Eval(t.s, t.io);
        t.io.Commit();                // Evaluate 只写，提交归调度器

        // 逐点断言而不遍历 All：遍历会让清单里少一项时断言范围跟着缩小、永远绿。
        Assert.False(t.io.ReadOutput(OUTPUT.启动按钮灯));
        Assert.False(t.io.ReadOutput(OUTPUT.NG皮带启动));
        Assert.False(t.io.ReadOutput(OUTPUT.LCD测试1_1光源开启));
        Assert.False(t.io.ReadOutput(OUTPUT.LCD测试2_1光源开启));
    }

    [Fact]
    public void EmergencyRelease_LogsInfoOnce()
    {
        // 解除沿只记一次：每拍都写会把真正的解除时刻冲掉。
        var t = New();
        t.io.SetInput(INPUT.急停, false); Eval(t.s, t.io);
        t.io.SetInput(INPUT.急停, true);
        for (int i = 0; i < 5; i++) Eval(t.s, t.io);
        Assert.Equal(1, t.log.CountOf(LogLevel.Info));
        Assert.Contains(t.log.Entries, e => e.Level == LogLevel.Info && e.Message == "急停解除");
    }

    [Fact]
    public void DoorOpen_WhileRunning_PausesAndKeepsOutputs()
    {
        // 门开只暂停，不断电：人就在机器旁边，让气缸松脱掉料比保持夹持更危险。
        // 遗留同样只让 AutoRun=false，输出保持原样。
        var c = new VirtualClock();
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        io.SetInput(INPUT.前安全门, true);
        io.SetInput(INPUT.后安全门, true);
        io.SetInput(INPUT.左安全门, true);
        io.SetInput(INPUT.右安全门, true);
        var m = new MachinePhaseMachine();
        var motion = new SimulatedMotionSystem(c);
        var safety = new SafetyEvaluator(io, motion, m, c);
        var station = new OutputWritingStation();
        station.Init(new StationContext(station.Id, 0, c.Now, 20, io, motion, null, null, new AlarmCenter(), null));
        var sch = new TickScheduler(new IStation[] { station }, io, motion,
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20, null, safety);

        ToRunning(m);
        sch.Tick();
        Assert.True(io.ReadOutput(OUTPUT.启动按钮灯));

        io.SetInput(INPUT.前安全门, false);
        var r = sch.Tick();

        Assert.Equal(MachineState.Paused, r.State);
        Assert.Equal(0, r.StationsExecuted);            // 门开那拍工站不跑
        Assert.True(io.ReadOutput(OUTPUT.启动按钮灯));     // 输出保持，没被断
    }

    [Fact]
    public void EmergencyStop_WhileRunning_TurnsOffOutputsInSameTick()
    {
        // 急停那拍转 EStopped、执行门控跳过工站，TurnOffAll 写的 false 在同一拍的 Commit 落地。
        // 工站在同一 _writeBuf 里写过 true 也没用 —— 工站根本没跑。
        var c = new VirtualClock();
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        io.SetInput(INPUT.前安全门, true);
        io.SetInput(INPUT.后安全门, true);
        io.SetInput(INPUT.左安全门, true);
        io.SetInput(INPUT.右安全门, true);
        var m = new MachinePhaseMachine();
        var motion = new SimulatedMotionSystem(c);
        var safety = new SafetyEvaluator(io, motion, m, c);
        var station = new OutputWritingStation();
        station.Init(new StationContext(station.Id, 0, c.Now, 20, io, motion, null, null, new AlarmCenter(), null));
        var sch = new TickScheduler(new IStation[] { station }, io, motion,
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20, null, safety);

        ToRunning(m);
        sch.Tick();
        Assert.True(io.ReadOutput(OUTPUT.启动按钮灯));

        io.SetInput(INPUT.急停, false);
        var r = sch.Tick();

        Assert.Equal(MachineState.EStopped, r.State);
        Assert.Equal(0, r.StationsExecuted);
        Assert.False(io.ReadOutput(OUTPUT.启动按钮灯));
    }

    [Fact]
    public void SafeOutputs_IsNotEmpty()
        => Assert.NotEmpty(SafeOutputs.All);

    [Fact]
    public void LogEntries_CarryClockTime()
    {
        // 时间恒为 0 时同一秒内的多条记录无法排序，日志时间必须取自注入的时钟。
        var t = New();
        t.c.Advance(TimeSpan.FromSeconds(1));
        t.io.SetInput(INPUT.急停, false);
        Eval(t.s, t.io);
        var entry = t.log.Entries.Single(e => e.Level == LogLevel.Error);
        Assert.Equal(TimeSpan.FromSeconds(1), entry.At);
    }

    [Fact]
    public void SafeOutputs_TurnOffAll_DoesNotCommit()
    {
        // 安全评估自己提交会把工站读到一半的输出镜像换掉：提交必须只由调度器在 tick 末尾做。
        // ReadOutput 读的是已提交镜像，因此这里必须能在不 Commit 的情况下读到原值 true。
        var io = new SimulatedIoBus(new WiringMap());
        foreach (var o in SafeOutputs.All) io.Write(o, true);
        io.Commit();
        SafeOutputs.TurnOffAll(io);
        foreach (var o in SafeOutputs.All) Assert.True(io.ReadOutput(o));
    }

    [Fact]
    public void EmergencyStop_WhileRunning_StopsAxesSoftwareSide()
    {
        // 状态机说急停、轴还在走是最坏的不一致：必须落到 motion.EmergencyStop，而不是只改状态。
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        io.SetInput(INPUT.前安全门, true);
        io.SetInput(INPUT.后安全门, true);
        io.SetInput(INPUT.左安全门, true);
        io.SetInput(INPUT.右安全门, true);
        var c = new VirtualClock();
        var motion = new SimulatedMotionSystem(c);
        var m = new MachinePhaseMachine();
        ToRunning(m);
        // 超时远大于本测试跨度，IsHomeDone 只可能因为急停而为 false，不是因为先判了超时。
        motion.StartHome(AXIS.PickY, 30000);

        var s = new SafetyEvaluator(io, motion, m, c);
        io.SetInput(INPUT.急停, false);
        Eval(s, io);

        Assert.Equal(MachineState.EStopped, m.Current);
        Assert.False(motion.IsHomeDone(AXIS.PickY));
        motion.Poll();
        Assert.False(motion.IsHomeDone(AXIS.PickY));
    }

    [Fact]
    public void RepeatedEmergency_WhileHeld_LogsErrorOnlyOnce()
    {
        // Evaluate 每 tick 都跑；按住期间每 tick 刷一条 Error 会把日志冲掉，事后查不到真正的时间点。
        var t = New();
        t.io.SetInput(INPUT.急停, false);
        for (int i = 0; i < 5; i++) Eval(t.s, t.io);
        Assert.Equal(1, t.log.CountOf(LogLevel.Error));
        Assert.Equal(MachineState.EStopped, t.m.Current);
    }

    [Fact]
    public void RepeatedEmergency_WhileHeld_RaisesNoExtraTransitions()
    {
        var t = New();
        ToRunning(t.m);
        var events = 0;
        t.m.Transitioned += (f, to) => events++;
        t.io.SetInput(INPUT.急停, false);
        for (int i = 0; i < 5; i++) Eval(t.s, t.io);
        Assert.Equal(1, events);
    }

    [Fact]
    public void DoorOpen_RepeatedTicks_LogsWarnOnlyOnce()
    {
        var t = New();
        ToRunning(t.m);
        t.io.SetInput(INPUT.前安全门, false);
        for (int i = 0; i < 5; i++) Eval(t.s, t.io);
        Assert.Equal(1, t.log.CountOf(LogLevel.Warn));
        Assert.Equal(MachineState.Paused, t.m.Current);
        Assert.False(t.a.HasActive);
    }

    [Fact]
    public void DoorOpen_WhileNotRunning_LogsNothing()
    {
        // 门开着但整机处于不动作状态（Idle/Ready/Paused/Faulted）时没有需要中断的流程。
        var t = New();
        t.m.TryTransition(MachineState.Homing, out _);
        t.m.TryTransition(MachineState.Ready, out _);
        t.io.SetInput(INPUT.前安全门, false);
        for (int i = 0; i < 3; i++) Eval(t.s, t.io);
        Assert.Equal(0, t.log.CountOf(LogLevel.Warn));
        Assert.Equal(MachineState.Ready, t.m.Current);
    }

    [Fact]
    public void DoorOpen_WhileHoming_ReturnsToIdle()
    {
        var t = New();
        t.m.TryTransition(MachineState.Homing, out _);
        t.io.SetInput(INPUT.后安全门, false);

        var r = Eval(t.s, t.io);

        Assert.True(r.ShouldPause);
        // 回原没有可续跑的中间态：中断就退回未回原，恢复只能是重头回原。
        Assert.Equal(MachineState.Idle, t.m.Current);
        Assert.False(t.a.HasActive);                       // B5：不报警
        Assert.Equal(1, t.log.CountOf(LogLevel.Warn));
        Assert.Contains("后安全门", t.log.Entries[0].Message);
    }

    [Theory]
    [InlineData(INPUT.后安全门)]
    [InlineData(INPUT.左安全门)]
    [InlineData(INPUT.右安全门)]
    public void EveryDoor_InterruptsRunning(INPUT door)
    {
        var t = New();
        ToRunning(t.m);
        t.io.SetInput(door, false);

        var r = Eval(t.s, t.io);

        Assert.True(r.ShouldPause);
        Assert.Equal(MachineState.Paused, t.m.Current);
        var warn = t.log.Entries.First(e => e.Level == LogLevel.Warn);
        Assert.Contains(door.ToString(), warn.Message);
    }

    sealed class OutputWritingStation : StepStationBase
    {
        public OutputWritingStation() : base(StationId.Pick, 1) { }

        protected override void OnTick(StationContext ctx) { ctx.Out(OUTPUT.启动按钮灯, true); }
    }
}
