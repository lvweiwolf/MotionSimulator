using System;
using System.Collections.Generic;
using MotionSimulator.Core.Clock;
using MotionSimulator.Core.Vision;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 视觉仿真：按脚本队列依序返回结果，完成时长由虚拟时钟判定。
    /// </summary>
    public class ScriptedVision : IVisionSystem
    {
        readonly IClock _clock;
        readonly Queue<Entry> _script = new Queue<Entry>();
        readonly List<ScriptedVisionJob> _active = new List<ScriptedVisionJob>();

        class Entry
        {
            public string ItemName;
            public TimeSpan Duration;
            public bool Success;
            public string Result;
        }

        public ScriptedVision(IClock clock)
        {
            if (clock == null)
                throw new ArgumentNullException(nameof(clock));
            _clock = clock;
        }

        /// <summary>脚本里尚未被消费的条目数。场景跑完后应断言为 0，否则多写的条目会被静默闲置。</summary>
        public int PendingCount
        {
            get { return _script.Count; }
        }

        public void Enqueue(string itemName, TimeSpan duration, bool success, string result)
        {
            _script.Enqueue(new Entry { ItemName = itemName, Duration = duration, Success = success, Result = result });
        }

        public IVisionJob Start(string itemName, string recipe)
        {
            // 队首不匹配时不出队：工站改动调用顺序后，FIFO 会把上一个工件的结果返给这一次调用，
            // 真机上表现为坐标错位/扫到别人的码且无任何报错，比直接失败更难查。
            if (_script.Count == 0 || _script.Peek().ItemName != itemName)
                return ScriptedVisionJob.Failed("未脚本化: " + itemName);
            var e = _script.Dequeue();
            // 零时长条目同样只在 Poll 里完成，不同步完成，使所有 job 的完成时刻都落在 tick 边界上。
            var job = new ScriptedVisionJob(e.Success, e.Result, _clock.Now, e.Duration, false);
            _active.Add(job);
            return job;
        }

        public void Poll()
        {
            var now = _clock.Now;
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                var job = _active[i];
                job.Advance(now);
                if (job.IsCompleted)
                    _active.RemoveAt(i);
            }
        }
    }

    class ScriptedVisionJob : IVisionJob
    {
        readonly string _result;
        readonly TimeSpan _startAt;
        readonly TimeSpan _duration;
        bool _completed;

        internal ScriptedVisionJob(bool success, string result, TimeSpan startAt, TimeSpan duration, bool completed)
        {
            Success = success;
            _result = result;
            _startAt = startAt;
            _duration = duration;
            _completed = completed;
        }

        internal static IVisionJob Failed(string reason)
        {
            return new ScriptedVisionJob(false, reason, TimeSpan.Zero, TimeSpan.Zero, true);
        }

        public bool Success { get; }

        public string Result
        {
            get { return Success ? _result : null; }
        }

        public bool IsCompleted
        {
            get { return _completed; }
        }

        public bool TryGetFailure(out string reason)
        {
            if (Success)
            {
                reason = null;
                return false;
            }
            reason = _result;
            return true;
        }

        internal void Advance(TimeSpan now)
        {
            if (!_completed && now - _startAt >= _duration)
                _completed = true;
        }
    }
}
