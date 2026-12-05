namespace MotionSimulator.Core.Stations
{
    /// <summary>一条流道的步骤状态。由工站基类维护，调度器与记录器只读。</summary>
    public class LaneState
    {
        public int Step;

        /// <summary>进入当前步骤时工站自己的 tick 序号，不是调度器的全局 tick。</summary>
        public long StepEnteredTick;

        public int RetryCount;
    }
}
