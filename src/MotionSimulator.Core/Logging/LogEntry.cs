using System;
using MotionSimulator.Core.Stations;

namespace MotionSimulator.Core.Logging
{
    public class LogEntry
    {
        public TimeSpan At;

        public LogLevel Level;

        public StationId? Station;

        public int Lane;

        public int Step;

        public string Message;
    }
}
