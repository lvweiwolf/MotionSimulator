using System;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using MotionSimulator.Simulation;
using Xunit;

public class StationWorkpieceTests
{
    static (StationContext ctx, WorkpieceTracker t, VirtualClock c) New(StationId id)
    {
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var t = new WorkpieceTracker(new[] { (StationId.LcdBelt1, 2), (StationId.LcdBelt2, 2) });
        var ctx = new StationContext(id, 0, c.Now, 20, bus, null, null, null,
            new AlarmCenter(), null, t);
        return (ctx, t, c);
    }

    [Fact]
    public void Workpiece_ReturnsNull_OnEmptySlot()
    {
        var (ctx, _, _) = New(StationId.LcdBelt1);
        Assert.Null(ctx.Workpiece(0));
    }

    [Fact]
    public void CreateWorkpiece_RecordsCurrentTick()
    {
        var (ctx, t, _) = New(StationId.LcdBelt1);
        var wp = ctx.CreateWorkpiece("WP-1");
        Assert.Equal("WP-1", wp.Id);
        Assert.Equal(0, wp.CreatedTick);
        Assert.Same(wp, t.Find("WP-1"));
    }

    [Fact]
    public void TryPlace_ThenWorkpiece_ReadsItBack()
    {
        var (ctx, _, _) = New(StationId.LcdBelt1);
        var wp = ctx.CreateWorkpiece("WP-1");
        Assert.True(ctx.TryPlace(1, wp));
        Assert.Same(wp, ctx.Workpiece(1));
        Assert.Null(ctx.Workpiece(0));
    }

    [Fact]
    public void TryTransfer_MovesSameInstanceToDownstream()
    {
        var (ctx, t, _) = New(StationId.LcdBelt1);
        var wp = ctx.CreateWorkpiece("WP-1");
        ctx.TryPlace(0, wp);
        Assert.True(ctx.TryTransfer(0, StationId.LcdBelt2, 1));
        Assert.Null(ctx.Workpiece(0));
        Assert.True(t.TryGet(StationId.LcdBelt2, 1, out var down));
        Assert.Same(wp, down);                       // B11：同一引用
    }

    [Fact]
    public void TryTransfer_ToSelf_Throws()
    {
        var (ctx, _, _) = New(StationId.LcdBelt1);
        var wp = ctx.CreateWorkpiece("WP-1");
        ctx.TryPlace(0, wp);
        Assert.Throws<ArgumentException>(() => ctx.TryTransfer(0, StationId.LcdBelt1, 1));
    }

    [Fact]
    public void TryTransfer_FromEmptySlot_ReturnsFalse()
    {
        var (ctx, _, _) = New(StationId.LcdBelt1);
        Assert.False(ctx.TryTransfer(0, StationId.LcdBelt2, 0));
    }

    [Fact]
    public void TryTransfer_WhenDownstreamOccupied_ReturnsFalseAndKeepsUpstream()
    {
        var (ctx, t, _) = New(StationId.LcdBelt1);
        var a = ctx.CreateWorkpiece("A");
        var b = t.Create("B", 0);
        t.TryPlace(StationId.LcdBelt2, 0, b);
        ctx.TryPlace(0, a);
        Assert.False(ctx.TryTransfer(0, StationId.LcdBelt2, 0));   // B14
        Assert.Same(a, ctx.Workpiece(0));                          // 上游不动
        Assert.True(t.TryGet(StationId.LcdBelt2, 0, out var still));
        Assert.Same(b, still);                                     // 下游不动
    }

    [Fact]
    public void TryLeave_RemovesFromSlot()
    {
        var (ctx, t, _) = New(StationId.LcdBelt1);
        var wp = ctx.CreateWorkpiece("WP-1");
        ctx.TryPlace(0, wp);
        Assert.True(ctx.TryLeave(0, out var gone));
        Assert.Same(wp, gone);
        Assert.Null(ctx.Workpiece(0));
        Assert.Same(wp, t.Find("WP-1"));
    }

    [Fact]
    public void NoTracker_AnyWorkpieceCall_ThrowsInvalidOperation()
    {
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.LcdBelt1, 0, c.Now, 20,
            new SimulatedIoBus(new WiringMap()), null, null, null, new AlarmCenter(), null);
        Assert.Throws<InvalidOperationException>(() => ctx.Workpiece(0));
        Assert.Throws<InvalidOperationException>(() => ctx.CreateWorkpiece("X"));
        Assert.Throws<InvalidOperationException>(() => ctx.TryPlace(0, null));
        Assert.Throws<InvalidOperationException>(() => ctx.TryLeave(0, out _));
        // 目标是本工站也一样：未接线的 InvalidOperationException 优先于参数校验
        Assert.Throws<InvalidOperationException>(() => ctx.TryTransfer(0, StationId.LcdBelt1, 0));
    }

    [Fact]
    public void TryTransfer_IllegalTarget_ThrowsBeforeTouchingSource()
    {
        var (ctx, _, _) = New(StationId.LcdBelt1);
        var wp = ctx.CreateWorkpiece("WP-1");
        ctx.TryPlace(0, wp);

        // 目标站未注册 / 目标流道越界：必须在动源槽位之前就抛出来，否则工件凭空消失
        Assert.Throws<ArgumentException>(() => ctx.TryTransfer(0, StationId.CamBelt, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ctx.TryTransfer(0, StationId.LcdBelt2, 9));

        Assert.Same(wp, ctx.Workpiece(0));                          // 仍在原位
    }
}
