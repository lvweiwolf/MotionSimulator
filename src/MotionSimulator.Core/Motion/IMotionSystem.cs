using System;

namespace MotionSimulator.Core.Motion
{
    /// <summary>
    /// 轴运动抽象。成员与遗留 <c>PCMotion\CardInterface.cs</c> 的轴操作一一对应，
    /// 以便迁移工站代码时按名字直译而不必重想语义。
    /// </summary>
    public interface IMotionSystem
    {
        /// <summary>对应遗留的伺服上使能，是 <c>AxMove</c> / <c>AxHome1</c> 能生效的前提。</summary>
        void Enable(AXIS axis);

        /// <summary>对应遗留的使能状态查询。</summary>
        bool IsEnabled(AXIS axis);

        /// <summary>对应遗留 <c>CardInterface.AxMove(AXIS, MoveType, double, double)</c> 的绝对定位形式；<paramref name="rate"/> 是倍率，仿真实现中不参与时长计算（时长由 <c>SetMoveDuration</c> 决定，真实实现按 <c>Dic_AxisParams</c> 的速度换算）。</summary>
        void MoveAbsolute(AXIS axis, double pos, double rate);

        /// <summary>对应遗留 <c>CardInterface.AxMoveDone(AXIS, double, out bool)</c> 的"到点"结论。</summary>
        bool IsMoveDone(AXIS axis);

        /// <summary>对应遗留 <c>AxMoveClass</c> 里 <c>AxMoveDone</c> 返回 false 后由 <c>AxStatus</c> 判驱动报警的分支。</summary>
        bool IsMoveFaulted(AXIS axis, out AxisFaultKind kind);

        /// <summary>对应遗留 <c>CardInterface.AxStop(AXIS)</c>：停单轴，位置保持，不产生新故障也不消除既有故障标志，复位须经 <c>ClearAlarm</c>。</summary>
        void Stop(AXIS axis);

        /// <summary>对应遗留的整机急停：所有轴运动状态清空，位置保持。</summary>
        void EmergencyStop();

        /// <summary>
        /// 对应遗留 <c>CardInterface.AxHome1(AXIS, int HomeStep)</c>。遗留分 <c>HomeStep</c> 0/1/2 三段相继调用
        /// （见 <c>AxMoveClass</c> case 50/55/60），此处以单次调用 + 整体超时表达同一序列；
        /// <paramref name="timeoutMs"/> 是整段回原的总超时预算。遗留的每段 <c>DelayT</c> 是分段超时、各段独立计时的语义，
        /// 新接口有意收敛成一个总预算，迁移时按整段耗时估。
        /// </summary>
        void StartHome(AXIS axis, int timeoutMs);

        /// <summary>对应遗留 <c>CardInterface.AxHomeDone1(AXIS, int HomeStep)</c> 的"本段回原结束"判定。</summary>
        bool IsHomeDone(AXIS axis);

        /// <summary>对应遗留回原流程的超时与原点感应器缺失报警。</summary>
        bool IsHomeFaulted(AXIS axis, out AxisFaultKind kind);

        /// <summary>对应遗留的轴当前位置读取。</summary>
        double GetPosition(AXIS axis);

        /// <summary>对应遗留 <c>CardInterface.LimitSoft(AXIS, bool)</c>。</summary>
        void SetSoftLimit(AXIS axis, bool on);

        /// <summary>对应遗留 <c>CardInterface.ClearAlarm(AXIS)</c>：清驱动报警与到点/回原完成标志。</summary>
        void ClearAlarm(AXIS axis);

        /// <summary>
        /// 每个 tick 由调度器调用一次。真实实现用于刷新卡缓存并给到位判定去抖；
        /// 与 <c>IVisionSystem.Poll()</c> / <c>IDeviceChannel.Poll()</c> 同形，调度器才能统一驱动三个硬件子系统。
        /// </summary>
        void Poll();
    }

    public enum AxisFaultKind
    {
        None, HomeStartFailed, HomeTimeout, HomeSensorMissing,
        PositionFailed, LimitHit, DriveAlarm
    }
}
