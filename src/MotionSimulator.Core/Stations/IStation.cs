namespace MotionSimulator.Core.Stations
{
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
