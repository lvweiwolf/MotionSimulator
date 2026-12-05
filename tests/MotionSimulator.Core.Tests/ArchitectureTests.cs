using System;
using System.Linq;
using System.Reflection;
using Xunit;

public class ArchitectureTests
{
    static readonly string[] Forbidden = {
        "System.Windows.Forms", "System.Drawing",
        "yu.Infrastructure", "Cognex.VisionPro", "Cognex.VisionPro.Core"
    };

    [Fact]
    public void Core_DoesNotReference_UiOrVendorAssemblies()
    {
        var core = Assembly.Load("MotionSimulator.Core");
        var refs = core.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        foreach (var f in Forbidden)
            Assert.DoesNotContain(refs, r => r.Equals(f, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Core_DoesNotReference_Simulation()
    {
        var core = Assembly.Load("MotionSimulator.Core");
        Assert.DoesNotContain(core.GetReferencedAssemblies(),
            a => a.Name == "MotionSimulator.Simulation");
    }

    [Fact]
    public void Core_ReferencesOnly_BaseClassLibrary()
    {
        // 负面清单挡不住新增任意第三方包；正面白名单让"顺手引一个库"必须先改这张表。
        var allowed = new[] { "mscorlib", "System", "System.Core", "netstandard", "System.Runtime" };
        var refs = Assembly.Load("MotionSimulator.Core").GetReferencedAssemblies().Select(a => a.Name).ToArray();
        foreach (var r in refs)
            Assert.Contains(r, allowed);
    }
}
