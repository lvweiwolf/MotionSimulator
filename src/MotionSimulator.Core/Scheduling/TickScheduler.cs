using System;
using System.Collections.Generic;
using System.Diagnostics;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Clock;
using MotionSimulator.Core.Devices;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Logging;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Vision;
using MotionSimulator.Core.Workpieces;

namespace MotionSimulator.Core.Scheduling
{
    /// <summary>
    /// 确定性 tick 调度器。每 tick 的时间取自 <see cref="IClock"/> 且全 tick 内不变，
    /// 输入经一次 <see cref="IIoBus.BeginSnapshot"/> 冻结后各工站看到同一份镜像，输出统一在一次
    /// <see cref="IIoBus.Commit"/> 落地，因此同样的输入序列必然产生同样的执行序列。
    /// </summary>
    public sealed class TickScheduler
    {
        readonly IStation[] _stations;
        readonly IIoBus _io;
        readonly IMotionSystem _motion;
        readonly IVisionSystem _vision;
        readonly IDeviceChannel _device;
        readonly IClock _clock;
        readonly MachinePhaseMachine _machine;
        readonly AlarmCenter _alarms;
        readonly int _tickMs;
        readonly ILogSink _log;
        readonly ISafetyEvaluator _safety;
        readonly WorkpieceTracker _workpieces;

        readonly Dictionary<StationId, TimeSpan> _maxTickDuration = new Dictionary<StationId, TimeSpan>();
        readonly List<string> _stuckWarnings = new List<string>();
        readonly HashSet<(StationId, int, int)> _warnedStuck = new HashSet<(StationId, int, int)>();
        readonly Dictionary<(StationId, int), LaneTracking> _laneTracking = new Dictionary<(StationId, int), LaneTracking>();
        long _tick;

        class LaneTracking
        {
            public int LastStep;
            public int UnchangedTicks;
            public bool Primed;
        }

        public TickScheduler(IStation[] stations, IIoBus io, IMotionSystem motion, IVisionSystem vision,
            IDeviceChannel device, IClock clock, MachinePhaseMachine machine, AlarmCenter alarms, int tickMs,
            ILogSink log = null, ISafetyEvaluator safety = null, WorkpieceTracker workpieces = null)
        {
            if (stations == null)
                throw new ArgumentNullException(nameof(stations));
            if (tickMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(tickMs), tickMs, "tick 周期必须为正。");

            // 同名工站会让 _maxTickDuration 与 _laneTracking 静默互相覆盖，症状难以联想到构造参数，构造期就拒绝。
            var seen = new HashSet<StationId>();
            for (int i = 0; i < stations.Length; i++)
            {
                if (!seen.Add(stations[i].Id))
                    throw new ArgumentException("工站 Id 重复：" + stations[i].Id, nameof(stations));
            }

            _stations = (IStation[])stations.Clone();
            _io = io;
            _motion = motion;
            _vision = vision;
            _device = device;
            _clock = clock;
            _machine = machine;
            _alarms = alarms;
            _tickMs = tickMs;
            _log = log ?? NullLogSink.Instance;
            _safety = safety;
            _workpieces = workpieces;

            // 追踪器需要知道每个站有几条流道才能校验上下机是否越界。登记放在 _stations 克隆之后，
            // 保证登记的就是本次调度真正会跑的那批工站。
            // 传入的 tracker 必须尚未注册这些工站：重复注册会让构造函数抛 ArgumentException，
            // 且此前已注册成功的站不会回滚，tracker 停在半注册状态。
            if (workpieces != null)
            {
                for (int i = 0; i < _stations.Length; i++)
                    workpieces.RegisterStation(_stations[i].Id, _stations[i].LaneCount);
            }
        }

        /// <summary>按执行顺序暴露工站，记录器据此展平步骤；顺序即构造时传入的数组顺序。</summary>
        public IReadOnlyList<IStation> Stations
        {
            get { return _stations; }
        }

        /// <summary>构造时注入的工件追踪器；未注入为 null，此时工站的工件 API 会抛 <see cref="InvalidOperationException"/>。</summary>
        public WorkpieceTracker Workpieces
        {
            get { return _workpieces; }
        }

        /// <summary>每工站观测到的 Tick 执行耗时上界。纯性能观测，不参与任何业务判断。</summary>
        public IReadOnlyDictionary<StationId, TimeSpan> MaxTickDuration
        {
            get { return _maxTickDuration; }
        }

        public IReadOnlyList<string> StuckWarnings
        {
            get { return _stuckWarnings; }
        }

        public int StuckThresholdTicks { get; set; } = 500;

        public TickResult Tick()
        {
            var tick = _tick;
            var now = _clock.Now;
            var executed = 0;
            var faulted = false;
            var tickedAll = false;

            _io.BeginSnapshot();

            // 安全评估失败必须让整机停下来，异常原样冒出不吞。
            if (_safety != null)
                _safety.Evaluate();

            if (_machine.Current != MachineState.EStopped)
            {
                if (_alarms.HasActive && _machine.Current != MachineState.Faulted)
                {
                    faulted = true;
                    FaultAll(now, tick);
                }
                else if (_machine.Current == MachineState.Homing || _machine.Current == MachineState.Running)
                {
                    // 只有回原与运行才推工站：Ready 待启动、Paused 人工暂停、Faulted 等复位、Idle 未回原，
                    // 这几种状态下照样跑工站会让暂停与故障形同虚设。
                    executed = ExecuteStations(now, tick, out faulted);
                    tickedAll = !faulted && executed == _stations.Length;
                }

                _motion.Poll();
                _vision.Poll();
                _device.Poll();
                _io.Commit();

                // 卡步计数只在所有工站都真实跑完时累积；急停、报警停机、门控未通过与中途故障的 tick 一律冻结，
                // 否则一次长时间停机之后会立刻喷出一批假报警。判据必须是"所有站都跑完"，
                // 单看 executed > 0 会把中途报警那一拍也算进来。
                if (tickedAll)
                    AccumulateStuck(now, tick);
            }
            else
            {
                _io.Commit();
            }

            _clock.Advance(TimeSpan.FromMilliseconds(_tickMs));
            _tick = tick + 1;

            return new TickResult(tick, now, _machine.Current, executed, faulted);
        }

        int ExecuteStations(TimeSpan now, long tick, out bool faulted)
        {
            faulted = false;
            var executed = 0;
            for (int i = 0; i < _stations.Length; i++)
            {
                var station = _stations[i];
                var ctx = NewContext(station, now, tick);

                var sw = Stopwatch.StartNew();
                station.Tick(ctx);
                sw.Stop();

                TimeSpan prev;
                if (!_maxTickDuration.TryGetValue(station.Id, out prev) || sw.Elapsed > prev)
                    _maxTickDuration[station.Id] = sw.Elapsed;

                executed++;

                if (_alarms.HasActive)
                {
                    faulted = true;
                    FaultAll(now, tick);
                    break;
                }
            }

            return executed;
        }

        void FaultAll(TimeSpan now, long tick)
        {
            // 中间态（Idle/Homing/Ready）转 Faulted 不在状态机转换表内，这里不伪造转换，也不放宽转换表：
            // 转不进去就记一条 Error 日志，工站照样停跑、OnFault 照样调，FaultedMidTick 置 true 交上层决定。
            if (_machine.Current != MachineState.Faulted)
            {
                string reason;
                if (!_machine.TryTransition(MachineState.Faulted, out reason))
                {
                    _log.Write(new LogEntry
                    {
                        At = now,
                        Level = LogLevel.Error,
                        Station = null,
                        Message = "报警时整机无法转入 Faulted，已停站待上层处理：" + reason
                    });
                }
            }

            for (int i = 0; i < _stations.Length; i++)
                _stations[i].OnFault(NewContext(_stations[i], now, tick));
        }

        StationContext NewContext(IStation station, TimeSpan now, long tick)
        {
            return new StationContext(station.Id, tick, now, _tickMs, _io, _motion, _vision, _device, _alarms, _log, _workpieces);
        }

        void AccumulateStuck(TimeSpan now, long tick)
        {
            for (int s = 0; s < _stations.Length; s++)
            {
                var station = _stations[s];
                var lanes = station.Lanes;
                if (lanes == null)
                    continue;

                for (int lane = 0; lane < lanes.Length; lane++)
                {
                    var key = (station.Id, lane);
                    LaneTracking t;
                    if (!_laneTracking.TryGetValue(key, out t))
                    {
                        t = new LaneTracking();
                        _laneTracking[key] = t;
                    }

                    var step = lanes[lane].Step;
                    if (!t.Primed || step != t.LastStep)
                    {
                        // 首次观测计 1，使计数含义始终是"连续 N 个 tick 停留在本 step"。
                        t.Primed = true;
                        t.LastStep = step;
                        t.UnchangedTicks = 1;
                        continue;
                    }

                    t.UnchangedTicks++;
                    if (t.UnchangedTicks > StuckThresholdTicks)
                    {
                        var msg = station.Id + " lane" + lane + " 卡在 step " + step + " 已 " + t.UnchangedTicks + " tick";
                        // 键不能是消息串：消息里带动态计数，每 tick 都不同，拿它当键等于完全不去重。
                        if (_warnedStuck.Add((station.Id, lane, step)))
                        {
                            _stuckWarnings.Add(msg);
                            _log.Write(new LogEntry { At = now, Level = LogLevel.Warn, Station = station.Id, Message = msg });
                        }
                    }
                }
            }
        }
    }
}
