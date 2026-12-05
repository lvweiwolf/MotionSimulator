using System;
using System.Linq;
using MotionSimulator.Core.Stations;
using Xunit;

public class RegistryTests
{
    [Fact]
    public void Has14Stations() => Assert.Equal(14, StationRegistry.All.Count);

    [Fact]
    public void TotalInstances_Is26() => Assert.Equal(26, StationRegistry.TotalInstances);

    [Fact]
    public void TwoStations_AreSingleLane()
    {
        Assert.Equal(2, StationRegistry.All.Count(d => d.Lanes == 1));
        Assert.Equal(12, StationRegistry.All.Count(d => d.Lanes == 2));
    }

    [Fact]
    public void DeclarationOrder_IsFixed()
    {
        // 全序列比较，不能只钉首尾三项：中间任意两项对调时，总数、流道数、单双流道分布全都不变，
        // 只有整机节拍变了 —— 而节拍变了不会报警，只会让某个上游工站等下游等得更久。
        var ids = StationRegistry.All.Select(d => d.Id).ToArray();
        Assert.Equal(new[]
        {
            StationId.Pick, StationId.NgBelt, StationId.InBelt, StationId.CodeBelt,
            StationId.LcdBelt1, StationId.LcdBelt2, StationId.BlackBelt, StationId.BlackBuf,
            StationId.CamBelt, StationId.CamBuf, StationId.LightBelt, StationId.LightBuf,
            StationId.OutBelt, StationId.AdbInit
        }, ids);
    }

    [Fact]
    public void ModuleName_SingleLane_IsPlain()
        => Assert.Equal("取料移栽", StationRegistry.ModuleName(StationId.Pick, 0));

    [Fact]
    public void ModuleName_DualLane_HasLanePrefix()
    {
        Assert.Equal("1轨道LCD测试皮带1", StationRegistry.ModuleName(StationId.LcdBelt1, 0));
        Assert.Equal("2轨道LCD测试皮带1", StationRegistry.ModuleName(StationId.LcdBelt1, 1));
    }

    [Fact]
    public void DisplayNames_MatchLegacy()
    {
        // 中文名来自遗留各工站的 [Description]，是现场图纸、电柜标签、操作员培训材料上的同一个词。
        // 逐个钉死，不靠"改的时候记得同步"。
        var names = StationRegistry.All.ToDictionary(d => d.Id, d => d.DisplayName);
        Assert.Equal("取料移栽", names[StationId.Pick]);
        Assert.Equal("NG皮带", names[StationId.NgBelt]);
        Assert.Equal("进料皮带", names[StationId.InBelt]);
        Assert.Equal("扫码皮带", names[StationId.CodeBelt]);
        Assert.Equal("LCD测试皮带1", names[StationId.LcdBelt1]);
        Assert.Equal("LCD测试皮带2", names[StationId.LcdBelt2]);
        Assert.Equal("黑卡测试皮带", names[StationId.BlackBelt]);
        Assert.Equal("黑卡测试皮带缓存", names[StationId.BlackBuf]);
        Assert.Equal("Cam测试皮带", names[StationId.CamBelt]);
        Assert.Equal("Cam测试皮带缓存", names[StationId.CamBuf]);
        Assert.Equal("白卡测试皮带", names[StationId.LightBelt]);
        Assert.Equal("白卡测试皮带缓存", names[StationId.LightBuf]);
        Assert.Equal("出料皮带", names[StationId.OutBelt]);
        Assert.Equal("ADB初始化", names[StationId.AdbInit]);
    }

    [Fact]
    public void All_CoversEveryStationId()
    {
        // 注册表是执行顺序的唯一权威。往后加一个工站却忘了登记，它就会静默不跑——
        // 没有任何报警、没有任何日志，只是那条流道永远不动。
        Assert.Equal(Enum.GetValues(typeof(StationId)).Length, StationRegistry.All.Count);
    }
}
