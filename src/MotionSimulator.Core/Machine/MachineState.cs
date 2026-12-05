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
}
