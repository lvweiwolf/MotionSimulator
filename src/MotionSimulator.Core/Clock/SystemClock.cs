using System;
using System.Diagnostics;

namespace MotionSimulator.Core.Clock
{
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
