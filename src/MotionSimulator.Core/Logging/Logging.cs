using System;
using MotionSimulator.Core.Stations;

namespace MotionSimulator.Core.Logging
{
    public enum LogLevel
    {
        Debug,
        Info,
        Warn,
        Error
    }

    public class LogEntry
    {
        public TimeSpan At;

        public LogLevel Level;

        public StationId? Station;

        public int Lane;

        public int Step;

        public string Message;
    }

    public interface ILogSink
    {
        void Write(LogEntry entry);
    }

    /// <summary>丢弃全部日志，供测试与无日志场景使用，避免调用方到处判空。</summary>
    public sealed class NullLogSink : ILogSink
    {
        public static readonly ILogSink Instance = new NullLogSink();

        public void Write(LogEntry entry)
        {
        }
    }
}
