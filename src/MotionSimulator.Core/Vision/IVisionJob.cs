using System;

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
}
