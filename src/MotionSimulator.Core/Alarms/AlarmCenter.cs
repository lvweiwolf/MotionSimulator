using System;
using System.Collections.Generic;

namespace MotionSimulator.Core.Alarms
{
    /// <summary>
    /// 报警汇聚点。安全评估读 <see cref="HasActive"/>，回放按 <see cref="Raised"/> 还原报警序列。
    /// </summary>
    public class AlarmCenter
    {
        readonly List<AlarmRecord> _records = new List<AlarmRecord>();

        /// <summary>报警记录是审计数据，对外只读，唯一写入途径是 <see cref="Raise"/>。</summary>
        public IReadOnlyList<AlarmRecord> Records
        {
            get { return _records; }
        }

        public bool HasActive { get; private set; }

        public event Action<AlarmRecord> Raised;

        /// <summary>先入账再置位再广播，订阅者在事件里即可读到本条记录。</summary>
        public void Raise(AlarmRecord r)
        {
            _records.Add(r);
            HasActive = true;
            var handler = Raised;
            if (handler != null) handler(r);
        }

        public void Clear()
        {
            _records.Clear();
            HasActive = false;
        }
    }
}
