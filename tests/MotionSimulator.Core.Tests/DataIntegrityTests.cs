// 点表与注册表的基线一致性测试：两者都是"数据即契约"，改数据必须让测试变红。
// 枚举抽取靠黄金文件（独立于生成脚本），工站注册表靠全序列声明顺序断言。

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Alarms;
using Xunit;
using MotionSimulator.Core.Stations;

public class EnumExtractionTests
{
    static int Count<T>() => Enum.GetValues(typeof(T)).Length;

    // 黄金文件是独立于抽取脚本的基线（逐项与遗留工程源码核对过）：
    // 只有它能在"项数不变但中途错位一项"时让测试变红。
    // 只允许从遗留工程源码手工推导得到；禁止用脚本输出重新生成，
    // 否则脚本与基线一起改错时防线会整体失效。
    static string[] GoldenNames(string fileName)
    {
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Golden", fileName);
        Assert.True(File.Exists(path), "缺少黄金文件: " + path);
        List<string> names = new List<string>();
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.Length == 0) { continue; }
            names.Add(line);
        }
        return names.ToArray();
    }

    [Fact] public void Input_Has180Points() => Assert.Equal(180, Count<INPUT>());
    [Fact] public void Output_Has108Points() => Assert.Equal(108, Count<OUTPUT>());
    [Fact] public void Axis_Has1Point() => Assert.Equal(1, Count<AXIS>());
    [Fact] public void ErrCode_Has15Items() => Assert.Equal(15, Count<ErrCode>());
    [Fact] public void Smname_Has2Items() => Assert.Equal(2, Count<smname>());
    [Fact] public void TcpName_Has4Items() => Assert.Equal(4, Count<TCPName>());

    [Fact]
    public void Input_KeepsChineseNames_AndDescription()
    {
        Assert.True(Enum.IsDefined(typeof(INPUT), "急停"));
        Assert.True(Enum.IsDefined(typeof(INPUT), "启动"));
        var f = typeof(INPUT).GetField("急停");
        var d = f.GetCustomAttribute<DescriptionAttribute>();
        Assert.Equal("急停", d.Description);
    }

    [Fact]
    public void Output_KeepsChineseNames_AndDescription()
    {
        Assert.True(Enum.IsDefined(typeof(OUTPUT), "给下游流道1出料请求"));
        var f = typeof(OUTPUT).GetField("给下游流道1出料请求");
        Assert.Equal("给下游流道1出料请求", f.GetCustomAttribute<DescriptionAttribute>().Description);
    }

    [Fact]
    public void Axis_IsPickY()
    {
        Assert.Equal("PickY", Enum.GetNames(typeof(AXIS)).Single());
    }

    [Fact]
    public void Input_PointOrder_MatchesLegacyTable()
    {
        Assert.Equal(GoldenNames("INPUT.names.txt"), Enum.GetNames(typeof(INPUT)));
    }

    [Fact]
    public void Output_PointOrder_MatchesLegacyTable()
    {
        Assert.Equal(GoldenNames("OUTPUT.names.txt"), Enum.GetNames(typeof(OUTPUT)));
    }

    [Fact]
    public void ErrCode_HasNoInventedDescription()
    {
        foreach (var field in typeof(ErrCode).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            Assert.Empty(field.GetCustomAttributes(typeof(DescriptionAttribute), false));
        }
    }
}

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
