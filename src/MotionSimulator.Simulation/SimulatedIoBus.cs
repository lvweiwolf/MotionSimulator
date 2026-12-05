using System;
using System.Collections.Generic;
using MotionSimulator.Core.Io;

namespace MotionSimulator.Simulation
{
    /// <remarks>接线目标输入不接受 SetInput：Commit 每 tick 都会用源输出覆盖它，配置侧须校验链接目标不是外部设备输入。</remarks>
    public class SimulatedIoBus : IIoBus
    {
        static readonly int InputCount = Enum.GetValues(typeof(INPUT)).Length;
        static readonly int OutputCount = Enum.GetValues(typeof(OUTPUT)).Length;

        readonly WiringMap _map;
        readonly bool[] _inputs = new bool[InputCount];
        readonly bool[] _readView = new bool[InputCount];
        readonly bool[] _outputs = new bool[OutputCount];
        readonly bool[] _writeBuf = new bool[OutputCount];
        readonly List<(long Tick, INPUT P, bool V)> _scheduled = new List<(long Tick, INPUT P, bool V)>();
        long _currentTick;

        public SimulatedIoBus(WiringMap map)
        {
            if (map == null)
                throw new ArgumentNullException(nameof(map));
            _map = map;
        }

        public void SetInput(INPUT p, bool v)
        {
            _inputs[(int)p] = v;
        }

        public void ScheduleInput(long tick, INPUT p, bool v)
        {
            _scheduled.Add((tick, p, v));
        }

        public void SetInputChangeTick(long tick)
        {
            _currentTick = tick;
        }

        public void BeginSnapshot()
        {
            ApplyScheduled();
            Array.Copy(_inputs, _readView, _inputs.Length);
        }

        public bool Read(INPUT p)
        {
            return _readView[(int)p];
        }

        public void Write(OUTPUT p, bool v)
        {
            _writeBuf[(int)p] = v;
        }

        public void Commit()
        {
            Array.Copy(_writeBuf, _outputs, _outputs.Length);
            foreach (var link in _map.Links)
                _inputs[(int)link.To] = _outputs[(int)link.From];
        }

        public bool ReadOutput(OUTPUT p)
        {
            return _outputs[(int)p];
        }

        void ApplyScheduled()
        {
            var due = new List<int>();
            for (int i = 0; i < _scheduled.Count; i++)
            {
                if (_scheduled[i].Tick > _currentTick)
                    continue;
                _inputs[(int)_scheduled[i].P] = _scheduled[i].V;
                due.Add(i);
            }
            for (int i = due.Count - 1; i >= 0; i--)
                _scheduled.RemoveAt(due[i]);
        }
    }
}
