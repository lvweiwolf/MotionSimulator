using System;
using System.Linq;
using MotionSimulator.Core.Alarms;
using MotionSimulator.Core.Io;
using MotionSimulator.Core.Motion;
using MotionSimulator.Core.Stations;
using Xunit;

public class AlarmTests
{
    [Fact]
    public void LegacyIoCode_MatchesArithmetic()
    {
        Assert.Equal(1000 + 2 * (int)INPUT.急停, LegacyAlarmCodes.Io(INPUT.急停, true));
        Assert.Equal(1000 + 2 * (int)INPUT.急停 + 1, LegacyAlarmCodes.Io(INPUT.急停, false));
    }

    [Fact]
    public void LegacyScanBusinessCommCodes_MatchArithmetic()
    {
        Assert.Equal(2000 + (int)smname.Code1, LegacyAlarmCodes.Scan(smname.Code1));
        Assert.Equal(3000 + (int)ErrCode.系统错误, LegacyAlarmCodes.Business(ErrCode.系统错误));
        Assert.Equal(5000 + (int)TCPName.TCP1, LegacyAlarmCodes.Comm(TCPName.TCP1));
    }

    [Fact]
    public void Catalog_IoCodes_EqualLegacyArithmetic_ForAll180Points()
    {
        foreach (INPUT p in Enum.GetValues(typeof(INPUT)))
        {
            var c = AlarmCatalog.ForInput(p, true);
            Assert.Equal(LegacyAlarmCodes.Io(p, true), c.Value);
            Assert.Equal(AlarmCategory.Io, c.Category);
            var off = AlarmCatalog.ForInput(p, false);
            Assert.Equal(LegacyAlarmCodes.Io(p, false), off.Value);
            Assert.Equal(AlarmCategory.Io, off.Category);
        }
    }

    [Fact]
    public void Catalog_AxisCodes_AreStable_AndKeepLegacyCode()
    {
        var c = AlarmCatalog.AxisPositionFailed;
        Assert.Equal(6004, c.Value);
        Assert.Equal(AlarmCategory.Axis, c.Category);
        Assert.Equal(250, AlarmCatalog.LegacyCodeOf(c, AXIS.PickY));
    }

    [Fact]
    public void Catalog_AxisLegacyCodes_MatchLegacyRules()
    {
        Assert.Equal(100, LegacyAlarmCodes.AxisLegacy(AxisFaultKind.HomeStartFailed, AXIS.PickY));
        Assert.Equal(150, LegacyAlarmCodes.AxisLegacy(AxisFaultKind.HomeTimeout, AXIS.PickY));
        Assert.Equal(200, LegacyAlarmCodes.AxisLegacy(AxisFaultKind.HomeSensorMissing, AXIS.PickY));
        Assert.Equal(250, LegacyAlarmCodes.AxisLegacy(AxisFaultKind.PositionFailed, AXIS.PickY));
        Assert.Equal(300, LegacyAlarmCodes.AxisLegacy(AxisFaultKind.LimitHit, AXIS.PickY));
        Assert.Equal(10000, LegacyAlarmCodes.AxisLegacy(AxisFaultKind.DriveAlarm, AXIS.PickY));
    }

    [Fact]
    public void AlarmCenter_RecordsOnce_AndSetsHasActive()
    {
        var center = new AlarmCenter();
        Assert.False(center.HasActive);
        center.Raise(NewRecord());
        Assert.True(center.HasActive);
        Assert.Single(center.Records);
    }

    [Fact]
    public void AlarmRecord_CarriesStationStepAndSnapshot()
    {
        var center = new AlarmCenter();
        var r = NewRecord();
        center.Raise(r);
        var got = center.Records.Single();
        Assert.Equal(StationId.NgBelt, got.Station);
        Assert.Equal(2, got.Lane);
        Assert.Equal(140, got.Step);
        Assert.Equal(new[] { 1.5 }, got.AxisPositions);
        Assert.True(got.InputSnapshot[(int)INPUT.急停]);
    }

    [Fact]
    public void Clear_RemovesActive()
    {
        var center = new AlarmCenter();
        center.Raise(NewRecord());
        center.Clear();
        Assert.False(center.HasActive);
        Assert.Empty(center.Records);
    }

    static AlarmRecord NewRecord()
    {
        var snap = new bool[Enum.GetValues(typeof(INPUT)).Length];
        snap[(int)INPUT.急停] = true;
        return new AlarmRecord
        {
            Code = AlarmCatalog.AxisPositionFailed,
            Message = "定位失败",
            Station = StationId.NgBelt,
            Lane = 2,
            Step = 140,
            At = TimeSpan.FromSeconds(1),
            AxisPositions = new[] { 1.5 },
            InputSnapshot = snap,
            LegacyCode = 250
        };
    }
}
