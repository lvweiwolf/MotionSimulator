namespace MotionSimulator.Core.Stations
{
    public enum StationId
    {
        Pick, NgBelt, InBelt, CodeBelt,
        LcdBelt1, LcdBelt2, BlackBelt, BlackBuf,
        CamBelt, CamBuf, LightBelt, LightBuf,
        OutBelt, AdbInit
    }

    /// <summary>一条流道的步骤状态。由工站基类维护，调度器与记录器只读。</summary>
    public class LaneState
    {
        public int Step;

        /// <summary>进入当前步骤时工站自己的 tick 序号，不是调度器的全局 tick。</summary>
        public long StepEnteredTick;

        public int RetryCount;
    }

    /// <summary>
    /// 一次步骤跳转的记录。现场排查"为什么卡在这步"时，光看当前步号不够——
    /// 还需要知道从哪来、在上一步停了多久、是第几拍跳的。
    /// </summary>
    public struct StepTransition
    {
        public readonly int From;
        public readonly int To;

        /// <summary>跳转发生在工站自己的第几拍。</summary>
        public readonly long AtTick;

        /// <summary>在 <see cref="From"/> 步一共停留了多少拍。</summary>
        public readonly long ElapsedTicks;

        public StepTransition(int from, int to, long atTick, long elapsedTicks)
        {
            From = from;
            To = to;
            AtTick = atTick;
            ElapsedTicks = elapsedTicks;
        }
    }

    public sealed class StationDescriptor
    {
        public StationDescriptor(StationId id, string displayName, int lanes)
        {
            Id = id;
            DisplayName = displayName;
            Lanes = lanes;
        }

        public StationId Id { get; private set; }

        public string DisplayName { get; private set; }

        public int Lanes { get; private set; }
    }

    public interface IStation
    {
        StationId Id { get; }

        int LaneCount { get; }

        string DisplayName { get; }

        /// <summary>调度器做卡步检测、记录器做回放都靠它读步骤，因此必须在接口上暴露。</summary>
        LaneState[] Lanes { get; }

        void Init(StationContext ctx);

        void HomeReset(StationContext ctx);

        void Tick(StationContext ctx);

        void OnFault(StationContext ctx);

        void OnResume(StationContext ctx);

        bool IsHomeDone { get; }
    }
}
