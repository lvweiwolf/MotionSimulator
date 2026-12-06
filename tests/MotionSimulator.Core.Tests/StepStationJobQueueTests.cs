using System;
using System.Collections.Generic;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using MotionSimulator.Simulation;
using Xunit;

public class StepStationJobQueueTests
{
    sealed class JobStation : StepStationBase
    {
        public JobStation() : base(StationId.NgBelt, 2) { }
        public List<string> Fired = new List<string>();
        public int SeenInHomeReset = -1;
        public int Queued => QueuedJobCount(0);
        public void Track(int lane, Workpiece wp, Func<bool> done, Action<StationContext, Workpiece> cb)
            => TrackJob(lane, wp, done, cb);
        public int Drain(StationContext ctx, int lane) => DrainCompletedJobs(ctx, lane);
        public void Discard() => DiscardPendingJobs();
        protected override void OnTick(StationContext ctx) { }
        protected override void OnHomeReset(StationContext ctx) { SeenInHomeReset = QueuedJobCount(0); }
    }

    static StationContext NewContext(WorkpieceTracker t)
    {
        var c = new VirtualClock();
        return new StationContext(StationId.NgBelt, 0, c.Now, 20,
            new SimulatedIoBus(new WiringMap()), null, null, null, new AlarmCenter(), null, t);
    }

    static (JobStation s, StationContext ctx, WorkpieceTracker t) NewJobStation()
    {
        var t = new WorkpieceTracker();
        var ctx = NewContext(t);
        var s = new JobStation();
        s.Init(ctx);
        return (s, ctx, t);
    }

    [Fact]
    public void Drain_ReturnsZero_WhileNotCompleted()
    {
        var (s, ctx, t) = NewJobStation();
        var done = false;
        s.Track(0, t.Create("A", 0), () => done, (c, w) => { });
        Assert.Equal(0, s.Drain(ctx, 0));
    }

    [Fact]
    public void Drain_FiresCallbackWithSameWorkpiece()
    {
        var (s, initCtx, t) = NewJobStation();
        var wp = t.Create("A", 0);
        var done = false; var seen = (Workpiece)null; var seenCtx = (StationContext)null;
        s.Track(0, wp, () => done, (c, w) => { seen = w; seenCtx = c; });
        done = true;

        // 真实调度每 tick 都会新建 ctx：这里换一个实例，证明回调拿到的是本次传入的那个，
        // 而不是 Init 时暂存下来的 _current（那样这里会收到过期的 initCtx）。
        var ctx = NewContext(t);
        Assert.NotSame(initCtx, ctx);
        Assert.Equal(1, s.Drain(ctx, 0));
        Assert.Same(wp, seen);
        Assert.Same(ctx, seenCtx);
    }

    [Fact]
    public void Drain_FiresInStartOrder_WhenCompletingOutOfOrder()
    {
        var (s, ctx, t) = NewJobStation();
        var done = new[] { false, false, false };
        s.Track(0, t.Create("A", 0), () => done[0], (c, w) => s.Fired.Add("A"));
        s.Track(0, t.Create("B", 0), () => done[1], (c, w) => s.Fired.Add("B"));
        s.Track(0, t.Create("C", 0), () => done[2], (c, w) => s.Fired.Add("C"));

        done[2] = true;                        // C 先完成（后发先至）
        Assert.Equal(0, s.Drain(ctx, 0));      // A 未完，C 不得越过
        Assert.Empty(s.Fired);

        done[0] = true;
        Assert.Equal(1, s.Drain(ctx, 0));
        Assert.Equal(new[] { "A" }, s.Fired.ToArray());

        done[1] = true;
        Assert.Equal(2, s.Drain(ctx, 0));      // B、C 一起放出，仍按发起序
        Assert.Equal(new[] { "A", "B", "C" }, s.Fired.ToArray());
    }

    [Fact]
    public void Drain_IsLaneScoped()
    {
        var (s, ctx, t) = NewJobStation();
        var done = true;
        s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
        Assert.Equal(0, s.Drain(ctx, 1));
        Assert.Empty(s.Fired);
        Assert.Equal(1, s.Drain(ctx, 0));      // lane 1 的调用不得动 lane 0 的队列
    }

    [Fact]
    public void HomeReset_ClearsQueue_AndNoCallbackFires()
    {
        var (s, ctx, t) = NewJobStation();
        var done = true;                       // 已完成但尚未回收，回原时必须被清掉而不是被放出
        s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
        s.HomeReset(ctx);
        Assert.Empty(s.Fired);                 // 清队列不得触发任何回调
        Assert.Equal(0, s.Drain(ctx, 0));
        Assert.Empty(s.Fired);
    }

    [Fact]
    public void HomeReset_HookSeesPendingJobs()
    {
        // 清空发生在 OnHomeReset 之后：钩子应能看到回原前的在检作业（spec §5.4.1 的统计诉求）。
        var (s, ctx, t) = NewJobStation();
        s.Track(0, t.Create("A", 0), () => false, (c, w) => { });
        s.Track(0, t.Create("B", 0), () => false, (c, w) => { });
        s.HomeReset(ctx);
        Assert.Equal(2, s.SeenInHomeReset);
    }

    [Fact]
    public void DiscardPendingJobs_ClearsWithoutCallback()
    {
        var (s, ctx, t) = NewJobStation();
        var done = true;
        s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
        s.Discard();
        Assert.Equal(0, s.Drain(ctx, 0));
        Assert.Empty(s.Fired);
    }

    [Fact]
    public void OnFault_KeepsQueue()
    {
        var (s, ctx, t) = NewJobStation();
        var done = true;                       // 已完成但尚未回收，报警期间同样不得被提前放出
        s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
        s.OnFault(ctx);
        Assert.Empty(s.Fired);                 // 报警期间不触发回调，队列留待恢复后回收
        Assert.Equal(1, s.Drain(ctx, 0));
        Assert.Equal(new[] { "A" }, s.Fired.ToArray());
    }
}
