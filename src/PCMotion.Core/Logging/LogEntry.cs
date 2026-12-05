using System;
using PCMotion.Core.Stations;

namespace PCMotion.Core.Logging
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
