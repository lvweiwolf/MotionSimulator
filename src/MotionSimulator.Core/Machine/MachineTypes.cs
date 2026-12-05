namespace MotionSimulator.Core.Machine
{
    /// <summary>整机相位。取代遗留工程中互相独立的 AutoHome / AutoHomeOK / AutoStart / TestMode1 / TestMode2 / Stop / BtPause 布尔量。</summary>
    public enum MachineState
    {
        Idle,
        Homing,
        Ready,
        Running,
        Paused,
        Faulted,
        EStopped
    }

    /// <summary>一次安全评估的结论。评估本身由 <c>SafetyEvaluator</c> 实现，本类型只承载结果。</summary>
    public readonly struct SafetyResult
    {
        public SafetyResult(bool emergencyActive, bool doorOpen, bool shouldPause, bool shouldEStop, string reason)
        {
            EmergencyActive = emergencyActive;
            DoorOpen = doorOpen;
            ShouldPause = shouldPause;
            ShouldEStop = shouldEStop;
            Reason = reason;
        }

        public bool EmergencyActive { get; }

        public bool DoorOpen { get; }

        public bool ShouldPause { get; }

        public bool ShouldEStop { get; }

        public string Reason { get; }
    }

    /// <summary>
    /// 每 tick 安全评估。由调度器在 IO 快照建立之后、判断急停之前调用，
    /// 评估期间可改状态机、可写安全输出；抛出的异常由调度器原样冒出不吞掉。
    /// </summary>
    public interface ISafetyEvaluator
    {
        SafetyResult Evaluate();
    }
}
