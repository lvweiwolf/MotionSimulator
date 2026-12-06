using System;
using System.Linq;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using Xunit;

public class WorkpieceTrackerTests
{
    static WorkpieceTracker NewTracker()
    {
        return new WorkpieceTracker(new[] { (StationId.LcdBelt1, 2), (StationId.BlackBelt, 2) });
    }

    [Fact]
    public void Create_MakesWorkpieceFindable()
    {
        var t = NewTracker();
        var wp = t.Create("WP-1", 0);
        Assert.Same(wp, t.Find("WP-1"));
        Assert.Empty(t.Active);            // 创建不等于上机
    }

    [Fact]
    public void Create_RejectsDuplicateAndBlankId()
    {
        var t = NewTracker();
        t.Create("WP-1", 0);
        Assert.Throws<ArgumentException>(() => t.Create("WP-1", 5));
        Assert.Throws<ArgumentException>(() => t.Create(null, 0));
        Assert.Throws<ArgumentException>(() => t.Create("", 0));
    }

    [Fact]
    public void TryPlace_OccupiedSlot_ReturnsFalseAndKeepsFirst()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a));
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, b));
        Assert.True(t.TryGet(StationId.LcdBelt1, 0, out var got));
        Assert.Same(a, got);               // 槽位内容未被覆盖
        Assert.Same(b, t.Find("B"));       // B 仍在 _byId，只是没上机
    }

    [Fact]
    public void TryPlace_SameWorkpieceAgain_ReturnsFalse()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a));
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, a));        // 同名槽位
        Assert.False(t.TryPlace(StationId.LcdBelt1, 1, a));        // 换槽位也不行
        Assert.Single(t.Active);
    }

    [Fact]
    public void TryPlace_UnknownStation_Throws()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        Assert.Throws<ArgumentException>(() => t.TryPlace(StationId.CamBelt, 0, a));
    }

    [Fact]
    public void TryPlace_LaneOutOfRange_Throws()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryPlace(StationId.LcdBelt1, 2, a));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryPlace(StationId.LcdBelt1, -1, a));
    }

    [Fact]
    public void TryGet_EmptySlot_ReturnsFalse()
    {
        var t = NewTracker();
        Assert.False(t.TryGet(StationId.LcdBelt1, 0, out var wp));
        Assert.Null(wp);
    }

    [Fact]
    public void TryRemove_ClearsSlotButKeepsFindable()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        Assert.True(t.TryRemove(StationId.LcdBelt1, 0, out var got));
        Assert.Same(a, got);
        Assert.False(t.TryLocate("A", out _, out _));
        Assert.Same(a, t.Find("A"));       // _byId 只增不减
        Assert.Empty(t.Active);
    }

    [Fact]
    public void Active_IsOrderedByStationThenLane()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0); var c = t.Create("C", 0);
        t.TryPlace(StationId.BlackBelt, 1, c);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.TryPlace(StationId.LcdBelt1, 1, b);
        Assert.Equal(new[] { "A", "B", "C" }, t.Active.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void Clear_EmptiesSlotsAndIndex()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.Clear();
        Assert.Empty(t.Active);
        Assert.Null(t.Find("A"));
    }

    [Fact]
    public void TryLocate_Placed_ReturnsStationAndLane()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.BlackBelt, 1, a);
        Assert.True(t.TryLocate("A", out var station, out var lane));
        Assert.Equal(StationId.BlackBelt, station);
        Assert.Equal(1, lane);
    }

    [Fact]
    public void TryGetAndTryRemove_ValidateStationAndLane()
    {
        var t = NewTracker();
        Assert.Throws<ArgumentException>(() => t.TryGet(StationId.CamBelt, 0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryGet(StationId.LcdBelt1, 5, out _));
        Assert.Throws<ArgumentException>(() => t.TryRemove(StationId.CamBelt, 0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.TryRemove(StationId.LcdBelt1, 5, out _));
    }

    [Fact]
    public void TryRemove_EmptySlot_ReturnsFalse()
    {
        var t = NewTracker();
        Assert.False(t.TryRemove(StationId.LcdBelt1, 0, out var got));
        Assert.Null(got);
    }

    [Fact]
    public void Clear_KeepsStationRegistration()
    {
        var t = NewTracker();
        t.Clear();
        Assert.Throws<ArgumentException>(
            () => t.TryPlace(StationId.CamBelt, 0, t.Create("X", 0)));   // 回原不清注册表
        Assert.Throws<ArgumentOutOfRangeException>(
            () => t.TryPlace(StationId.LcdBelt1, 5, t.Create("Y", 0)));
    }

    [Fact]
    public void Clear_DropsReverseIndex()
    {
        var t = NewTracker();
        var a = t.Create("A", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.Clear();
        // Clear 后旧工件作废（_byId 已清），重新 Create 一个同 ID 的新工件必须能上机，
        // 说明 _placement 没有把旧引用扣住。
        var a2 = t.Create("A", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a2));
    }

    [Fact]
    public void Active_OrdersByLaneWithinSameStation()
    {
        var t = NewTracker();
        var low = t.Create("LOW", 0); var high = t.Create("HIGH", 0);
        t.TryPlace(StationId.LcdBelt1, 1, high);      // 先放高流道
        t.TryPlace(StationId.LcdBelt1, 0, low);       // 后放低流道
        Assert.Equal(new[] { "LOW", "HIGH" }, t.Active.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void TryPlace_Failed_DoesNotRecordPlacement()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        Assert.False(t.TryPlace(StationId.LcdBelt1, 0, b));      // 目标被占
        Assert.False(t.TryLocate("B", out _, out _));            // 失败不得留下反向索引
        Assert.Single(t.Active);
    }

    [Fact]
    public void TryPlace_AlreadyPlacedToOccupiedSlot_KeepsOriginalPlacement()
    {
        var t = NewTracker();
        var a = t.Create("A", 0); var b = t.Create("B", 0);
        t.TryPlace(StationId.LcdBelt1, 0, a);
        t.TryPlace(StationId.BlackBelt, 0, b);
        Assert.False(t.TryPlace(StationId.BlackBelt, 0, a));     // a 想挪过去，目标被占
        Assert.True(t.TryGet(StationId.LcdBelt1, 0, out var still));
        Assert.Same(a, still);                                   // 原槽位不变
        Assert.True(t.TryLocate("A", out var st, out var ln));
        Assert.Equal(StationId.LcdBelt1, st);                    // 反向索引仍指原处
        Assert.Equal(0, ln);
    }

    [Fact]
    public void TryPlace_ForeignWorkpiece_Throws()
    {
        // 外部实例是编程错误（绕过了 tracker 的 ID 唯一性），在放置点直接拒绝，而不是静默返回 false。
        var t = NewTracker();
        var foreign = new Workpiece("X", 0);                     // 不是本 tracker 造的
        Assert.Throws<ArgumentException>(() => t.TryPlace(StationId.LcdBelt1, 0, foreign));
        Assert.Empty(t.Active);

        // 同一个 ID 也不能用另一个实例顶替，否则 ID 唯一性会被绕过
        var real = t.Create("Y", 0);
        Assert.True(t.TryPlace(StationId.LcdBelt1, 0, real));
        t.TryRemove(StationId.LcdBelt1, 0, out _);
        Assert.Throws<ArgumentException>(() => t.TryPlace(StationId.LcdBelt1, 0, new Workpiece("Y", 0)));
    }

    [Fact]
    public void TryPlace_NullWorkpiece_Throws()
    {
        var t = NewTracker();
        Assert.Throws<ArgumentNullException>(() => t.TryPlace(StationId.LcdBelt1, 0, null));
    }

    [Fact]
    public void RegisterStation_RejectsDuplicateAndNonPositiveLaneCount()
    {
        var t = NewTracker();
        Assert.Throws<ArgumentException>(() => t.RegisterStation(StationId.LcdBelt1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.RegisterStation(StationId.Pick, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.RegisterStation(StationId.Pick, -1));
    }
}
