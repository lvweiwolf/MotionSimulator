using System;
using System.Collections.Generic;
using MotionSimulator.Core.Io;

namespace MotionSimulator.Core.Alarms
{
    public static class SafeOutputs
    {
        // 新系统新增的最小已确认集，不是完整清单：遗留 PauseStop 标志默认 false 且不从文件反序列化
        // （PCMotion\Motion\IOClass.cs:39、PCMotion\Motion\MotionMain.cs:213-243），现场实际一路输出都不关。
        // 完整清单要按电气图纸逐点确认阀型（单控/双控）与安全态，见 spec 风险项 R10。
        public static readonly IReadOnlyList<OUTPUT> All = new[]
        {
            OUTPUT.启动按钮灯,
            OUTPUT.NG皮带启动,
            OUTPUT.LCD测试1_1光源开启,
            OUTPUT.LCD测试2_1光源开启
        };

        // 只写不提交：提交归调度器在 tick 末尾统一做。自己提交会提前把写缓冲落到输出镜像，
        // 与调度器本 tick 稍后写同一槽位的工站输出争用，最终落地的值取决于调用顺序。
        public static void TurnOffAll(IIoBus io)
        {
            if (io == null)
                throw new ArgumentNullException(nameof(io));

            for (int i = 0; i < All.Count; i++)
                io.Write(All[i], false);
        }
    }
}
