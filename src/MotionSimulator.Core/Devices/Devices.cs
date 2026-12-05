namespace MotionSimulator.Core.Devices
{
    /// <summary>
    /// 一次设备命令。对应遗留 <c>AdbCommandClient.SendCommandAsync</c> 发起、<c>task.GetAwaiter().IsCompleted</c> 轮询的用法。
    /// </summary>
    public interface IDeviceJob
    {
        bool IsCompleted { get; }

        bool Success { get; }

        /// <summary>
        /// 命令返回内容。只有 <see cref="Success"/> 为真时才是有效返回值，其余情况为空串；
        /// 失败原因一律经 <see cref="TryGetFailure"/> 取。遗留 <c>TestFunction</c> 的发送超时分支同样主动丢弃返回内容。
        /// </summary>
        string Payload { get; }

        /// <summary>
        /// 超过发起时给定的超时预算。对应遗留 <c>AutoRun</c> 里 <c>TCPName</c> 超时走
        /// <c>ErrorShow</c> → <c>saveerrorinfo(5000 + (int)name, ...获取结果超时)</c> 的那条分支。
        /// </summary>
        bool TimedOut { get; }

        /// <summary>失败的详细原因（超时、命令失败、未脚本化）。成功时返回 false 且 <paramref name="reason"/> 为 null。</summary>
        bool TryGetFailure(out string reason);
    }

    /// <summary>
    /// 设备通道抽象。遗留以 <c>Action[i].Testing(TCPName.TCP1 + i, "dust,1,{ProCode}", 20000, ...)</c> 下发
    /// 并阻塞等待，机制层改为"发起 + 每 tick 轮询"。
    /// </summary>
    public interface IDeviceChannel
    {
        /// <summary>
        /// 下发一条命令，对应遗留 <c>AdbCommand</c> / <c>dust</c> 命令下发。<paramref name="timeoutMs"/> 是该次命令的等待预算，必须为正。
        /// 队列无匹配条目时返回一个 <c>Start</c> 返回时即已完成、<see cref="IDeviceJob.Success"/> 为 false、<see cref="IDeviceJob.TimedOut"/> 为 false 的 job，
        /// 其 <see cref="IDeviceJob.TryGetFailure"/> 的原因以 <c>未脚本化: </c> 开头。
        /// </summary>
        IDeviceJob Start(string command, int timeoutMs);

        /// <summary>每个 tick 由调度器调用一次，判定超时与完成。</summary>
        void Poll();
    }
}
