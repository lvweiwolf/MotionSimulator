namespace MotionSimulator.Core.Machine
{
    /// <summary>一次安全评估的结论。评估本身由 Task 12 的 <c>SafetyEvaluator</c> 实现，本类型只承载结果。</summary>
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
}
