using MotionSimulator.Core.Workpieces;
using Xunit;

public class WorkpieceTests
{
    [Fact]
    public void Judge_True_MovesPendingToPass()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(true, null);
        Assert.Equal(WorkpieceState.Pass, wp.State);
    }

    [Fact]
    public void Judge_False_RecordsFirstReasonOnly()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(false, "LCD 不亮");
        wp.Judge(false, "第二项也失败");
        Assert.Equal(WorkpieceState.Ng, wp.State);
        Assert.Equal("LCD 不亮", wp.NgReason);
    }

    [Fact]
    public void Judge_True_DoesNotRevertNgToPass()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(false, "LCD 不亮");
        wp.Judge(true, null);
        Assert.Equal(WorkpieceState.Ng, wp.State);
    }

    [Fact]
    public void Scrap_OverridesAnyState()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(true, null);
        wp.Scrap("外观不良");
        Assert.Equal(WorkpieceState.Scrapped, wp.State);
    }

    [Fact]
    public void RecordTest_AppendsWithoutChangingState()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.RecordTest("LCD测试1", "LCD测试", true, "OK", 42);
        Assert.Single(wp.Tests);
        Assert.Equal(WorkpieceState.Pending, wp.State);
        Assert.Equal("LCD测试", wp.Tests[0].Item);
        Assert.Equal(42, wp.Tests[0].AtTick);
    }

    [Fact]
    public void SetCodeAndProCode_AreReadBack()
    {
        var wp = new Workpiece("WP-1", 7);
        wp.SetCode("SN-123");
        wp.SetProCode("PRO-9");
        Assert.Equal("SN-123", wp.Code);
        Assert.Equal("PRO-9", wp.ProCode);
        Assert.Equal(7, wp.CreatedTick);
    }
}
