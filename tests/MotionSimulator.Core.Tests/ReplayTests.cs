using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Simulation;
using Xunit;

public class ReplayTests
{
    static TickRecorder Sample()
    {
        var r = new TickRecorder();
        r.Capture(0, TimeSpan.Zero, "Running", new[] { 10, 20 }, new[] { true, false }, new[] { false, true }, new string[0]);
        r.Capture(1, TimeSpan.FromMilliseconds(20), "Running", new[] { 10, 30 }, new[] { true, false }, new[] { false, true }, new string[0]);
        return r;
    }

    [Fact]
    public void CapturesAllTicks()
        => Assert.Equal(2, Sample().Records.Count);

    [Fact]
    public void JsonRoundTrip_PreservesEverything()
    {
        var a = Sample();
        var b = TickRecorder.FromJsonLines(a.ToJsonLines());
        Assert.True(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    // 只换第 0 条记录的一个字段，第 1 条保持原样：必须凑够与 Sample 相同的记录条数，
    // 否则 Matches 在长度检查就返回 false，字段比较根本没跑，测试会变成恒真。
    static TickRecorder DiffersAtTick0(long tick = 0, string state = "Running", int[] steps = null,
        bool[] inputs = null, bool[] outputs = null, string[] alarms = null)
    {
        var r = new TickRecorder();
        r.Capture(tick, TimeSpan.Zero, state,
            steps ?? new[] { 10, 20 },
            inputs ?? new[] { true, false },
            outputs ?? new[] { false, true },
            alarms ?? new string[0]);
        r.Capture(1, TimeSpan.FromMilliseconds(20), "Running", new[] { 10, 30 }, new[] { true, false }, new[] { false, true }, new string[0]);
        return r;
    }

    [Fact]
    public void Matches_IdenticalSamples_Match()
    {
        // 少了这条，"永远返回 false"的 Matches 也能通过下面全部差异测试。
        var a = new ReplayPlayer(Sample().Records);
        var b = new ReplayPlayer(DiffersAtTick0().Records);
        Assert.True(a.Matches(b));
    }

    [Fact]
    public void Matches_DetectsTickDifference()
    {
        // 其余字段全同、只有 Tick 差一拍：这正是"两次运行步骤完全一样但节拍错位"的形态。
        var a = new ReplayPlayer(Sample().Records);
        Assert.False(a.Matches(new ReplayPlayer(DiffersAtTick0(tick: 5).Records)));
    }

    [Fact]
    public void Matches_DetectsStateDifference()
    {
        var a = new ReplayPlayer(Sample().Records);
        Assert.False(a.Matches(new ReplayPlayer(DiffersAtTick0(state: "Paused").Records)));
    }

    [Fact]
    public void Matches_DetectsStepDifference()
    {
        var a = new ReplayPlayer(Sample().Records);
        Assert.False(a.Matches(new ReplayPlayer(DiffersAtTick0(steps: new[] { 10, 99 }).Records)));
    }

    [Fact]
    public void Matches_DetectsInputDifference()
    {
        var a = new ReplayPlayer(Sample().Records);
        Assert.False(a.Matches(new ReplayPlayer(DiffersAtTick0(inputs: new[] { false, false }).Records)));
    }

    [Fact]
    public void Matches_DetectsOutputDifference()
    {
        var a = new ReplayPlayer(Sample().Records);
        Assert.False(a.Matches(new ReplayPlayer(DiffersAtTick0(outputs: new[] { true, true }).Records)));
    }

    [Fact]
    public void Matches_DetectsAlarmDifference()
    {
        var a = new ReplayPlayer(Sample().Records);
        Assert.False(a.Matches(new ReplayPlayer(DiffersAtTick0(alarms: new[] { "3004" }).Records)));
    }

    [Fact]
    public void JsonRoundTrip_PreservesNow()
    {
        // Matches 不比 Now（它由 tick 决定），所以 Now 的序列化只能靠这条锁
        var a = Sample();
        var b = TickRecorder.FromJsonLines(a.ToJsonLines());
        Assert.Equal(TimeSpan.FromMilliseconds(20), b.Records[1].Now);
    }

    [Fact]
    public void JsonLine_IsSingleLinePerTick()
    {
        var lines = Sample().ToJsonLines().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("{\"tick\":0,", lines[0]);
    }

    [Fact]
    public void JsonLine_UsesBareLineFeed()
    {
        // 用 AppendLine 会在 Windows 上产出 \r\n，同一份录制在两台机器上 diff 不同
        Assert.DoesNotContain('\r', Sample().ToJsonLines());
    }

    // 以下补充用例：上面 9 条锁不住 Now 的格式、嵌在行中间的 "\n" 与事后篡改数组，
    // 而这三项恰好是手写 JSON 最容易静默出错的地方。

    [Fact]
    public void JsonRoundTrip_PreservesNow_BeyondOneDay()
    {
        // hh 分量只有 0~23，25 小时会被回绕成 1 小时，两条 Now 不同的记录给出同一个 now
        var r = new TickRecorder();
        r.Capture(3, TimeSpan.FromHours(25) + TimeSpan.FromMilliseconds(7), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0]);
        var b = TickRecorder.FromJsonLines(r.ToJsonLines());
        Assert.Equal(TimeSpan.FromHours(25) + TimeSpan.FromMilliseconds(7), b.Records[0].Now);
        Assert.Contains("\"now\":90000007,", r.ToJsonLines());
    }

    [Fact]
    public void EmbeddedLineFeed_DoesNotSplitTheRecord()
    {
        // 只有行首的 '{' 才算新记录：字符串里的 '\n' 若被当成行分隔，一条记录会被劈成两半
        var r = new TickRecorder();
        r.Capture(0, TimeSpan.Zero, "Run\nning", new[] { 1 }, new[] { true }, new[] { false }, new string[0]);
        var b = TickRecorder.FromJsonLines(r.ToJsonLines());
        Assert.Single(b.Records);
        Assert.Equal("Run\nning", b.Records[0].State);
    }

    [Fact]
    public void Records_AreImmutableSnapshots()
    {
        // 调用方复用同一个缓冲区最终必然踩坑，必须拷贝入账；对外也不能给出可改写的数组
        var steps = new[] { 1 };
        var inputs = new[] { true };
        var outputs = new[] { false };
        var alarms = new[] { "3001" };
        var workpieces = new[] { "WP-1" };
        var r = new TickRecorder();
        r.Capture(0, TimeSpan.Zero, "Running", steps, inputs, outputs, alarms, workpieces);
        steps[0] = 9;
        inputs[0] = false;
        outputs[0] = true;
        alarms[0] = "9999";
        workpieces[0] = "WP-9";

        var rec = r.Records[0];
        Assert.Equal(1, rec.Steps[0]);
        Assert.True(rec.Inputs[0]);
        Assert.False(rec.Outputs[0]);
        Assert.Equal("3001", rec.Alarms[0]);
        Assert.Equal("WP-1", rec.Workpieces[0]);

        // 记录器每次返回同一个 TickRecord，改它等于改录制本身，这是对外可写的既定边界，此处只锁调用方入参不被卷进去。
        rec.Steps[0] = 7;
        Assert.Equal(7, r.Records[0].Steps[0]);
    }

    sealed class ProbeStation : IStation
    {
        public StationId Id { get; }
        public int LaneCount => 1;
        public string DisplayName => Id.ToString();
        public LaneState[] Lanes { get; } = new[] { new LaneState() };
        public bool IsHomeDone => true;
        public ProbeStation(StationId id) { Id = id; }
        public void Init(StationContext ctx) { }
        public void HomeReset(StationContext ctx) { }
        public void Tick(StationContext ctx)
        {
            // 先读旧步骤再改：记录里存的必须是本拍跑完后的步骤
            Lanes[0].Step = ctx.TickCount == 0 ? 1 : 2;
            if (ctx.TickCount == 1)
                ctx.RaiseAlarm(AlarmCatalog.AxisPositionFailed, "定位失败", 0, Lanes[0].Step, AXIS.PickY);
        }
        public void OnFault(StationContext ctx) { }
        public void OnResume(StationContext ctx) { }
    }

    [Fact]
    public void Recorder_FromScheduler_RecordsEveryTickAndReplaysCleanly()
    {
        var c = new VirtualClock();
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        var alarms = new AlarmCenter();
        var stations = new IStation[] { new ProbeStation(StationId.Pick), new ProbeStation(StationId.NgBelt) };
        var m = new MachinePhaseMachine();
        Assert.True(m.TryTransition(MachineState.Homing, out _));
        var sch = new TickScheduler(stations, io, new SimulatedMotionSystem(c), new ScriptedVision(c),
            new ScriptedDeviceChannel(c), c, m, alarms, 20);

        var rec = new TickRecorder();
        for (int i = 0; i < 3; i++)
            rec.Capture(sch, io, alarms, alarms.Records.Count);

        Assert.Equal(3, rec.Records.Count);
        Assert.Equal(new[] { 1, 1 }, rec.Records[0].Steps);
        // 工站甲在第二拍报警：调度器当场停跑并 FaultAll，后面的工站乙这一拍没跑，步骤停留在上一拍的 1
        Assert.Equal(new[] { 2, 1 }, rec.Records[1].Steps);
        Assert.Equal(AlarmCatalog.LegacyCodeOf(AlarmCatalog.AxisPositionFailed, AXIS.PickY).ToString(),
            Assert.Single(rec.Records[1].Alarms));
        // 第三拍报警未清，整机已停站，OnFault 不再报警
        Assert.Empty(rec.Records[2].Alarms);
        Assert.Equal(MachineState.Faulted.ToString(), rec.Records[2].State);
        Assert.True(rec.Records[1].Inputs[(int)INPUT.急停]);
        Assert.Equal(TimeSpan.FromMilliseconds(40), rec.Records[2].Now);

        var round = TickRecorder.FromJsonLines(rec.ToJsonLines());
        Assert.True(new ReplayPlayer(rec.Records).Matches(new ReplayPlayer(round.Records)));
        Assert.Equal(rec.Records[1].Alarms[0], round.Records[1].Alarms[0]);
    }

    [Fact]
    public void TickRecord_SerializesWorkpieces_BetweenStepsAndInputs()
    {
        var r = new TickRecorder();
        r.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "", "WP-1" });
        var line = r.ToJsonLines();
        int atSteps = line.IndexOf("\"steps\"", StringComparison.Ordinal);
        int atWp = line.IndexOf("\"wp\"", StringComparison.Ordinal);
        int atInputs = line.IndexOf("\"inputs\"", StringComparison.Ordinal);
        Assert.True(atSteps >= 0 && atSteps < atWp && atWp < atInputs);
        Assert.Contains("[\"\",\"WP-1\"]", line);
    }

    [Fact]
    public void FromJsonLines_ToleratesMissingWpField()
    {
        var line = "{\"tick\":1,\"now\":20,\"state\":\"Running\",\"steps\":[1],\"inputs\":[true],\"outputs\":[false],\"alarms\":[]}\n";
        var rec = TickRecorder.FromJsonLines(line);
        Assert.Single(rec.Records);
        // 与 steps 等长补齐空槽，而不是空数组——否则旧录制与同场景新录制必然判不匹配。
        Assert.Single(rec.Records[0].Workpieces);
        Assert.Equal("", rec.Records[0].Workpieces[0]);
    }

    [Fact]
    public void Replay_OldRecordingWithoutWp_MatchesNewRecording()
    {
        var oldLine = "{\"tick\":1,\"now\":20,\"state\":\"Running\",\"steps\":[1],\"inputs\":[true],\"outputs\":[false],\"alarms\":[]}\n";
        var oldRec = TickRecorder.FromJsonLines(oldLine);
        var fresh = new TickRecorder();
        fresh.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "" });
        Assert.True(new ReplayPlayer(oldRec.Records).Matches(new ReplayPlayer(fresh.Records)));
    }

    [Fact]
    public void JsonRoundTrip_PreservesControlCharInWorkpieceId()
    {
        var r = new TickRecorder();
        r.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "A\u0001B" });
        var line = r.ToJsonLines();
        Assert.DoesNotContain("\u0001", line);      // 控制字符不得原样写进 JSON
        Assert.Contains("\\u0001", line);
        var round = TickRecorder.FromJsonLines(line);
        Assert.Equal("A\u0001B", round.Records[0].Workpieces[0]);
    }

    [Fact]
    public void Replay_WorkpiecesDiffer_Mismatches()
    {
        var a = new TickRecorder();
        a.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-1" });
        var b = new TickRecorder();
        b.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-2" });
        Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void Replay_WpLengthDiffers_MismatchesWithoutThrowing()
    {
        var a = new TickRecorder();
        a.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-1", "" });
        var b = new TickRecorder();
        b.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-1" });
        Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void FromJsonLines_RoundTripsWorkpieces()
    {
        // 只锁「写出去」不锁「读回来」时，ParseLine 把 wp 值丢掉也能全绿。
        var a = new TickRecorder();
        a.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "", "WP-1" });
        var b = TickRecorder.FromJsonLines(a.ToJsonLines());
        Assert.Equal(new[] { "", "WP-1" }, b.Records[0].Workpieces);
        Assert.True(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void JsonRoundTrip_PreservesSpecialCharsInWorkpieceId()
    {
        // 工件 ID 是任意现场字符串：引号、方括号、反斜杠、换行都得原样往返。
        // 以反斜杠结尾的 ID（C# 字面量 "A\\"）写出后，收尾引号前有偶数个（非零）反斜杠，
        // 只有「偶数即收尾」才判得对；若收窄成「零个反斜杠才算收尾」，这条会抛「字符串缺少收尾引号」。
        var ids = new[] { "A\"B]C\\D\nE", "A\\", "A\"" };
        var r = new TickRecorder();
        for (int i = 0; i < ids.Length; i++)
            r.Capture(i, TimeSpan.FromMilliseconds(20 * i), "Running",
                new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { ids[i] });

        var b = TickRecorder.FromJsonLines(r.ToJsonLines());
        Assert.Equal(ids.Length, b.Records.Count);
        for (int i = 0; i < ids.Length; i++)
            Assert.Equal(ids[i], b.Records[i].Workpieces[0]);
    }

    [Fact]
    public void JsonRoundTrip_PreservesBraceInWorkpieceId()
    {
        // '}' 是记录边界字符：旧扫描不认字符串，会把含有 '}' 的 ID 当成记录结束而截断。
        // '{' 本来就被行首判据挡着（记录内 start >= 0），这里锁的是实际可达的 '}'。
        var id = "A}B";
        var r = new TickRecorder();
        r.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
            new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { id });
        var b = TickRecorder.FromJsonLines(r.ToJsonLines());
        Assert.Equal(id, b.Records[0].Workpieces[0]);
    }
    // 展平顺序：按工站添加顺序，而不是 StationId 枚举序（spec §5.5）。
    [Fact]
    public void Recorder_FlattensInStationAdditionOrder_NotEnumOrder()
    {
        var r = new ScenarioRunner(20);
        r.AddStation(new FlattenStation(StationId.LcdBelt2));    // 枚举序在后，添加序在前
        r.AddStation(new FlattenStation(StationId.LcdBelt1));
        r.Build();

        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("A", 0)));
        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt1, 0, r.Workpieces.Create("B", 0)));
        r.Step();

        var last = r.Recorder.Records[r.Recorder.Records.Count - 1];
        Assert.Equal(new[] { "A", "B" }, last.Workpieces);
        Assert.Equal(new[] { "B", "A" }, r.Workpieces.Active.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void Recorder_FlattensWorkpiecesInStationOrder()
    {
        var r = new ScenarioRunner(20);
        r.AddStation(new FlattenStation(StationId.LcdBelt1));
        r.AddStation(new FlattenStation(StationId.LcdBelt2));
        r.Build();

        Assert.True(r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("A", 0)));
        r.Step();

        var last = r.Recorder.Records[r.Recorder.Records.Count - 1];
        Assert.Equal(2, last.Workpieces.Length);        // 两站 × 各 1 道
        Assert.Equal("", last.Workpieces[0]);           // 上游空
        Assert.Equal("A", last.Workpieces[1]);          // 下游有
    }

    sealed class FlattenStation : StepStationBase
    {
        public FlattenStation(StationId id) : base(id, 1) { }
        protected override void OnHomeReset(StationContext ctx) { SetHomeDone(true); }
        protected override void OnTick(StationContext ctx) { }
    }

}
