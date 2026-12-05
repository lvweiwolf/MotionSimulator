using System;
using System.Collections.Generic;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Motion;

namespace MotionSimulator.Core.Stations
{
    /// <summary>
    /// 步进式工站基类。步骤计时由工站自己的 <c>_stationTicks</c> 承担而不读墙钟，
    /// 这样测试、单站调试与回放手工驱动时计时同样成立。
    /// </summary>
    public abstract class StepStationBase : IStation
    {
        readonly StationId _id;
        readonly int _laneCount;
        readonly Dictionary<string, long> _waits = new Dictionary<string, long>();
        long _stationTicks;
        int[] _lastStep;
        bool _homeDone;
        StationContext _current;

        protected StepStationBase(StationId id, int laneCount)
        {
            if (laneCount <= 0)
                throw new ArgumentOutOfRangeException("laneCount", laneCount, "流道数必须为正。");
            _id = id;
            _laneCount = laneCount;
        }

        public StationId Id
        {
            get { return _id; }
        }

        public int LaneCount
        {
            get { return _laneCount; }
        }

        public string DisplayName
        {
            get { return _id.ToString(); }
        }

        public LaneState[] Lanes { get; private set; }

        public bool IsHomeDone
        {
            get { return _homeDone; }
        }

        public void Init(StationContext ctx)
        {
            _current = ctx;
            Lanes = new LaneState[_laneCount];
            for (int i = 0; i < _laneCount; i++)
                Lanes[i] = new LaneState();
            _lastStep = new int[_laneCount];
            OnInit(ctx);
        }

        public void HomeReset(StationContext ctx)
        {
            _current = ctx;
            _waits.Clear();
            _stationTicks = 0;
            for (int i = 0; i < _laneCount; i++)
            {
                Lanes[i].Step = 0;
                Lanes[i].RetryCount = 0;
                Lanes[i].StepEnteredTick = 0;
                _lastStep[i] = 0;
            }
            SetHomeDone(false);
            OnHomeReset(ctx);
        }

        public void Tick(StationContext ctx)
        {
            _current = ctx;
            _stationTicks++;
            for (int i = 0; i < _laneCount; i++)
            {
                if (Lanes[i].Step == _lastStep[i])
                    continue;
                Lanes[i].StepEnteredTick = _stationTicks;
                _lastStep[i] = Lanes[i].Step;
            }
            OnTick(ctx);
        }

        public void OnFault(StationContext ctx)
        {
            _current = ctx;
            OnFaultCore(ctx);
        }

        public void OnResume(StationContext ctx)
        {
            _current = ctx;
            OnResumeCore(ctx);
        }

        protected virtual void OnFaultCore(StationContext ctx)
        {
        }

        protected virtual void OnResumeCore(StationContext ctx)
        {
        }

        protected abstract void OnTick(StationContext ctx);

        protected virtual void OnInit(StationContext ctx)
        {
        }

        protected virtual void OnHomeReset(StationContext ctx)
        {
        }

        protected bool StepElapsed(StationContext ctx, int lane, int ms)
        {
            CheckLane(lane);
            return _stationTicks - Lanes[lane].StepEnteredTick >= ctx.TicksFor(ms);
        }

        protected bool WaitUntil(StationContext ctx, string key, Func<bool> cond, int timeoutMs, out bool timedOut)
        {
            if (cond())
            {
                _waits.Remove(key);
                timedOut = false;
                return true;
            }

            long start;
            if (!_waits.TryGetValue(key, out start))
            {
                _waits[key] = _stationTicks;
                start = _stationTicks;
            }

            if (_stationTicks - start >= ctx.TicksFor(timeoutMs))
            {
                _waits.Remove(key);
                timedOut = true;
                return false;
            }

            timedOut = false;
            return false;
        }

        protected void Goto(int lane, int step)
        {
            CheckLane(lane);
            Lanes[lane].Step = step;
            Lanes[lane].StepEnteredTick = _stationTicks;
            _lastStep[lane] = step;
        }

        protected void SetHomeDone(bool done)
        {
            _homeDone = done;
        }

        /// <summary>
        /// 报警必须发给当前 tick 的 <see cref="StationContext"/>，而它只存在于子类的回调参数里。
        /// 基类在进入 IStation 入口时暂存该 ctx，使子类不必每个报警都手抄一遍步骤号。
        /// </summary>
        protected void RaiseAlarm(AlarmCode code, string message, int lane, AXIS? axis = null)
        {
            CheckLane(lane);
            if (_current == null)
                throw new InvalidOperationException("尚无可用的 StationContext：只能在工站回调内报警。");
            _current.RaiseAlarm(code, message, lane, Lanes[lane].Step, axis);
        }

        void CheckLane(int lane)
        {
            if (lane < 0 || lane >= _laneCount)
                throw new ArgumentOutOfRangeException("lane", lane, "流道号超出范围。");
        }
    }
}
