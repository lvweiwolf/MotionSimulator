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
