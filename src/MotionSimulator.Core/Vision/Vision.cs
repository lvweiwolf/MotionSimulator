namespace MotionSimulator.Core.Vision
{
    /// <summary>
    /// 一次视觉请求。遗留工站以 <c>Task</c> 表达拍照/算法结果，机制层改为由调用方每 tick 轮询的状态对象，
    /// 既覆盖 <c>GetAwaiter().IsCompleted</c> 式查询，也覆盖同步等待后一次取结果的用法。
    /// </summary>
    public interface IVisionJob
    {
        /// <summary>对应遗留 <c>Task.GetAwaiter().IsCompleted</c> 的轮询判定。正常请求由 <see cref="IVisionSystem.Poll"/> 推进；未脚本化请求在 <c>Start</c> 返回时即已完成。</summary>
        bool IsCompleted { get; }

        /// <summary>完成后的结论。未完成时无意义。</summary>
        bool Success { get; }

        /// <summary>
        /// 对应遗留 <c>Testing</c> 取回的 TCP 结果串。只有 <see cref="Success"/> 为真时才是有效返回值，其余情况为 null；
        /// 失败原因一律经 <see cref="TryGetFailure"/> 取。
        /// </summary>
        string Result { get; }

        /// <summary>失败的详细原因。成功时返回 false 且 <paramref name="reason"/> 为 null。</summary>
        bool TryGetFailure(out string reason);
    }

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
