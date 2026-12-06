using System;
using System.Collections.Generic;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Workpieces;

namespace MotionSimulator.Core.Stations
{
    /// <summary>
    /// 步进式工站基类。步骤计时由工站自己的 <c>_stationTicks</c> 承担而不读墙钟，
    /// 这样测试、单站调试与回放手工驱动时计时同样成立。
    /// </summary>
    public abstract class StepStationBase : IStation
    {
        /// <summary>每条流道保留的最近跳转记录条数。够现场看"最近几次为什么走到这里"，又不至于撑爆内存。</summary>
        public const int TransitionCapacity = 8;

        readonly StationId _id;
        readonly int _laneCount;
        readonly Dictionary<string, long> _waits = new Dictionary<string, long>();
        readonly StepTransition[][] _history;
        readonly int[] _historyCount;
        readonly int[] _historyHead;
        readonly Dictionary<int, List<PendingJob>> _jobs = new Dictionary<int, List<PendingJob>>();
        long _stationTicks;
        int[] _lastStep;
        bool _homeDone;
        StationContext _current;

        /// <summary>
        /// 已发起、尚未出结果的一件在检作业。完成判据与回调都存成委托，
        /// 基类不关心是视觉、设备还是轴，只负责按发起顺序回收。
        /// </summary>
        sealed class PendingJob
        {
            public Workpiece Workpiece;
            public Func<bool> IsCompleted;
            public Action<StationContext, Workpiece> OnCompleted;
        }

        protected StepStationBase(StationId id, int laneCount)
        {
            if (laneCount <= 0)
                throw new ArgumentOutOfRangeException("laneCount", laneCount, "流道数必须为正。");
            _id = id;
            _laneCount = laneCount;
            _history = new StepTransition[laneCount][];
            _historyCount = new int[laneCount];
            _historyHead = new int[laneCount];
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
                _historyCount[i] = 0;
                _historyHead[i] = 0;
            }
            SetHomeDone(false);
            OnHomeReset(ctx);
            // 回原即作废在检作业：钩子先看到回原前的作业（可统计丢了几件），之后清空且不触发任何回调，
            // 让超时/迟到的结果无处可发。
            _jobs.Clear();
        }

        /// <summary>该流道当前登记的在检作业数。回原钩子里可用来统计丢了几件。</summary>
        protected int QueuedJobCount(int lane)
        {
            CheckLane(lane);
            List<PendingJob> queue;
            return _jobs.TryGetValue(lane, out queue) ? queue.Count : 0;
        }

        /// <summary>丢弃全部在检作业，不触发任何回调。仅供回原收尾调用：
        /// <see cref="HomeReset"/> 之后、回原 tick 循环期间工站仍被推，可能登记新的作业。</summary>
        public void DiscardPendingJobs()
        {
            _jobs.Clear();
        }

        /// <summary>
        /// 某条流道最近的步骤跳转，按时间从旧到新排列。回原会清空历史。
        /// </summary>
        public IReadOnlyList<StepTransition> RecentTransitions(int lane)
        {
            CheckLane(lane);
            var buffer = _history[lane];
            var count = _historyCount[lane];
            if (count == 0)
                return new StepTransition[0];

            // 环形缓冲：_historyHead 指向最旧一条。拷贝成新数组，调用方拿不到内部缓冲。
            var result = new StepTransition[count];
            var capacity = buffer.Length;
            for (int i = 0; i < count; i++)
                result[i] = buffer[(_historyHead[lane] + i) % capacity];
            return result;
        }

        public void Tick(StationContext ctx)
        {
            _current = ctx;
            _stationTicks++;
            for (int i = 0; i < _laneCount; i++)
            {
                if (Lanes[i].Step == _lastStep[i])
                    continue;
                // 子类绕过 Goto 直接写 Step 时也要留下历史，否则真实工站混用两种写法就会漏一半。
                RecordTransition(i, _lastStep[i], Lanes[i].Step, Lanes[i].StepEnteredTick);
                Lanes[i].StepEnteredTick = _stationTicks;
                _lastStep[i] = Lanes[i].Step;
            }
            OnTick(ctx);
        }

        public void OnFault(StationContext ctx)
        {
            _current = ctx;
            // 报警不清在检作业队列：报警只暂停推进，恢复后结果仍要按发起顺序回收。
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

        /// <summary>
        /// 登记一件在检作业：发起时给出完成判据与回调，结果由 <see cref="DrainCompletedJobs"/> 按发起顺序回收。
        /// 委托不要捕获 <see cref="StationContext"/>——每 tick 都会新建一个，回调收到的才是当前那个。
        /// </summary>
        /// <remarks>
        /// 三条使用约束：
        /// 一、完成判据与回调都不得抛异常——判据抛会让该流道的队头永久卡死，回调抛会让异常穿出 OnTick
        /// （<c>TickScheduler</c> 不接异常）并中止整拍。
        /// 二、不要登记「已经完成」的作业：它会在紧随其后的回收里立刻被放出；若回调无条件再登记，就成了死循环。
        /// 三、不要在回调内调用 <see cref="HomeReset"/>：它只清字典、不中止正在遍历的 List，
        /// 已作废的作业仍会被继续触发。
        /// </remarks>
        protected void TrackJob(int lane, Workpiece workpiece, Func<bool> isCompleted, Action<StationContext, Workpiece> onCompleted)
        {
            CheckLane(lane);
            if (workpiece == null)
                throw new ArgumentNullException(nameof(workpiece));
            if (isCompleted == null)
                throw new ArgumentNullException(nameof(isCompleted));
            if (onCompleted == null)
                throw new ArgumentNullException(nameof(onCompleted));

            List<PendingJob> queue;
            if (!_jobs.TryGetValue(lane, out queue))
            {
                queue = new List<PendingJob>();
                _jobs[lane] = queue;
            }
            queue.Add(new PendingJob
            {
                Workpiece = workpiece,
                IsCompleted = isCompleted,
                OnCompleted = onCompleted,
            });
        }

        /// <summary>
        /// 回收该流道已完成的作业，返回本次回收件数。从头依次取，遇到第一件未完成立即停：
        /// 后发起却先完成的作业不得越过前面的，保证回调触发顺序等于发起顺序。
        /// </summary>
        /// <remarks>
        /// 与 <see cref="TrackJob"/> 相同的三条使用约束：判据与回调不得抛异常（判据抛会卡死该流道队头，
        /// 回调抛会让异常穿出 OnTick 并中止整拍）；回调内不要调用 <see cref="HomeReset"/>；
        /// 也不要递归登记已完成作业（它会在本次回收里立刻再被放出）。
        /// </remarks>
        protected int DrainCompletedJobs(StationContext ctx, int lane)
        {
            CheckLane(lane);
            List<PendingJob> queue;
            if (!_jobs.TryGetValue(lane, out queue))
                return 0;

            var drained = 0;
            while (queue.Count > 0 && queue[0].IsCompleted())
            {
                var job = queue[0];
                queue.RemoveAt(0);
                drained++;
                // 用 tick 传进来的 ctx，绝不用 Capture 的旧 ctx。
                job.OnCompleted(ctx, job.Workpiece);
            }
            return drained;
        }

        protected void Goto(int lane, int step)
        {
            CheckLane(lane);
            var from = Lanes[lane].Step;
            if (from != step)
                RecordTransition(lane, from, step, Lanes[lane].StepEnteredTick);
            Lanes[lane].Step = step;
            Lanes[lane].StepEnteredTick = _stationTicks;
            _lastStep[lane] = step;
        }

        /// <summary>
        /// 追加一条跳转记录。同号跳转（只重置计时）不算跳转，由调用方先行过滤。
        /// </summary>
        void RecordTransition(int lane, int from, int to, long enteredTick)
        {
            var buffer = _history[lane];
            if (buffer == null)
            {
                buffer = new StepTransition[TransitionCapacity];
                _history[lane] = buffer;
            }

            var transition = new StepTransition(from, to, _stationTicks, _stationTicks - enteredTick);

            if (_historyCount[lane] < TransitionCapacity)
            {
                buffer[(_historyHead[lane] + _historyCount[lane]) % TransitionCapacity] = transition;
                _historyCount[lane]++;
                return;
            }

            // 满了：覆盖最旧一条并前移队头，保证读出顺序仍是旧 -> 新。
            buffer[_historyHead[lane]] = transition;
            _historyHead[lane] = (_historyHead[lane] + 1) % TransitionCapacity;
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
