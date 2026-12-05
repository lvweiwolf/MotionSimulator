using System;
using MotionSimulator.Core.Machine;

namespace MotionSimulator.Core.Scheduling
{
    /// <summary>一个 tick 跑的观测量，供上层界面与回放记录使用。</summary>
    public sealed class TickResult
    {
        public TickResult(long tick, TimeSpan now, MachineState state, int stationsExecuted, bool faultedMidTick)
        {
            Tick = tick;
            Now = now;
            State = state;
            StationsExecuted = stationsExecuted;
            FaultedMidTick = faultedMidTick;
        }

        public long Tick { get; }

        public TimeSpan Now { get; }

        public MachineState State { get; }

        public int StationsExecuted { get; }

        public bool FaultedMidTick { get; }
    }
}
