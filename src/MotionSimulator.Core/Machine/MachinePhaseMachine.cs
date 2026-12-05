using System;
using System.Collections.Generic;

namespace MotionSimulator.Core.Machine
{
    /// <summary>
    /// 整机状态机。状态只能经由 <see cref="TryTransition"/> 或 <see cref="ForceEmergencyStop"/> 改变，
    /// 允许的边由静态转换表固定，不允许自转换。
    /// </summary>
    public class MachinePhaseMachine
    {
        static readonly IReadOnlyDictionary<MachineState, IReadOnlyList<MachineState>> Allowed =
            new Dictionary<MachineState, IReadOnlyList<MachineState>>
            {
                { MachineState.Idle, new[] { MachineState.Homing } },
                { MachineState.Homing, new[] { MachineState.Ready, MachineState.Idle, MachineState.Faulted, MachineState.EStopped } },
                { MachineState.Ready, new[] { MachineState.Running, MachineState.Homing, MachineState.EStopped } },
                { MachineState.Running, new[] { MachineState.Paused, MachineState.Faulted, MachineState.EStopped } },
                { MachineState.Paused, new[] { MachineState.Running, MachineState.Homing, MachineState.Faulted, MachineState.EStopped } },
                { MachineState.Faulted, new[] { MachineState.Idle, MachineState.EStopped } },
                { MachineState.EStopped, new[] { MachineState.Idle } }
            };

        public MachineState Current { get; private set; } = MachineState.Idle;

        /// <summary>
        /// 物理急停已释放。只能由外部在 <see cref="MachineState.EStopped"/> 期间置为 true；
        /// 任何进入 <see cref="MachineState.EStopped"/> 的转换都会把它清零（新一次急停的物理原因必然未解除）。
        /// </summary>
        public bool EmergencyReleased { get; set; }

        public event Action<MachineState, MachineState> Transitioned;

        public bool TryTransition(MachineState target, out string reason)
        {
            var from = Current;

            IReadOnlyList<MachineState> targets;
            if (!Allowed.TryGetValue(from, out targets) || !Contains(targets, target))
            {
                reason = $"不允许 {from} → {target}";
                return false;
            }

            if (from == MachineState.EStopped && !EmergencyReleased)
            {
                reason = $"不允许 {from} → {target}：物理急停尚未释放（EmergencyReleased 为 false）";
                return false;
            }

            Current = target;

            // 进入急停即视为新一次急停：物理原因必然未解除。按 target 判而不按 from 判或按调用方法判，
            // 才能覆盖所有进入 EStopped 的边（含 ForceEmergencyStop 之外的 Faulted/Running/Homing/Paused → EStopped）。
            if (target == MachineState.EStopped)
                EmergencyReleased = false;

            reason = null;
            RaiseTransitioned(from, target);
            return true;
        }

        public void ForceEmergencyStop()
        {
            var from = Current;
            if (from == MachineState.EStopped)
                return;

            Current = MachineState.EStopped;
            EmergencyReleased = false;
            RaiseTransitioned(from, MachineState.EStopped);
        }

        void RaiseTransitioned(MachineState from, MachineState to)
        {
            var handler = Transitioned;
            if (handler != null)
                handler(from, to);
        }

        static bool Contains(IReadOnlyList<MachineState> list, MachineState value)
        {
            for (var i = 0; i < list.Count; i++)
                if (list[i] == value)
                    return true;

            return false;
        }
    }
}
