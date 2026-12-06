using System;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Devices;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Logging;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Vision;
using MotionSimulator.Core.Workpieces;

namespace MotionSimulator.Core.Stations
{
    /// <summary>
    /// 工站访问外界服务的唯一入口。每工站每 tick 由调度器新建，本身不持有任何跨 tick 的状态，
    /// 因此流道号必须由调用方显式传入，等待计时只能放在 <see cref="StepStationBase"/> 上。
    /// 工件位置同样不归本类所有，由构造时注入的 <see cref="WorkpieceTracker"/> 保存，本类只做转发。
    /// </summary>
    public sealed class StationContext
    {
        readonly StationId _id;
        readonly long _tickCount;
        readonly TimeSpan _now;
        readonly int _tickMs;
        readonly IIoBus _io;
        readonly IMotionSystem _motion;
        readonly IVisionSystem _vision;
        readonly IDeviceChannel _device;
        readonly AlarmCenter _alarms;
        readonly ILogSink _log;
        readonly WorkpieceTracker _workpieces;

        public StationContext(StationId id, long tickCount, TimeSpan now, int tickMs,
            IIoBus io, IMotionSystem motion, IVisionSystem vision, IDeviceChannel device,
            AlarmCenter alarms, ILogSink log, WorkpieceTracker workpieces = null)
        {
            _id = id;
            _tickCount = tickCount;
            _now = now;
            _tickMs = tickMs;
            _io = io;
            _motion = motion;
            _vision = vision;
            _device = device;
            _alarms = alarms;
            _log = log ?? NullLogSink.Instance;
            _workpieces = workpieces;
        }

        public StationId Id
        {
            get { return _id; }
        }

        public long TickCount
        {
            get { return _tickCount; }
        }

        public TimeSpan Now
        {
            get { return _now; }
        }

        public int TicksFor(int ms)
        {
            return Math.Max(1, (int)Math.Round((double)ms / _tickMs));
        }

        public bool In(INPUT p)
        {
            return _io.Read(p);
        }

        public void Out(OUTPUT p, bool v)
        {
            _io.Write(p, v);
        }

        public void Move(AXIS axis, double pos, double rate)
        {
            _motion.MoveAbsolute(axis, pos, rate);
        }

        public bool AxisDone(AXIS axis)
        {
            return _motion.IsMoveDone(axis);
        }

        public bool AxisFaulted(AXIS axis, out AxisFaultKind kind)
        {
            return _motion.IsMoveFaulted(axis, out kind);
        }

        public IVisionJob StartVision(string item, string recipe)
        {
            return _vision.Start(item, recipe);
        }

        public IDeviceJob StartDevice(string cmd, int timeoutMs)
        {
            return _device.Start(cmd, timeoutMs);
        }

        public void RaiseAlarm(AlarmCode code, string message, int lane, int step, AXIS? axis = null)
        {
            if (code.Category == AlarmCategory.Axis && !axis.HasValue)
                throw new ArgumentException("轴类报警必须给出 axis，否则遗留号无法换算。", nameof(axis));

            _alarms.Raise(new AlarmRecord
            {
                Code = code,
                Message = message,
                Station = _id,
                Lane = lane,
                Step = step,
                At = _now,
                AxisPositions = SnapshotAxes(),
                InputSnapshot = SnapshotInputs(),
                LegacyCode = axis.HasValue ? AlarmCatalog.LegacyCodeOf(code, axis.Value) : code.Value
            });
        }

        public void Log(string message)
        {
            _log.Write(new LogEntry
            {
                At = _now,
                Level = LogLevel.Info,
                Station = _id,
                Message = message
            });
        }

        /// <summary>读取本工站某流道上的在制工件；空槽返回 null。</summary>
        public Workpiece Workpiece(int lane)
        {
            Workpiece wp;
            Tracker().TryGet(_id, lane, out wp);
            return wp;
        }

        /// <summary>把工件放上本工站流道。槽位已占用或该工件已在别处上机时返回 false。</summary>
        public bool TryPlace(int lane, Workpiece wp)
        {
            return Tracker().TryPlace(_id, lane, wp);
        }

        /// <summary>
        /// 把工件从本工站流道移交给下游工站。先校验目标、再动源槽位：顺序反过来时，
        /// 非法的目标站/流道会让工件先被摘下来再抛异常，工件就此丢失。
        /// </summary>
        public bool TryTransfer(int lane, StationId to, int toLane)
        {
            // 先取追踪器：未接线时五个工件方法都必须抛 InvalidOperationException（spec §5.3.1），
            // 这个优先级高于「不能移交给本工站」的参数校验。
            WorkpieceTracker tracker = Tracker();

            if (to == _id)
                throw new ArgumentException("工件不能移交给本工站。", nameof(to));

            // 这一句同时完成「目标站已注册」「目标流道在范围内」的校验（非法即抛），
            // 并在目标已被占用时直接返回——此时源槽位还没有被碰过。
            if (tracker.TryGet(to, toLane, out _))
                return false;

            Workpiece wp;
            if (!tracker.TryRemove(_id, lane, out wp))
                return false;

            // 走到这里目标必空、wp 必为本 tracker 实例，TryPlace 只可能成功。
            // 用 fail-fast 暴露这个不变式：将来 TryPlace 加前置条件时，宁可当场炸也不静默丢件。
            if (!tracker.TryPlace(to, toLane, wp))
                throw new InvalidOperationException("跨站移交失败：工件 " + wp.Id + " 已从源槽位摘除，目标放置却失败。");
            return true;
        }

        /// <summary>把工件从本工站流道取下（下线）；空槽返回 false。</summary>
        public bool TryLeave(int lane, out Workpiece wp)
        {
            return Tracker().TryRemove(_id, lane, out wp);
        }

        /// <summary>创建工件，创建时刻取本次 tick。</summary>
        public Workpiece CreateWorkpiece(string id)
        {
            return Tracker().Create(id, _tickCount);
        }

        /// <summary>
        /// 取工件追踪器。未注入时抛异常而不是返回 null：
        /// 返回 null 会把「没接线」变成远处的 NullReferenceException，丢失真正的原因。
        /// </summary>
        WorkpieceTracker Tracker()
        {
            if (_workpieces == null)
                throw new InvalidOperationException("未接入工件追踪器：StationContext 构造时没有传入 WorkpieceTracker。");
            return _workpieces;
        }

        double[] SnapshotAxes()
        {
            if (_motion == null)
                return new double[0];
            var axes = (AXIS[])Enum.GetValues(typeof(AXIS));
            var result = new double[axes.Length];
            for (int i = 0; i < axes.Length; i++)
                result[i] = _motion.GetPosition(axes[i]);
            return result;
        }

        bool[] SnapshotInputs()
        {
            if (_io == null)
                return new bool[0];
            var points = (INPUT[])Enum.GetValues(typeof(INPUT));
            var result = new bool[points.Length];
            for (int i = 0; i < points.Length; i++)
                result[i] = _io.Read(points[i]);
            return result;
        }
    }
}
