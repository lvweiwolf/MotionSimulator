namespace MotionSimulator.Core.Devices
{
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
