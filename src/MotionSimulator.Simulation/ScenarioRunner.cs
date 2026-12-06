using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Logging;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 无 UI 的整机端到端仿真场景：把时钟、IO、运动、视觉、设备、状态机、报警、安全评估与调度器
    /// 按生产接线方式组装起来，再逐 tick 录制，使"整机跑通"与"两次运行结果一致"可以自动验收。
    /// </summary>
    public sealed class ScenarioRunner
    {
        readonly List<IStation> _stations = new List<IStation>();
        readonly ILogSink _log;
        readonly int _tickMs;
        bool _built;
        int _recordedAlarmCount;

        public ScenarioRunner(int tickMs = 20)
            : this(tickMs, null)
        {
        }

        public ScenarioRunner(int tickMs, ILogSink log)
        {
            if (tickMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(tickMs), tickMs, "tick 周期必须为正。");

            _tickMs = tickMs;
            _log = log ?? NullLogSink.Instance;

            Clock = new VirtualClock();
            Io = new SimulatedIoBus(new WiringMap());
            // 安全输入全是常闭：数组默认 false 等于"急停已按下、四扇门全开"，不置初值则每一拍都被判成急停，
            // 场景永远起不来。这是仿真场景的初始条件，不是生产默认值。
            Io.SetInput(INPUT.急停, true);
            Io.SetInput(INPUT.前安全门, true);
            Io.SetInput(INPUT.后安全门, true);
            Io.SetInput(INPUT.左安全门, true);
            Io.SetInput(INPUT.右安全门, true);

            Machine = new MachinePhaseMachine();
            Alarms = new AlarmCenter();
            Motion = new SimulatedMotionSystem(Clock);
            Vision = new ScriptedVision(Clock);
            Device = new ScriptedDeviceChannel(Clock);
            Safety = new SafetyEvaluator(Io, Motion, Machine, Clock, _log);
            Recorder = new TickRecorder();
        }

        public MachinePhaseMachine Machine { get; private set; }

        public AlarmCenter Alarms { get; private set; }

        public VirtualClock Clock { get; private set; }

        public SimulatedIoBus Io { get; private set; }

        public SimulatedMotionSystem Motion { get; private set; }

        public ScriptedVision Vision { get; private set; }

        public ScriptedDeviceChannel Device { get; private set; }

        public SafetyEvaluator Safety { get; private set; }

        public TickScheduler Scheduler { get; private set; }

        public TickRecorder Recorder { get; private set; }

        /// <summary>
        /// 场景内的工件位置表。<see cref="Build"/> 时创建并交给调度器，调度器据此登记各工站流道数；
        /// 回原时清空。构建前为 null。
        /// </summary>
        public WorkpieceTracker Workpieces { get; private set; }

        public int TickMs
        {
            get { return _tickMs; }
        }

        /// <summary>按添加顺序，即调度顺序；改序等于改整机节拍。</summary>
        public IReadOnlyList<IStation> Stations
        {
            get { return _stations; }
        }

        public void AddStation(IStation station)
        {
            if (station == null)
                throw new ArgumentNullException(nameof(station));
            if (_built)
                throw new InvalidOperationException("调度器已构造，不能再增删工站：调度器持有的是构造时的数组副本。");
            if (_stations.Any(s => s.Id == station.Id))
                throw new ArgumentException("工站 Id 重复：" + station.Id, nameof(station));
            _stations.Add(station);
        }

        public void Build()
        {
            if (_built)
                return;
            if (_stations.Count == 0)
                throw new InvalidOperationException(
                    "至少要有一个工站：空集合会让回原完成判据空真，整机第一拍就以“全部已回原”的假象进入待启动。");

            // 先建位置表再建调度器：调度器构造时要往表里登记各工站流道数；反过来 Init 的 ctx 里会没有表。
            Workpieces = new WorkpieceTracker();
            Scheduler = new TickScheduler(_stations.ToArray(), Io, Motion, Vision, Device, Clock, Machine, Alarms,
                _tickMs, _log, Safety, Workpieces);

            for (int i = 0; i < _stations.Count; i++)
                _stations[i].Init(NewContext(_stations[i]));

            _built = true;
        }

        public TickResult Step()
        {
            RequireBuilt();

            // 报警可能来自 tick 之外的通道（界面、外部设备、操作员置位）。基准取"上次记录到的位置"，
            // 取本拍 tick 之前的话，两次 Tick 之间产生的报警不属于任何一拍，回放会丢掉这段历史。
            if (_recordedAlarmCount > Alarms.Records.Count)
                _recordedAlarmCount = 0;   // 报警中心被清空后从头计数

            // tick 只在 Recorder.Capture(Scheduler, ...) 内部发生一次；这里不要再调 Scheduler.Tick()，
            // 否则一次 Step 会推进两拍、返回值与录制错位。
            var result = Recorder.Capture(Scheduler, Io, Alarms, _recordedAlarmCount);
            _recordedAlarmCount = Alarms.Records.Count;
            // 回原完成不属于 tick 本身：调度器只看状态机，谁把 Homing 转成 Ready 由上层决定。
            if (Machine.Current == MachineState.Homing && AllHomeDone())
                Machine.TryTransition(MachineState.Ready, out _);

            return result;
        }

        public void Home(int maxTicks = 500)
        {
            RequireBuilt();

            string reason;
            if (!Machine.TryTransition(MachineState.Homing, out reason))
                throw new InvalidOperationException("当前状态无法回原：" + reason);

            for (int i = 0; i < _stations.Count; i++)
                _stations[i].HomeReset(NewContext(_stations[i]));

            // 回原即作废所有在制位置：位置表若留着旧槽位，运行后会读到已经下机的工件。
            Workpieces.Clear();

            for (int i = 0; i < maxTicks && Machine.Current == MachineState.Homing; i++)
                Step();

            // 第一次 Clear() 发生在回原 tick 之前，而 Homing 状态调度器仍在推工站——工站在回原 tick 里上件
            // 会在第一次清表之后写回。回原是整机复位动作，返回时在制信息一律作废，所以循环结束后必须再清一次。
            // 超时抛异常的那条路径也走到这里：表同样可能已被写回。
            for (int i = 0; i < _stations.Count; i++)
            {
                var baseStation = _stations[i] as StepStationBase;
                if (baseStation != null)
                    baseStation.DiscardPendingJobs();
            }
            Workpieces.Clear();

            if (Machine.Current != MachineState.Ready)
                throw new InvalidOperationException("回原未在 " + maxTicks + " tick 内完成，当前状态 " + Machine.Current);
        }

        public void Start()
        {
            RequireBuilt();
            string reason;
            if (!Machine.TryTransition(MachineState.Running, out reason))
                throw new InvalidOperationException("当前状态无法启动：" + reason);
            ResumeAll();
        }

        public void Pause()
        {
            RequireBuilt();
            string reason;
            if (!Machine.TryTransition(MachineState.Paused, out reason))
                throw new InvalidOperationException("当前状态无法暂停：" + reason);

            SafeOutputs.TurnOffAll(Io);
            // TurnOffAll 只写缓冲不提交（提交归 tick 末尾）；不在 tick 里调用就没人替它提交，灯实际没灭。
            Io.Commit();
        }

        public void Resume()
        {
            RequireBuilt();
            string reason;
            if (!Machine.TryTransition(MachineState.Running, out reason))
                throw new InvalidOperationException("当前状态无法恢复：" + reason);
            ResumeAll();
        }

        public void RunUntil(Func<bool> cond, int maxTicks)
        {
            RequireBuilt();
            if (cond == null)
                throw new ArgumentNullException(nameof(cond));

            for (int i = 0; i < maxTicks && !cond(); i++)
                Step();
        }

        public IReadOnlyList<TickRecord> StepRecords()
        {
            return Recorder.Records;
        }

        bool AllHomeDone()
        {
            for (int i = 0; i < _stations.Count; i++)
            {
                if (!_stations[i].IsHomeDone)
                    return false;
            }
            return true;
        }

        void ResumeAll()
        {
            // 暂停期间工站不 tick、_stationTicks 冻结，所以 WaitUntil 与 StepElapsed 天然不计暂停时间；
            // 这里只是给子类一个"恢复后重新下发输出"的钩子。
            for (int i = 0; i < _stations.Count; i++)
                _stations[i].OnResume(NewContext(_stations[i]));
        }

        StationContext NewContext(IStation station)
        {
            // 末参补工件追踪器：Init / HomeReset / OnResume 与 tick 的 ctx 必须接同一张表，
            // 否则工站在生命周期钩子里调工件 API 会抛 InvalidOperationException。
            return new StationContext(station.Id, (long)Math.Round(Clock.Now.TotalMilliseconds / _tickMs), Clock.Now,
                _tickMs, Io, Motion, Vision, Device, Alarms, _log, Workpieces);
        }

        void RequireBuilt()
        {
            if (!_built)
                throw new InvalidOperationException("尚无可用的调度器：必须先调用 Build()。");
        }
    }
}
