namespace MotionSimulator.Core.Logging
{
    /// <summary>丢弃全部日志，供测试与无日志场景使用，避免调用方到处判空。</summary>
    public sealed class NullLogSink : ILogSink
    {
        public static readonly ILogSink Instance = new NullLogSink();

        public void Write(LogEntry entry)
        {
        }
    }
}
