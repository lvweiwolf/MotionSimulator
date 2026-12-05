using System;
using MotionSimulator.Core.Clock;
using MotionSimulator.Core.Motion;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 运动系统仿真：动作完成与超时都按虚拟时钟判定，故障可注入，
    /// 使工站层的"定位失败重试一次"等分支在无实机条件下可被确定性验证。
    /// </summary>
    public class SimulatedMotionSystem : IMotionSystem
    {
        static readonly int AxisCount = Enum.GetValues(typeof(AXIS)).Length;

        readonly IClock _clock;
        readonly AxisState[] _axes = new AxisState[AxisCount];
        TimeSpan _moveDuration = TimeSpan.FromMilliseconds(200);
        TimeSpan _homeDuration = TimeSpan.FromMilliseconds(500);

        class AxisState
        {
            public double Position;
            public double Target;
            public TimeSpan MoveStartAt;
            public bool MoveActive;
            public bool MoveDone;
            public AxisFaultKind MoveFault;

            public TimeSpan HomeStartAt;
            public int HomeTimeoutMs;
            public bool HomeActive;
            public bool HomeDone;
            public AxisFaultKind HomeFault;

            public AxisFaultKind PendingFault;
            public bool SoftLimit;
            public bool Enabled;
        }

        public SimulatedMotionSystem(IClock clock)
        {
            if (clock == null)
                throw new ArgumentNullException(nameof(clock));
            _clock = clock;
            for (int i = 0; i < _axes.Length; i++)
                _axes[i] = new AxisState();
        }

        public void SetMoveDuration(TimeSpan d)
        {
            _moveDuration = d;
        }

        public void SetHomeDuration(TimeSpan d)
        {
            _homeDuration = d;
        }

        /// <summary>注入一次性故障：本轴下一次完成的 move 或 home 会失败，之后自动失效。</summary>
        public void InjectFault(AXIS axis, AxisFaultKind kind)
        {
            _axes[(int)axis].PendingFault = kind;
        }

        public void Enable(AXIS axis)
        {
            _axes[(int)axis].Enabled = true;
        }

        public bool IsEnabled(AXIS axis)
        {
            return _axes[(int)axis].Enabled;
        }

        public void MoveAbsolute(AXIS axis, double pos, double rate)
        {
            var s = _axes[(int)axis];
            s.Target = pos;
            s.MoveStartAt = _clock.Now;
            s.MoveActive = true;
            s.MoveDone = false;
            s.MoveFault = AxisFaultKind.None;
            s.HomeActive = false;
            s.HomeDone = false;
            s.HomeFault = AxisFaultKind.None;
        }

        public bool IsMoveDone(AXIS axis)
        {
            return _axes[(int)axis].MoveDone;
        }

        public bool IsMoveFaulted(AXIS axis, out AxisFaultKind kind)
        {
            kind = _axes[(int)axis].MoveFault;
            return kind != AxisFaultKind.None;
        }

        public void Stop(AXIS axis)
        {
            var s = _axes[(int)axis];
            s.MoveActive = false;
            s.MoveDone = false;
            s.HomeActive = false;
            s.HomeDone = false;
        }

        public void EmergencyStop()
        {
            foreach (var s in _axes)
            {
                s.MoveActive = false;
                s.MoveDone = false;
                s.HomeActive = false;
                s.HomeDone = false;
            }
        }

        public void StartHome(AXIS axis, int timeoutMs)
        {
            if (timeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(timeoutMs), "回原超时必须为正");
            var s = _axes[(int)axis];
            s.MoveActive = false;
            s.MoveDone = false;
            s.MoveFault = AxisFaultKind.None;
            s.HomeStartAt = _clock.Now;
            s.HomeTimeoutMs = timeoutMs;
            s.HomeActive = true;
            s.HomeDone = false;
            s.HomeFault = AxisFaultKind.None;
        }

        public bool IsHomeDone(AXIS axis)
        {
            return _axes[(int)axis].HomeDone;
        }

        public bool IsHomeFaulted(AXIS axis, out AxisFaultKind kind)
        {
            kind = _axes[(int)axis].HomeFault;
            return kind != AxisFaultKind.None;
        }

        public double GetPosition(AXIS axis)
        {
            return _axes[(int)axis].Position;
        }

        public void SetSoftLimit(AXIS axis, bool on)
        {
            _axes[(int)axis].SoftLimit = on;
        }

        public void ClearAlarm(AXIS axis)
        {
            var s = _axes[(int)axis];
            s.MoveFault = AxisFaultKind.None;
            s.HomeFault = AxisFaultKind.None;
            s.MoveDone = false;
            s.HomeDone = false;
        }

        public void Poll()
        {
            var now = _clock.Now;
            foreach (var s in _axes)
                PollAxis(s, now);
        }

        void PollAxis(AxisState s, TimeSpan now)
        {
            // home 分支末尾的 return 会跳过其后所有分支：新增动作类型必须在各分支入口显式互斥清理，不能只在末尾追加 if。
            if (s.HomeActive)
            {
                // 超时必须先于完成判定，否则 HomeDuration > timeoutMs 时永远先完成、超时分支不可能触发。
                // 超时不消费 PendingFault：这一次是超时失败，注入的故障留给下一次动作。
                if (now - s.HomeStartAt >= TimeSpan.FromMilliseconds(s.HomeTimeoutMs))
                {
                    s.HomeFault = AxisFaultKind.HomeTimeout;
                    s.HomeActive = false;
                    return;
                }
                if (s.PendingFault != AxisFaultKind.None)
                {
                    s.HomeFault = s.PendingFault;
                    s.PendingFault = AxisFaultKind.None;
                    s.HomeActive = false;
                    return;
                }
                if (now - s.HomeStartAt >= _homeDuration)
                {
                    s.Position = 0;
                    s.HomeDone = true;
                    s.HomeActive = false;
                }
                return;
            }

            if (!s.MoveActive)
                return;

            if (s.PendingFault != AxisFaultKind.None)
            {
                s.MoveFault = s.PendingFault;
                s.PendingFault = AxisFaultKind.None;
                s.MoveActive = false;
                return;
            }
            if (now - s.MoveStartAt >= _moveDuration)
            {
                s.Position = s.Target;
                s.MoveDone = true;
                s.MoveActive = false;
            }
        }
    }
}
