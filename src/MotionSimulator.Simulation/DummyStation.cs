using MotionSimulator.Core.Io;
using MotionSimulator.Core.Stations;

namespace MotionSimulator.Simulation
{
    /// <summary>
    /// 只做"触发—应答"的假工站，用来在没有真实工艺逻辑时驱动整机流程跑通。
    /// 步骤号固定，便于端到端场景断言调度到哪一步，而不是断言工艺结果。
    /// </summary>
    public class DummyStation : StepStationBase
    {
        /// <summary>
        /// 步骤号集中声明为枚举。遗留工程用的是散落的裸整数，新增一步要人工挑一个不冲突的数字，
        /// 撞号了编译器也不报——换成枚举后至少能在评审和重复值测试里被看见。
        /// 显式写死数值：现场日志与回放记录里是整数，改值会让历史记录对不上。
        /// </summary>
        public enum Steps : int
        {
            WaitTrigger = 0,
            Raise = 10,
            Hold = 20,
            Clear = 30,
            Done = 40
        }

        readonly INPUT _trigger;
        readonly OUTPUT _response;

        public DummyStation(StationId id, int lanes, INPUT trigger, OUTPUT response)
            : base(id, lanes)
        {
            _trigger = trigger;
            _response = response;
        }

        protected override void OnHomeReset(StationContext ctx)
        {
            SetHomeDone(true);
        }

        protected override void OnTick(StationContext ctx)
        {
            for (int i = 0; i < Lanes.Length; i++)
            {
                switch ((Steps)Lanes[i].Step)
                {
                    case Steps.WaitTrigger:
                        if (ctx.In(_trigger))
                            Goto(i, (int)Steps.Raise);
                        break;
                    case Steps.Raise:
                        ctx.Out(_response, true);
                        Goto(i, (int)Steps.Hold);
                        break;
                    case Steps.Hold:
                        if (StepElapsed(ctx, i, 200))
                            Goto(i, (int)Steps.Clear);
                        break;
                    case Steps.Clear:
                        ctx.Out(_response, false);
                        Goto(i, (int)Steps.Done);
                        break;
                }
            }
        }
    }
}
