using System;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Clock;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Logging;
using MotionSimulator.Core.Motion;

namespace MotionSimulator.Core.Machine
{
    public class SafetyEvaluator : ISafetyEvaluator
    {
        // 四扇门都要查：遗留 SafeSenser() 写的是 Consts.UseSafeDoor || (前 && 后 && 右 && 左)，而
        // Consts.UseSafeDoor 常量为 true，短路后整句恒真——现场实际一扇门都没查过。新系统恢复检查。
        static readonly INPUT[] Doors =
        {
            INPUT.前安全门, INPUT.后安全门, INPUT.左安全门, INPUT.右安全门
        };

        readonly IIoBus _io;
        readonly IMotionSystem _motion;
        readonly MachinePhaseMachine _machine;
        readonly IClock _clock;
        readonly ILogSink _log;

        bool _prevEmergency;

        public SafetyEvaluator(IIoBus io, IMotionSystem motion, MachinePhaseMachine machine, IClock clock,
            ILogSink log = null)
        {
            if (io == null)
                throw new ArgumentNullException(nameof(io));
            if (machine == null)
                throw new ArgumentNullException(nameof(machine));
            if (clock == null)
                throw new ArgumentNullException(nameof(clock));

            _io = io;
            _motion = motion;
            _machine = machine;
            _clock = clock;
            _log = log ?? NullLogSink.Instance;
        }

        public SafetyResult Evaluate()
        {
            // 急停输入是常闭：断开(false) 才代表按下。
            var emergencyActive = !_io.Read(INPUT.急停);

            var doorName = null as string;
            for (int i = 0; i < Doors.Length; i++)
            {
                if (_io.Read(Doors[i]))
                    continue;
                doorName = Doors[i].ToString();
                break;
            }

            var doorOpen = doorName != null;
            var reason = null as string;
            if (emergencyActive)
                reason = "急停断开";
            else if (doorOpen)
                reason = doorName + "打开";

            if (emergencyActive)
                OnEmergency();
            else
                OnEmergencyReleased(wasActive: _prevEmergency);

            var paused = false;
            if (doorOpen)
                paused = OnDoorOpen(doorName);

            _prevEmergency = emergencyActive;

            return new SafetyResult(emergencyActive, doorOpen, paused, emergencyActive, reason);
        }

        void OnEmergency()
        {
            // ForceEmergencyStop 对已是 EStopped 的状态直接 return、不碰此标志，清零只能在这里做；
            // Evaluate 每 tick 都跑，写在这里才盖得住"按下→松开→再按下"的第二次及以后。
            _machine.EmergencyReleased = false;
            _machine.ForceEmergencyStop();
            if (_motion != null)
                _motion.EmergencyStop();
            SafeOutputs.TurnOffAll(_io);

            if (!_prevEmergency)
                Write(LogLevel.Error, "急停断开");
        }

        void OnEmergencyReleased(bool wasActive)
        {
            // 恢复只允许解锁 EStopped → Idle，不代操作员回到运行态。
            if (!wasActive)
                return;

            _machine.EmergencyReleased = true;
            // 按下时刻已记 Error，解除时刻不记则时间线在排故时是断的。
            Write(LogLevel.Info, "急停解除");
        }

        bool OnDoorOpen(string doorName)
        {
            string ignore;

            // 回原被门打断就退回未回原：回原没有可续跑的中间态，转换表里也没有 Homing → Paused，
            // 因为"恢复"只能是重头 HomeReset，不是从半路接着走。遗留同样的语义是开门置 AutoHome = false。
            if (_machine.Current == MachineState.Homing)
            {
                if (!_machine.TryTransition(MachineState.Idle, out ignore))
                    return false;
                Write(LogLevel.Warn, doorName + "打开，回原中断");
                return true;
            }

            if (_machine.Current != MachineState.Running)
                return false;

            if (!_machine.TryTransition(MachineState.Paused, out ignore))
                return false;

            // B5：安全门暂停不是报警，不进 AlarmCenter，只留一条日志。
            Write(LogLevel.Warn, doorName + "打开，运行暂停");
            return true;
        }

        void Write(LogLevel level, string message)
        {
            _log.Write(new LogEntry
            {
                At = _clock.Now,
                Level = level,
                Station = null,
                Message = message
            });
        }
    }
}
