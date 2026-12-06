using System;
using System.Collections.Generic;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 回放比对器：两份逐 tick 录制是否走过同一条轨迹。它只比对已录下的结果、不驱动工站；
    /// 另一份轨迹要用 <see cref="TickRecorder.Capture(TickScheduler, MotionSimulator.Core.Io.IIoBus, MotionSimulator.Core.Alarms.AlarmCenter, int)"/> 重跑生成再比。
    /// </summary>
    public sealed class ReplayPlayer
    {
        readonly List<TickRecord> _records;

        public ReplayPlayer(IReadOnlyList<TickRecord> records)
        {
            if (records == null)
                throw new ArgumentNullException(nameof(records));
            _records = new List<TickRecord>(records);
        }

        public IReadOnlyList<TickRecord> Records
        {
            get { return _records; }
        }

        /// <summary>
        /// 逐 tick 比 Tick/State/Steps/Inputs/Outputs/Alarms/Workpieces。Now 不比：它由 tick × tickMs 唯一决定，
        /// 比它只是把 Tick 的比较再做一遍。State 必须比：步骤与 IO 完全一致而一个 Running 一个 Paused
        /// 是真差异，恰恰意味着工站在不该跑的时候跑了。
        /// </summary>
        public bool Matches(ReplayPlayer other)
        {
            if (other == null)
                return false;
            if (_records.Count != other._records.Count)
                return false;

            for (int i = 0; i < _records.Count; i++)
            {
                var a = _records[i];
                var b = other._records[i];
                if (a.Tick != b.Tick)
                    return false;
                if (!string.Equals(a.State, b.State, StringComparison.Ordinal))
                    return false;

                if (!SameInts(a.Steps, b.Steps) || !SameBools(a.Inputs, b.Inputs) || !SameBools(a.Outputs, b.Outputs)
                    || !SameStrings(a.Alarms, b.Alarms) || !SameStrings(a.Workpieces, b.Workpieces))
                    return false;
            }
            return true;
        }

        static bool SameInts(int[] x, int[] y)
        {
            if (x.Length != y.Length)
                return false;
            for (int i = 0; i < x.Length; i++)
            {
                if (x[i] != y[i])
                    return false;
            }
            return true;
        }

        static bool SameBools(bool[] x, bool[] y)
        {
            if (x.Length != y.Length)
                return false;
            for (int i = 0; i < x.Length; i++)
            {
                if (x[i] != y[i])
                    return false;
            }
            return true;
        }

        static bool SameStrings(string[] x, string[] y)
        {
            if (x.Length != y.Length)
                return false;
            for (int i = 0; i < x.Length; i++)
            {
                if (!string.Equals(x[i], y[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }
    }
}
