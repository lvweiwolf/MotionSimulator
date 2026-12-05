using System;
using System.Diagnostics;

namespace MotionSimulator.Core.Clock
{
    /// <summary>
    /// 时间源抽象。所有时间感知都必须经由它，不得直接使用墙钟。
    /// <see cref="Now"/> 是不受系统时间调整影响的单调计时源（不是 <c>DateTime.Now</c>），
    /// 经由本接口只能让它前进：<see cref="Advance"/> 不会倒退，接口本身也不提供回退时间的能力。
    /// 因此按接口编程的调度器可以安全地用 <c>Now - t0</c> 当步长。
    /// </summary>
    public interface IClock
    {
        /// <summary>当前时间。经由本接口单调前进，不受系统时间调整影响。</summary>
        TimeSpan Now { get; }

        /// <summary>推进时间，只前进不倒退。墙钟实现下为空操作，虚拟时钟下可直接快进。</summary>
        void Advance(TimeSpan delta);
    }

    /// <summary>
    /// 墙钟实现。基于 <see cref="Stopwatch"/>，不受系统时间调整影响，保证单调递增。
    /// </summary>
    public class SystemClock : IClock
    {
        readonly Stopwatch _sw = Stopwatch.StartNew();

        public TimeSpan Now
        {
            get { return _sw.Elapsed; }
        }

        /// <summary>墙钟无法被外部快进，空操作。</summary>
        public void Advance(TimeSpan delta)
        {
        }
    }
}
