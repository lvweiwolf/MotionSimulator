using System;
using MotionSimulator.Simulation;
using Xunit;

public class VisionDeviceTests
{
    [Fact]
    public void Vision_CompletesAfterScriptedDuration()
    {
        var c = new VirtualClock();
        var v = new ScriptedVision(c);
        v.Enqueue("条码", TimeSpan.FromMilliseconds(100), true, "SN123");
        var job = v.Start("条码", "default");
        Assert.False(job.IsCompleted);
        c.Advance(TimeSpan.FromMilliseconds(100)); v.Poll();
        Assert.True(job.IsCompleted);
        Assert.True(job.Success);
        Assert.Equal("SN123", job.Result);
    }

    [Fact]
    public void Vision_Failure_ExposesReason()
    {
        var c = new VirtualClock();
        var v = new ScriptedVision(c);
        v.Enqueue("条码", TimeSpan.FromMilliseconds(50), false, "no code");
        var job = v.Start("条码", "default");
        c.Advance(TimeSpan.FromMilliseconds(50)); v.Poll();
        Assert.True(job.IsCompleted);
        Assert.False(job.Success);
        Assert.True(job.TryGetFailure(out var reason));
        Assert.Equal("no code", reason);
        Assert.Null(job.Result);
    }

    [Fact]
    public void Device_Timeout_IsReported()
    {
        var c = new VirtualClock();
        var d = new ScriptedDeviceChannel(c);
        d.Enqueue("dust,1,SN", TimeSpan.FromMilliseconds(5000), true, "OK");
        var job = d.Start("dust,1,SN", 1000);
        c.Advance(TimeSpan.FromMilliseconds(1000)); d.Poll();
        Assert.True(job.IsCompleted);
        Assert.True(job.TimedOut);
        Assert.False(job.Success);
        Assert.Equal("", job.Payload);
    }

    [Fact]
    public void Device_Success_ReturnsPayload()
    {
        var c = new VirtualClock();
        var d = new ScriptedDeviceChannel(c);
        d.Enqueue("cmd", TimeSpan.FromMilliseconds(200), true, "RESULT");
        var job = d.Start("cmd", 5000);
        c.Advance(TimeSpan.FromMilliseconds(200)); d.Poll();
        Assert.True(job.IsCompleted);
        Assert.True(job.Success);
        Assert.Equal("RESULT", job.Payload);
    }

    [Fact]
    public void UnscriptedCall_FailsFast_RatherThanHanging()
    {
        // 不推进时钟、不调 Poll：未脚本化必须在 Start 返回时已完成，
        // 否则"漏写脚本"会在仿真里表现为一次正常（但缓慢）的失败，掩盖问题
        var v = new ScriptedVision(new VirtualClock());
        var job = v.Start("未脚本化", "default");
        Assert.True(job.IsCompleted);
        Assert.False(job.Success);
        Assert.True(job.TryGetFailure(out var reason));
        Assert.StartsWith("未脚本化: ", reason);
    }

    [Fact]
    public void UnscriptedDeviceCall_FailsFast()
    {
        var d = new ScriptedDeviceChannel(new VirtualClock());
        var job = d.Start("未脚本化", 1000);
        Assert.True(job.IsCompleted);
        Assert.False(job.Success);
        Assert.False(job.TimedOut);
        Assert.True(job.TryGetFailure(out var reason));
        Assert.StartsWith("未脚本化: ", reason);
    }
}
