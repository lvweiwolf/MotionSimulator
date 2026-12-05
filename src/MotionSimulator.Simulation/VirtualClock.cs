using System;
using MotionSimulator.Core.Clock;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 虚拟时钟：时间只随 <see cref="Advance"/> 前进，与真实时间完全无关，
    /// 使动作序列可在毫秒内跑完且结果可重现。
    /// </summary>
    public class VirtualClock : IClock
    {
        TimeSpan _now;

        public VirtualClock()
            : this(TimeSpan.Zero)
        {
        }

        public VirtualClock(TimeSpan start)
        {
            _now = start;
        }

        public TimeSpan Now
        {
            get { return _now; }
        }

        /// <summary>
        /// 推进 delta（"推进了"语义，非"推进到"）。为负或会溢出 <see cref="TimeSpan.MaxValue"/> 时
        /// 抛 <see cref="ArgumentOutOfRangeException"/>，且不改动当前时间。
        /// </summary>
        public void Advance(TimeSpan delta)
        {
            if (delta < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException("delta", delta, "虚拟时钟只能前进，不能倒退。");
            if (delta > TimeSpan.MaxValue - _now)
                throw new ArgumentOutOfRangeException("delta", delta, "虚拟时钟溢出。");
            _now += delta;
        }

        /// <summary>
        /// 直接设定当前时间（可回退）。仅供回放定位与测试布置，不得在调度循环内调用。
        /// 这是仿真设施、不在 <see cref="IClock"/> 契约内，不影响按接口编程的调度器。
        /// </summary>
        public void SetNow(TimeSpan value)
        {
            _now = value;
        }
    }
}
