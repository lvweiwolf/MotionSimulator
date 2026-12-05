namespace PCMotion.Core.Motion
{
    public enum AxisFaultKind
    {
        None, HomeStartFailed, HomeTimeout, HomeSensorMissing,
        PositionFailed, LimitHit, DriveAlarm
    }
}
