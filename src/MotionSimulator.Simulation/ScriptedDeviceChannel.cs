using System;
using System.Collections.Generic;
using MotionSimulator.Core.Clock;
using MotionSimulator.Core.Devices;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 设备通道仿真：按脚本队列依序返回结果，完成时长与超时都由虚拟时钟判定。
    /// 脚本条目在 <c>Start</c> 时即被出队，所以超时后重试拿到的是下一条目，而不是同一条重放——
    /// 需要"超时后重试成功"的场景必须显式排两条。
    /// </summary>
    public class ScriptedDeviceChannel : IDeviceChannel
    {
        readonly IClock _clock;
        readonly Queue<Entry> _script = new Queue<Entry>();
        readonly List<ScriptedDeviceJob> _active = new List<ScriptedDeviceJob>();

        class Entry
        {
            public string Command;
            public TimeSpan Duration;
            public bool Success;
            public string Payload;
        }

        public ScriptedDeviceChannel(IClock clock)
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

        public void Enqueue(string command, TimeSpan duration, bool success, string payload)
        {
            _script.Enqueue(new Entry { Command = command, Duration = duration, Success = success, Payload = payload });
        }

        public IDeviceJob Start(string command, int timeoutMs)
        {
            if (timeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(timeoutMs), "命令超时必须为正");
            // 同 ScriptedVision：队首不匹配时不出队，避免上一条命令的返回被当成这一条的。
            if (_script.Count == 0 || _script.Peek().Command != command)
                return ScriptedDeviceJob.Failed("未脚本化: " + command);
            var e = _script.Dequeue();
            // 零时长条目同样只在 Poll 里完成，不同步完成，使所有 job 的完成时刻都落在 tick 边界上。
            var job = new ScriptedDeviceJob(e.Success, e.Payload, _clock.Now, e.Duration, timeoutMs, command, false);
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

    class ScriptedDeviceJob : IDeviceJob
    {
        readonly string _command;
        readonly string _payload;
        readonly TimeSpan _startAt;
        readonly TimeSpan _duration;
        readonly int _timeoutMs;
        string _failureReason;
        bool _completed;

        internal ScriptedDeviceJob(bool success, string payload, TimeSpan startAt, TimeSpan duration, int timeoutMs, string command, bool completed)
        {
            Success = success;
            _payload = payload;
            _command = command;
            _startAt = startAt;
            _duration = duration;
            _timeoutMs = timeoutMs;
            _failureReason = success ? null : payload;
            _completed = completed;
        }

        internal static IDeviceJob Failed(string reason)
        {
            return new ScriptedDeviceJob(false, string.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, string.Empty, true)
            {
                _failureReason = reason
            };
        }

        public bool IsCompleted
        {
            get { return _completed; }
        }

        public bool Success { get; private set; }

        public bool TimedOut { get; private set; }

        public string Payload
        {
            get { return Success ? _payload : string.Empty; }
        }

        public bool TryGetFailure(out string reason)
        {
            if (Success)
            {
                reason = null;
                return false;
            }
            reason = _failureReason;
            return true;
        }

        internal void Advance(TimeSpan now)
        {
            if (_completed)
                return;
            // 超时优先：否则脚本完成时长大于 timeoutMs 时永远先完成，超时分支不可能触发。
            if (now - _startAt >= TimeSpan.FromMilliseconds(_timeoutMs))
            {
                Success = false;
                TimedOut = true;
                _failureReason = "超时: " + _command;
                _completed = true;
                return;
            }
            if (now - _startAt >= _duration)
                _completed = true;
        }
    }
}
