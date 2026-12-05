using System;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Motion;

namespace MotionSimulator.Core.Alarms
{
    /// <summary>
    /// 遗留工程 <c>AutoRun.cs:292-365</c> 的 <c>ErrorShow</c> 报警号算术。
    /// 现场历史记录、设备手册和维修经验都按这些号来查，因此必须逐位对齐。
    /// </summary>
    public static class LegacyAlarmCodes
    {
        /// <summary>IO 点；<paramref name="on"/> 真取偶数偏移，假取奇数偏移。</summary>
        public static int Io(INPUT p, bool on)
        {
            return 1000 + 2 * (int)p + (on ? 0 : 1);
        }

        public static int Scan(smname n)
        {
            return 2000 + (int)n;
        }

        public static int Business(ErrCode e)
        {
            return 3000 + (int)e;
        }

        public static int Comm(TCPName t)
        {
            return 5000 + (int)t;
        }

        public static int AxisLegacy(AxisFaultKind k, AXIS a)
        {
            switch (k)
            {
                case AxisFaultKind.HomeStartFailed:
                    return 100 + (int)a;
                case AxisFaultKind.HomeTimeout:
                    return 150 + (int)a;
                case AxisFaultKind.HomeSensorMissing:
                    return 200 + (int)a;
                case AxisFaultKind.PositionFailed:
                    return 250 + (int)a;
                case AxisFaultKind.LimitHit:
                    return 300 + (int)a;
                case AxisFaultKind.DriveAlarm:
                    return 10000 + (int)a;
                default:
                    throw new ArgumentOutOfRangeException("k", k, "无对应遗留报警号");
            }
        }
    }
}
