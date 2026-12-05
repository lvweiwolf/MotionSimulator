using MotionSimulator.Core.Io;
using MotionSimulator.Core.Motion;

namespace MotionSimulator.Core.Alarms
{
    /// <summary>
    /// 报警号的唯一事实来源。每条报警有固定的 <see cref="AlarmCode.Value"/>、类别和文本；
    /// 遗留报警号经 <see cref="LegacyCodeOf"/> 换算，见 <see cref="LegacyAlarmCodes"/>。
    /// </summary>
    public static class AlarmCatalog
    {
        public static readonly AlarmCode AxisHomeStartFailed =
            new AlarmCode(6001, AlarmCategory.Axis, "回零启动失败");

        public static readonly AlarmCode AxisHomeTimeout =
            new AlarmCode(6002, AlarmCategory.Axis, "回零超时");

        public static readonly AlarmCode AxisHomeSensorMissing =
            new AlarmCode(6003, AlarmCategory.Axis, "原点无信号");

        public static readonly AlarmCode AxisPositionFailed =
            new AlarmCode(6004, AlarmCategory.Axis, "定位失败");

        public static readonly AlarmCode AxisLimitHit =
            new AlarmCode(6005, AlarmCategory.Axis, "接触限位");

        public static readonly AlarmCode AxisDriveAlarm =
            new AlarmCode(6006, AlarmCategory.Axis, "驱动报警");

        /// <summary>IO 点报警。值即遗留号，与 <see cref="LegacyAlarmCodes.Io"/> 逐项相等。</summary>
        public static AlarmCode ForInput(INPUT p, bool on)
        {
            return new AlarmCode(LegacyAlarmCodes.Io(p, on), AlarmCategory.Io,
                p.ToString() + (on ? "感应失败" : "感应仍存在"));
        }

        /// <summary>按报警所属类别换算本文档对应的遗留报警号。</summary>
        public static int LegacyCodeOf(AlarmCode c, AXIS a)
        {
            switch (c.Category)
            {
                case AlarmCategory.Axis:
                    return LegacyAlarmCodes.AxisLegacy(AxisKindOf(c), a);
                default:
                    return c.Value;
            }
        }

        static AxisFaultKind AxisKindOf(AlarmCode c)
        {
            if (c.Value == AxisHomeStartFailed.Value) return AxisFaultKind.HomeStartFailed;
            if (c.Value == AxisHomeTimeout.Value) return AxisFaultKind.HomeTimeout;
            if (c.Value == AxisHomeSensorMissing.Value) return AxisFaultKind.HomeSensorMissing;
            if (c.Value == AxisPositionFailed.Value) return AxisFaultKind.PositionFailed;
            if (c.Value == AxisLimitHit.Value) return AxisFaultKind.LimitHit;
            if (c.Value == AxisDriveAlarm.Value) return AxisFaultKind.DriveAlarm;
            return AxisFaultKind.None;
        }
    }
}
