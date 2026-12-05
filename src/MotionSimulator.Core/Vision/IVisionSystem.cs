namespace MotionSimulator.Core.Vision
{
    /// <summary>
    /// 视觉抽象。按"发起 + 每 tick 轮询"设计：不返回 <c>Task</c>，避免机制层引入并发，
    /// 与确定性 tick 一致。
    /// </summary>
    public interface IVisionSystem
    {
        /// <summary>
        /// 发起一次检测，对应遗留 <c>MaterialDevice.TestCameraAsync</c>（拍照+算法，结果在 <c>TaskCameraCapture</c>
        /// 上按 <c>GetAwaiter().IsCompleted</c> 轮询）以及 <c>CCDFunction</c> 里按 <c>CCDItems</c> 找特征/条码的调用。
        /// <paramref name="itemName"/> 是检测项（遗留 <c>CCDItems</c> 的名字），<paramref name="recipe"/> 是配方参数。
        /// 队列无匹配条目时返回一个 <c>Start</c> 返回时即已完成、<see cref="IVisionJob.Success"/> 为 false 的 job，
        /// 其 <see cref="IVisionJob.TryGetFailure"/> 的原因以 <c>未脚本化: </c> 开头。
        /// </summary>
        IVisionJob Start(string itemName, string recipe);

        /// <summary>每个 tick 由调度器调用一次，推进所有进行中的请求。</summary>
        void Poll();
    }
}
