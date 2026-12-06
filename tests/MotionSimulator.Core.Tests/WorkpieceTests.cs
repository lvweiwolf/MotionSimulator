using System;
using System.Collections.Generic;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Machine;
using MotionSimulator.Core.Scheduling;
using MotionSimulator.Core.Stations;
using MotionSimulator.Core.Workpieces;
using MotionSimulator.Simulation;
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
    public void Judge_False_AfterPass_StillRecordsReason()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(true, null);                        // 第一站通过
        wp.Judge(false, "第二站 LCD 不亮");           // 后站才发现问题
        Assert.Equal(WorkpieceState.Ng, wp.State);
        Assert.Equal("第二站 LCD 不亮", wp.NgReason);  // 早先没写过原因，这里必须写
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
    public void Scrap_RecordsReason()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Scrap("外观不良");
        Assert.Equal("外观不良", wp.ScrapReason);
    }

    [Fact]
    public void Ctor_RejectsNullOrEmptyId()
    {
        Assert.Throws<ArgumentException>(() => new Workpiece(null, 0));
        Assert.Throws<ArgumentException>(() => new Workpiece("", 0));
    }

    [Fact]
    public void Tests_IsReadOnly()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.RecordTest("S", "I", true, null, 0);
        Assert.False(wp.Tests is List<TestRecord>);     // 不得暴露底层 List，否则只读契约可被 as 绕过
    }

    [Fact]
    public void Scrap_OverridesAnyState()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.Judge(true, null);
        wp.Scrap("外观不良");
        Assert.Equal(WorkpieceState.Scrapped, wp.State);

        // 作废是终态：之后再判通过或失败都不改变状态，也不写入 NgReason
        wp.Judge(false, "作废后又报失败");
        Assert.Equal(WorkpieceState.Scrapped, wp.State);
        Assert.Null(wp.NgReason);
        wp.Judge(true, null);
        Assert.Equal(WorkpieceState.Scrapped, wp.State);

        // 从 Ng 报废同样成立
        var wp2 = new Workpiece("WP-2", 0);
        wp2.Judge(false, "LCD 不亮");
        wp2.Scrap("报废");
        Assert.Equal(WorkpieceState.Scrapped, wp2.State);
    }

    [Fact]
    public void RecordTest_AppendsWithoutChangingState()
    {
        var wp = new Workpiece("WP-1", 0);
        wp.RecordTest("LCD测试1", "LCD测试", true, "OK", 42);
        wp.RecordTest("LCD测试1", "亮点", false, "有亮点", 43);
        Assert.Equal(2, wp.Tests.Count);
        Assert.Equal(WorkpieceState.Pending, wp.State);
        Assert.Equal("LCD测试1", wp.Tests[0].Station);
        Assert.Equal("LCD测试", wp.Tests[0].Item);
        Assert.True(wp.Tests[0].Pass);
        Assert.Equal("OK", wp.Tests[0].Detail);
        Assert.Equal(42, wp.Tests[0].AtTick);
        Assert.False(wp.Tests[1].Pass);
        Assert.Equal(43, wp.Tests[1].AtTick);          // 追加顺序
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
