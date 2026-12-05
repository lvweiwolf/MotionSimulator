using System;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Devices;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Logging;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Vision;

namespace MotionSimulator.Core.Stations
{
    /// <summary>
    /// 工站访问外界服务的唯一入口。每工站每 tick 由调度器新建，本身不持有任何跨 tick 的状态，
    /// 因此流道号必须由调用方显式传入，等待计时只能放在 <see cref="StepStationBase"/> 上。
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

        public StationContext(StationId id, long tickCount, TimeSpan now, int tickMs,
            IIoBus io, IMotionSystem motion, IVisionSystem vision, IDeviceChannel device,
            AlarmCenter alarms, ILogSink log)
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
