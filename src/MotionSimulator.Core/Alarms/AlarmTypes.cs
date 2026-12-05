using System;
using MotionSimulator.Core.Stations;

namespace MotionSimulator.Core.Alarms
{
    public enum AlarmCategory
    {
        Io,
        Scan,
        Business,
        Comm,
        Axis
    }

    /// <summary>报警登记项。取代遗留工程中由调用现场拼字符串的报警文本。</summary>
    public readonly struct AlarmCode
    {
        public AlarmCode(int value, AlarmCategory category, string text)
        {
            Value = value;
            Category = category;
            Text = text;
        }

        public int Value { get; }

        public AlarmCategory Category { get; }

        public string Text { get; }

        public override string ToString()
        {
            return Value + " " + Text;
        }
    }

    /// <summary>一次报警发生的现场快照：哪个站、哪条道、哪一步、什么位置、什么 IO 状态。</summary>
    public class AlarmRecord
    {
        public AlarmCode Code { get; set; }

        public string Message { get; set; }

        public StationId Station { get; set; }

        public int Lane { get; set; }

        public int Step { get; set; }

        public TimeSpan At { get; set; }

        public double[] AxisPositions { get; set; }

        public bool[] InputSnapshot { get; set; }

        /// <summary>遗留报警号，用于与历史记录、设备手册和维修经验对齐。</summary>
        public int LegacyCode { get; set; }
    }
}
