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
        const int StepWaitTrigger = 0;
        const int StepRaise = 10;
        const int StepHold = 20;
        const int StepClear = 30;
        const int StepDone = 40;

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
                switch (Lanes[i].Step)
                {
                    case StepWaitTrigger:
                        if (ctx.In(_trigger))
                            Goto(i, StepRaise);
                        break;
                    case StepRaise:
                        ctx.Out(_response, true);
                        Goto(i, StepHold);
                        break;
                    case StepHold:
                        if (StepElapsed(ctx, i, 200))
                            Goto(i, StepClear);
                        break;
                    case StepClear:
                        ctx.Out(_response, false);
                        Goto(i, StepDone);
                        break;
                }
            }
        }
    }
}
