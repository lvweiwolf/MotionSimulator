# 运控软件运行机制 实施计划

> **命名变更（2026-12-05）**：本仓库已由 `PCMotionCore` 更名为 `MotionSimulator`，
> 三个工程同步更名为 `MotionSimulator.*`。本文是更名前的历史记录，正文保留原样：
> 文中的 `PCMotion.sln`、`PCMotion.Core`、`PCMotion.Simulation`、`PCMotion.Core.Tests`
> 分别对应现名 `MotionSimulator.sln`、`MotionSimulator.Core`、`MotionSimulator.Simulation`、
> `MotionSimulator.Core.Tests`；单独出现的 `PCMotion` 及 `PCMotion\...` 路径仍指遗留工程。

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在不动遗留 `PCMotion` 工程的前提下，新建三个工程实现一套可独立运行、可仿真验证的运控运行机制（调度器 / 状态机 / 硬件抽象 / 报警 / 记录回放），让后续 15 个工站能逐个迁移且每个都能在无实机条件下被验证。

**Architecture:** 三个新工程加进现有解决方案，与遗留 `PCMotion` 并存。`PCMotion.Core` 只依赖抽象接口，不引用 WinForms / Cognex / `yu.Infrastructure`，不读墙钟；`PCMotion.Simulation` 提供虚拟时钟、内存 IO、接线表、轴运动模型、脚本化视觉与设备通道；`PCMotion.Core.Tests` 引用前两者，用 xUnit 驱动。整机由确定性 tick 调度器驱动，工站按 `StationRegistry` 的声明顺序执行，每个 tick 内输入快照、输出提交。

**Tech Stack:** C# 7.3 / .NET Framework 4.8 / xUnit 2.9.2 / Microsoft.NET.Test.Sdk 17.11.1 / xunit.runner.visualstudio 2.8.2 / PowerShell 5.1（仅用于枚举抽取脚本）

**Spec:** `docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md`

## Global Constraints

- 目标框架一律 **net48**（Cognex VisionPro v59.2 只支持 .NET Framework，无升级选项）。
- `LangVersion` 一律 **7.3**，与遗留工程一致，保证迁移时工站代码可直接拷。
- `Nullable` **disable**，`ImplicitUsings` **disable**。
- `PCMotion.Core` 的引用清单**只允许**：`System`、`System.Core`、`mscorlib`。不得引用 `System.Windows.Forms`、任何 `Cognex.*`、`yu.Infrastructure`、`System.Drawing`。
- `PCMotion.Core` 内**不得出现** `DateTime.Now`、`DateTime.UtcNow`、`Thread.Sleep`、`Task.Wait`、`Task.Result`、`lock`、`Monitor`。
- `PCMotion.Core` 不得引用 `PCMotion.Simulation`；依赖方向是 Tests → Simulation → Core。
- 遗留工程 `PCMotion\PCMotion.csproj` **一行都不改**（除解决方案文件加入新工程）。
- 枚举项数固定：`INPUT` = 180、`OUTPUT` = 108、`AXIS` = 1（`PickY`）、`ErrCode` = 15、`smname` = 2、`TCPName` = 4、`CCDItems` = 0。抽取脚本与测试都按这些数字断言。
- 双流道实例总数 = **26**（`01Pick`、`02NGBelt` 各 1 个单实例，其余 12 站各 2 个）。
- tick 周期默认 **20ms**（对应遗留 `Thread.Sleep(20)`）。
- 报警码分段：IO 类 `1000 + 2*(int)INPUT + (on?0:1)`、扫码类 `2000 + (int)smname`、业务类 `3000 + (int)ErrCode`、通讯超时 `5000 + (int)TCPName`，轴类改用 `6001`~`6006` 并保留 `LegacyCode`。

## Review Focus

以下五类输入或条件，spec 只写了机制没写具体行为，但实现时必须给出合理答案。每条都配了测试，挂在拥有该代码的任务里。

1. **tick 执行到一半时工站报警** —— 合理预期：本 tick 立即停止，排在后面的工站不再执行，避免同一 tick 内"一半在跑一半已停"。（Task 10 `AlarmMidTick_StopsRemainingStations`）
2. **一条流道先完成回原、另一条还没完成** —— 合理预期：整机不得进入 `Ready`，必须两条都完成。（Task 15 `Home_DoesNotBecomeReady_UntilEveryStationDone`）
3. **急停释放后直接按启动** —— 合理预期：不得进入 `Running`，必须先重新 `Homing`。（Task 4 `EStopped_LeavesToIdle_AfterRelease_ButMustHomeBeforeRunning`、Task 15 `Faulted_RequiresHomingBeforeRunning`）
4. **`Running` 中安全门打开** —— 合理预期：转 `Paused` 且不产生报警记录，只写日志；关门后可恢复。（Task 12 `DoorOpen_WhileRunning_PausesWithoutAlarm`）
5. **仿真倍速下步骤等待** —— 合理预期：按虚拟时间计时，2000ms 的等待在 100× 下只需 20 个 tick，不是真实 2000ms。（Task 9 `TicksFor_IsAtLeastOne`、Task 10 `Tick_AdvancesClockByTickPeriod`）

---

## 文件结构

> 2026-12-05 更新：初版按「一类型一文件」列出 63 个文件，实现时严格照此落地，导致大量
> 只含一个枚举或一个 7 行接口的文件。经合并（纯声明文件归拢到同模块单文件、接口与唯一实现同文件、
> 测试按模块聚合）后为 **45 个手写 .cs**（src 34 + tests 11），用例数与行为不变。
> 下方为合并后的结构；工程与命名空间仍沿用初版的 `PCMotion.*` 旧名，现名见 `AGENTS.md` §1。
>
> **注意**：本文档是历史实施计划，下方各 Task 的 `Files:` 列表仍按合并前的粒度书写
> （如 `Create: src\PCMotion.Core\Clock\IClock.cs`）。那些步骤**已经执行完毕**，
> 当时确实是新建这些文件，后来才合并。**新增或改造代码时以本节的结构清单和 `AGENTS.md` §4 为准，
> 不要照 Task 步骤去新建一类型一文件。**

```
E:\Git\LCD20261109\
  MotionSimulator.sln                   3 个工程
  src\
    MotionSimulator.Core\
      MotionSimulator.Core.csproj
      Clock\SystemClock.cs               SystemClock + IClock（AGENTS.md 限定该文件名，接口不得另立文件）
      Io\INPUT.cs                       生成：180 项
      Io\OUTPUT.cs                      生成：108 项
      Io\IIoBus.cs
      Motion\AXIS.cs                    生成：1 项
      Motion\IMotionSystem.cs            IMotionSystem + AxisFaultKind
      Vision\Vision.cs                   IVisionSystem + IVisionJob
      Devices\Devices.cs                 IDeviceChannel + IDeviceJob
      Stations\StationTypes.cs           StationId + LaneState + StationDescriptor + IStation
      Stations\StationContext.cs
      Stations\StepStationBase.cs
      Stations\StationRegistry.cs
      Machine\MachineTypes.cs            MachineState + SafetyResult + ISafetyEvaluator
      Machine\MachinePhaseMachine.cs
      Machine\SafetyEvaluator.cs
      Alarms\AlarmTypes.cs               AlarmCategory + AlarmCode + AlarmRecord
      Alarms\LegacyEnums.cs              生成：ErrCode(15) / smname(2) / TCPName(4)
      Alarms\LegacyAlarmCodes.cs         遗留算术规则复现器（B10 对照用）
      Alarms\AlarmCatalog.cs
      Alarms\AlarmCenter.cs
      Alarms\SafeOutputs.cs
      Logging\Logging.cs                 LogLevel + LogEntry + ILogSink + NullLogSink
      Scheduling\TickResult.cs
      Scheduling\TickScheduler.cs
    MotionSimulator.Simulation\
      MotionSimulator.Simulation.csproj
      VirtualClock.cs
      WiringMap.cs
      SimulatedIoBus.cs
      SimulatedMotionSystem.cs
      ScriptedVision.cs
      ScriptedDeviceChannel.cs
      TickRecorder.cs
      ReplayPlayer.cs
      DummyStation.cs
      ScenarioRunner.cs
  tests\
    MotionSimulator.Core.Tests\
      MotionSimulator.Core.Tests.csproj
      ArchitectureTests.cs
      DataIntegrityTests.cs              点表黄金文件 + 工站注册表顺序
      HardwareTests.cs                   Clock + Motion + Vision/Devices
      MachinePhaseMachineTests.cs
      AlarmTests.cs
      IoBusTests.cs
      StationContractTests.cs            IStation 契约 + DummyStation
      SchedulerTests.cs
      SafetyTests.cs
      ReplayTests.cs
      EndToEndTests.cs
  tools\
    extract-io-points.ps1
```

**文件粒度约定（合并后新增）**：新建文件前先看同目录是否已有同模块文件。
接口 + 唯一实现、枚举 + 其数据载体，放同一文件；只有出现第二个实现或文件超过约 300 行时才拆。
脚本生成的 4 个文件（`Io\INPUT.cs`、`Io\OUTPUT.cs`、`Motion\AXIS.cs`、`Alarms\LegacyEnums.cs`）不受此约束，不得手改。


---

### Task 1: 三工程骨架与架构约束

**Files:**
- Create: `src\PCMotion.Core\PCMotion.Core.csproj`
- Create: `src\PCMotion.Simulation\PCMotion.Simulation.csproj`
- Create: `tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj`
- Create: `tests\PCMotion.Core.Tests\ArchitectureTests.cs`
- Modify: `PCMotion.sln`（用 `dotnet sln add`）

**Interfaces:**
- Consumes: 无
- Produces: 三个可构建工程；`PCMotion.Core.Tests` 可运行 xUnit；后续所有任务往这三个工程加文件。

- [ ] **Step 1: 创建 `PCMotion.Core.csproj`**

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <LangVersion>7.3</LangVersion>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <RootNamespace>PCMotion.Core</RootNamespace>
    <AssemblyName>PCMotion.Core</AssemblyName>
    <GenerateAssemblyInfo>true</GenerateAssemblyInfo>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="System" />
    <Reference Include="System.Core" />
  </ItemGroup>
</Project>
```

- [ ] **Step 2: 创建 `PCMotion.Simulation.csproj`**

同 Step 1 的骨架，改 `RootNamespace`/`AssemblyName` 为 `PCMotion.Simulation`，并加工程引用：

```xml
  <ItemGroup>
    <ProjectReference Include="..\PCMotion.Core\PCMotion.Core.csproj" />
  </ItemGroup>
```

- [ ] **Step 3: 创建 `PCMotion.Core.Tests.csproj`**

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <LangVersion>7.3</LangVersion>
    <Nullable>disable</Nullable>
    <IsPackable>false</IsPackable>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.11.1" />
    <PackageReference Include="xunit" Version="2.9.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\PCMotion.Core\PCMotion.Core.csproj" />
    <ProjectReference Include="..\..\src\PCMotion.Simulation\PCMotion.Simulation.csproj" />
  </ItemGroup>
</Project>
```

- [ ] **Step 4: 把三个工程加入解决方案**

```powershell
cd E:\Git\LCD20261109
dotnet sln PCMotion.sln add src\PCMotion.Core\PCMotion.Core.csproj
dotnet sln PCMotion.sln add src\PCMotion.Simulation\PCMotion.Simulation.csproj
dotnet sln PCMotion.sln add tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj
```

- [ ] **Step 5: 写架构约束测试**

`tests\PCMotion.Core.Tests\ArchitectureTests.cs`：

```csharp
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
        var core = Assembly.Load("PCMotion.Core");
        var refs = core.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        foreach (var f in Forbidden)
            Assert.DoesNotContain(refs, r => r.Equals(f, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Core_DoesNotReference_Simulation()
    {
        var core = Assembly.Load("PCMotion.Core");
        Assert.DoesNotContain(core.GetReferencedAssemblies(),
            a => a.Name == "PCMotion.Simulation");
    }
}
```

- [ ] **Step 6: 运行测试验证通过**

```powershell
cd E:\Git\LCD20261109
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --nologo
```
Expected: `已通过! - 失败: 0，通过: 2`

- [ ] **Step 7: 确认遗留工程仍能构建**

```powershell
& "C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe" PCMotion.sln /t:Build /p:Configuration=Debug /v:minimal
```
Expected: 输出含 `PCMotion -> E:\Git\LCD20261109\PCMotion\bin\Debug\PCMotion.exe`，无 error。

- [ ] **Step 8: 提交**

```powershell
git add src tests PCMotion.sln
git commit -m "build: 新增 Core / Simulation / Tests 三工程骨架与架构约束测试"
```

---

### Task 2: 遗留枚举抽取

**Files:**
- Create: `tools\extract-io-points.ps1`
- Create (脚本生成): `src\PCMotion.Core\Io\INPUT.cs`、`src\PCMotion.Core\Io\OUTPUT.cs`
- Create (脚本生成): `src\PCMotion.Core\Motion\AXIS.cs`
- Create (脚本生成): `src\PCMotion.Core\Alarms\LegacyEnums.cs`
- Test: `tests\PCMotion.Core.Tests\EnumExtractionTests.cs`

**Interfaces:**
- Consumes: 遗留 `PCMotion\UseDefine\Motion\INPUT.cs`、`OUTPUT.cs`、`AXIS.cs`、`ErrorCode.cs`、`PCMotion\UseDefine\Com\Com.cs`
- Produces: `PCMotion.Core.Io.INPUT`（180 项，带 `[Description]`）、`PCMotion.Core.Io.OUTPUT`（108 项）、`PCMotion.Core.Motion.AXIS`（1 项）、`PCMotion.Core.Alarms.ErrCode`（15 项）、`smname`（2 项）、`TCPName`（4 项）

**抽取规则**（脚本必须实现）：从源文件里读 `enum <Name> { ... }` 块，逐项取 `名称,`；若其上方紧邻有 `[Description("...")]` 则保留该特性，否则不生成特性。注释掉的项（以 `//` 开头）跳过。生成的枚举放进新命名空间，`[Description]` 需要 `using System.ComponentModel;`。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\EnumExtractionTests.cs`：

```csharp
using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using PCMotion.Core.Io;
using PCMotion.Core.Motion;
using PCMotion.Core.Alarms;
using Xunit;

public class EnumExtractionTests
{
    static int Count<T>() => Enum.GetValues(typeof(T)).Length;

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
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~EnumExtractionTests" --nologo
```
Expected: 编译失败，`命名空间 PCMotion.Core.Io 不存在`。

- [ ] **Step 3: 写抽取脚本 `tools\extract-io-points.ps1`**

脚本签名与行为：

```powershell
param(
    [string]$LegacyRoot = "E:\Git\LCD20261109\PCMotion",
    [string]$OutRoot    = "E:\Git\LCD20261109\src\PCMotion.Core"
)
```

对每个源文件调 `Extract-Enum`：
- 定位 `enum <Name>` 起始行，花括号配平找到结束行；
- 逐行匹配 `^\s*([^\s/\[\{].*?),\s*$` 得到成员名，跳过含 `Description` / `summary` / `enum` 的行；
- 记录每个成员前最近的 `[Description("...")]`（同一成员块内）；
- 输出 `namespace <TargetNs> { public enum <Name> { ... } }`，成员顺序与源文件一致（顺序影响 `(int)` 值，必须保序）；
- 若成员数与该枚举的期望值不符，脚本 `throw`，不静默生成；
- **写入编码必须是 UTF-8**（`[System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false)))`）。用 `Out-File` 或 `Set-Content` 的默认编码会把 180 个中文枚举名写成乱码，而乱码编译**不会报错** —— 它生成一批看不懂的标识符，测试通过、现场没人能读。脚本末尾必须回读一个文件并断言其中能查到 `"急停"` 这个字符串。

映射表：

| 源文件 | 枚举 | 目标命名空间 | 期望项数 |
|---|---|---|---|
| `UseDefine\Motion\INPUT.cs` | `INPUT` | `PCMotion.Core.Io` | 180 |
| `UseDefine\Motion\OUTPUT.cs` | `OUTPUT` | `PCMotion.Core.Io` | 108 |
| `UseDefine\Motion\AXIS.cs` | `AXIS` | `PCMotion.Core.Motion` | 1 |
| `UseDefine\Motion\ErrorCode.cs` | `ErrCode` | `PCMotion.Core.Alarms` | 15 |
| `UseDefine\Com\Com.cs` | `smname` | `PCMotion.Core.Alarms` | 2 |
| `UseDefine\Com\Com.cs` | `TCPName` | `PCMotion.Core.Alarms` | 4 |

`ErrCode`/`smname`/`TCPName` 写进同一个 `Alarms\LegacyEnums.cs`。

- [ ] **Step 4: 运行脚本生成枚举**

```powershell
cd E:\Git\LCD20261109
powershell -ExecutionPolicy Bypass -File tools\extract-io-points.ps1
```
Expected: 无输出（或打印每个枚举的项数），四个 .cs 文件生成。

- [ ] **Step 5: 人工核对生成结果的头部**

打开 `src\PCMotion.Core\Io\INPUT.cs`，确认前 10 项为 `启动`/`暂停`/`复位`/`急停`/`设备气压检测`/`前安全门`…，且每项带 `[Description]`。

- [ ] **Step 6: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~EnumExtractionTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 15`（11 个 `[Fact]`，其中门控那条是 `[Theory]` 展开 4 例）

- [ ] **Step 7: 提交**

```powershell
git add tools src\PCMotion.Core\Io src\PCMotion.Core\Motion src\PCMotion.Core\Alarms tests\PCMotion.Core.Tests\EnumExtractionTests.cs
git commit -m "feat: 从遗留工程抽取 IO/轴/报警枚举，项数由脚本断言"
```

---

### Task 3: 时钟

**Files:**
- Create: `src\PCMotion.Core\Clock\IClock.cs`
- Create: `src\PCMotion.Core\Clock\SystemClock.cs`
- Create: `src\PCMotion.Simulation\VirtualClock.cs`
- Test: `tests\PCMotion.Core.Tests\ClockTests.cs`

**Interfaces:**
- Consumes: 无
- Produces:
  - `PCMotion.Core.Clock.IClock`：`TimeSpan Now { get; }`、`void Advance(TimeSpan delta)`
  - `PCMotion.Core.Clock.SystemClock`：`public SystemClock()`，`Now` 由 `Stopwatch` 驱动，`Advance` 空操作
  - `PCMotion.Simulation.VirtualClock`：`public VirtualClock()`、`public VirtualClock(TimeSpan start)`、`Now`、`Advance`、`void SetNow(TimeSpan)`

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\ClockTests.cs`：

```csharp
using System;
using System.Threading;
using PCMotion.Core.Clock;
using PCMotion.Simulation;
using Xunit;

public class ClockTests
{
    [Fact]
    public void SystemClock_IsMonotonic()
    {
        var c = new SystemClock();
        var t0 = c.Now;
        Thread.Sleep(15);
        Assert.True(c.Now > t0);
    }

    [Fact]
    public void SystemClock_Advance_IsNoOp()
    {
        var c = new SystemClock();
        var t0 = c.Now;
        c.Advance(TimeSpan.FromHours(1));
        Assert.True(c.Now - t0 < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void VirtualClock_StartsAtZero_ByDefault()
        => Assert.Equal(TimeSpan.Zero, new VirtualClock().Now);

    [Fact]
    public void VirtualClock_Advance_MovesNow()
    {
        var c = new VirtualClock();
        c.Advance(TimeSpan.FromMilliseconds(20));
        c.Advance(TimeSpan.FromMilliseconds(20));
        Assert.Equal(TimeSpan.FromMilliseconds(40), c.Now);
    }

    [Fact]
    public void VirtualClock_IsIndependentOfWallClock()
    {
        var c = new VirtualClock();
        c.Advance(TimeSpan.FromHours(5));
        Thread.Sleep(5);
        Assert.Equal(TimeSpan.FromHours(5), c.Now);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~ClockTests" --nologo
```
Expected: 编译失败，`IClock` / `VirtualClock` 不存在。

- [ ] **Step 3: 实现 `IClock` 与 `SystemClock`**

`IClock`：两个成员如 Interfaces 所述，带注释说明"`Now` 必须单调递增，不得受系统时间调整影响"。

`SystemClock`：私有 `Stopwatch _sw = Stopwatch.StartNew()`，`Now => _sw.Elapsed`，`Advance` 为空方法体。

- [ ] **Step 4: 实现 `VirtualClock`**

私有 `TimeSpan _now`，构造可指定起点，`Advance` 累加（负数抛 `ArgumentOutOfRangeException`），`SetNow` 直接赋值。

- [ ] **Step 5: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~ClockTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 6`

- [ ] **Step 6: 提交**

```powershell
git add src\PCMotion.Core\Clock src\PCMotion.Simulation\VirtualClock.cs tests\PCMotion.Core.Tests\ClockTests.cs
git commit -m "feat: 新增可注入时钟，仿真用虚拟时钟与墙钟解耦"
```

---

### Task 4: 整机状态机

**Files:**
- Create: `src\PCMotion.Core\Machine\MachineState.cs`
- Create: `src\PCMotion.Core\Machine\MachinePhaseMachine.cs`
- Test: `tests\PCMotion.Core.Tests\MachinePhaseMachineTests.cs`

**Interfaces:**
- Consumes: 无
- Produces:
  - `PCMotion.Core.Machine.MachineState`：`Idle, Homing, Ready, Running, Paused, Faulted, EStopped`
  - `PCMotion.Core.Machine.MachinePhaseMachine`：
    - `MachineState Current { get; }`
    - `bool TryTransition(MachineState target, out string reason)`
    - `void ForceEmergencyStop()`（任意状态 → `EStopped`，无条件成功）
    - `bool EmergencyReleased`（由外部在物理急停释放后置 true）
    - `event Action<MachineState, MachineState> Transitioned`

**转换表**（`TryTransition` 只允许这些，其余返回 false 并给出 reason）：

| From | To |
|---|---|
| `Idle` | `Homing` |
| `Homing` | `Ready`, `Faulted`, `EStopped` |
| `Ready` | `Running`, `Homing`, `EStopped` |
| `Running` | `Paused`, `Faulted`, `EStopped` |
| `Paused` | `Running`, `Homing`, `Faulted`, `EStopped` |
| `Faulted` | `Idle`, `EStopped` |
| `EStopped` | `Idle`（**仅当 `EmergencyReleased == true`**，否则 false） |

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\MachinePhaseMachineTests.cs`：

```csharp
using PCMotion.Core.Machine;
using Xunit;

public class MachinePhaseMachineTests
{
    static MachinePhaseMachine New() => new MachinePhaseMachine();

    [Fact]
    public void Starts_Idle() => Assert.Equal(MachineState.Idle, New().Current);

    [Fact]
    public void Idle_CanGoTo_Homing() => Assert.True(New().TryTransition(MachineState.Homing, out _));

    [Fact]
    public void Idle_CannotGoTo_Running_Directly()
    {
        var m = New();
        Assert.False(m.TryTransition(MachineState.Running, out var reason));
        Assert.False(string.IsNullOrEmpty(reason));
        Assert.Equal(MachineState.Idle, m.Current);
    }

    [Fact]
    public void FullHappyPath_Idle_Homing_Ready_Running()
    {
        var m = New();
        Assert.True(m.TryTransition(MachineState.Homing, out _));
        Assert.True(m.TryTransition(MachineState.Ready, out _));
        Assert.True(m.TryTransition(MachineState.Running, out _));
        Assert.Equal(MachineState.Running, m.Current);
    }

    [Fact]
    public void Running_CanPause_AndResume()
    {
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
        Assert.True(m.TryTransition(MachineState.Paused, out _));
        Assert.True(m.TryTransition(MachineState.Running, out _));
    }

    [Fact]
    public void Faulted_GoesTo_Idle_NotReady()
    {
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Faulted, out _);
        Assert.True(m.TryTransition(MachineState.Idle, out _));
        Assert.False(m.TryTransition(MachineState.Running, out _));
    }

    [Fact]
    public void EStopped_CannotLeave_BeforePhysicalRelease()
    {
        var m = New();
        m.ForceEmergencyStop();
        Assert.Equal(MachineState.EStopped, m.Current);
        Assert.False(m.TryTransition(MachineState.Idle, out _));
    }

    [Fact]
    public void EStopped_LeavesToIdle_AfterRelease_ButMustHomeBeforeRunning()
    {
        var m = New();
        m.ForceEmergencyStop();
        m.EmergencyReleased = true;
        Assert.True(m.TryTransition(MachineState.Idle, out _));
        Assert.False(m.TryTransition(MachineState.Running, out _));
        Assert.True(m.TryTransition(MachineState.Homing, out _));
    }

    [Fact]
    public void ForceEmergencyStop_WorksFromAnyState()
    {
        var m = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
        m.ForceEmergencyStop();
        Assert.Equal(MachineState.EStopped, m.Current);
    }

    [Fact]
    public void Transitioned_Fires_WithFromAndTo()
    {
        var m = New();
        MachineState? from = null, to = null;
        m.Transitioned += (f, t) => { from = f; to = t; };
        m.TryTransition(MachineState.Homing, out _);
        Assert.Equal(MachineState.Idle, from);
        Assert.Equal(MachineState.Homing, to);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~MachinePhaseMachineTests" --nologo
```
Expected: 编译失败，`MachineState` 不存在。

- [ ] **Step 3: 实现 `MachineState` 与 `MachinePhaseMachine`**

`MachineState` 为普通枚举。`MachinePhaseMachine` 用一个静态 `Dictionary<MachineState, MachineState[]>` 存转换表（静态只读，不可变），`TryTransition` 查表：允许则更新 `Current` 并触发事件、返回 true；不允许则 `reason = $"不允许 {Current} → {target}"`、返回 false。`EStopped` 的出边额外检查 `EmergencyReleased`。

- [ ] **Step 4: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~MachinePhaseMachineTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 10`

- [ ] **Step 5: 提交**

```powershell
git add src\PCMotion.Core\Machine tests\PCMotion.Core.Tests\MachinePhaseMachineTests.cs
git commit -m "feat: 整机状态机以单一权威状态取代遗留 7 个布尔量"
```

---

### Task 5: 报警目录与报警中心

**Files:**
- Create: `src\PCMotion.Core\Motion\AxisFault.cs`
- Create: `src\PCMotion.Core\Alarms\AlarmCategory.cs`
- Create: `src\PCMotion.Core\Alarms\AlarmCode.cs`
- Create: `src\PCMotion.Core\Alarms\AlarmRecord.cs`
- Create: `src\PCMotion.Core\Alarms\LegacyAlarmCodes.cs`
- Create: `src\PCMotion.Core\Alarms\AlarmCatalog.cs`
- Create: `src\PCMotion.Core\Alarms\AlarmCenter.cs`
- Test: `tests\PCMotion.Core.Tests\AlarmTests.cs`

**Interfaces:**
- Consumes: `PCMotion.Core.Io.INPUT`、`PCMotion.Core.Alarms.{ErrCode, smname, TCPName}`、`PCMotion.Core.Motion.AXIS`
- Produces:
  - `PCMotion.Core.Motion.AxisFaultKind`：`None, HomeStartFailed, HomeTimeout, HomeSensorMissing, PositionFailed, LimitHit, DriveAlarm`（Task 7 的运动接口复用，因此在此提前定义）
  - `AlarmCategory`：`Io, Scan, Business, Comm, Axis`
  - `AlarmCode`：`readonly struct`，`int Value`、`AlarmCategory Category`、`string Text`、`AlarmCode(int, AlarmCategory, string)`
  - `LegacyAlarmCodes`（静态）：`int Io(INPUT p, bool on)` = `1000 + 2*(int)p + (on?0:1)`；`int Scan(smname n)` = `2000+(int)n`；`int Business(ErrCode e)` = `3000+(int)e`；`int Comm(TCPName t)` = `5000+(int)t`；`int AxisLegacy(AxisFaultKind k, AXIS a)` 按遗留规则（见下）
  - `AlarmRecord`：`AlarmCode Code`、`string Message`、`StationId Station`、`int Lane`、`int Step`、`TimeSpan At`、`double[] AxisPositions`、`bool[] InputSnapshot`、`int LegacyCode`
  - `AlarmCenter`：`AlarmCenter()`、`void Raise(AlarmRecord r)`、`IReadOnlyList<AlarmRecord> Records`、`bool HasActive`、`event Action<AlarmRecord> Raised`、`void Clear()`
  - `AlarmCatalog`：静态只读字段，每项 `AlarmCode`

**遗留轴类报警规则**（`AutoRun.cs:333-362`）：`100+轴` 回零启动失败、`150+轴` 回零超时、`200+轴` 原点无信号、`250+轴` 定位失败、`300+轴` 接触限位、`10000+轴` 驱动报警。本机 `AXIS` 只有 `PickY`（=0），因此实际值为 100/150/200/250/300/10000。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\AlarmTests.cs`：

```csharp
using System;
using System.Linq;
using PCMotion.Core.Alarms;
using PCMotion.Core.Io;
using PCMotion.Core.Motion;
using PCMotion.Core.Stations;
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
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~AlarmTests" --nologo
```
Expected: 编译失败，`AlarmCatalog` / `StationId` 不存在。

- [ ] **Step 3: 先建 `StationId` 与 `AxisFaultKind`（Task 11 补 `StationRegistry`，Task 7 复用 `AxisFaultKind`）**

`src\PCMotion.Core\Stations\StationId.cs`：

```csharp
namespace PCMotion.Core.Stations
{
    public enum StationId
    {
        Pick, NgBelt, InBelt, CodeBelt,
        LcdBelt1, LcdBelt2, BlackBelt, BlackBuf,
        CamBelt, CamBuf, LightBelt, LightBuf,
        OutBelt, AdbInit
    }
}
```

`src\PCMotion.Core\Motion\AxisFault.cs`：

```csharp
namespace PCMotion.Core.Motion
{
    public enum AxisFaultKind
    {
        None, HomeStartFailed, HomeTimeout, HomeSensorMissing,
        PositionFailed, LimitHit, DriveAlarm
    }
}
```

- [ ] **Step 4: 实现报警类型与目录**

按 Interfaces 实现 `AlarmCategory`、`AlarmCode`、`AlarmRecord`、`LegacyAlarmCodes`、`AlarmCatalog`、`AlarmCenter`。

`AlarmCatalog` 需要提供：`ForInput(INPUT p, bool on)` 返回 `new AlarmCode(LegacyAlarmCodes.Io(p,on), AlarmCategory.Io, p.ToString() + (on?"感应失败":"感应仍存在"))`；轴类六个静态字段（`AxisHomeStartFailed=6001` 等）；`LegacyCodeOf(AlarmCode c, AXIS a)` 按分段返回遗留值。

`AlarmCenter.Raise` 追加到内部 `List<AlarmRecord>`，置 `HasActive = true`，触发 `Raised`。

- [ ] **Step 5: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~AlarmTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 15`（11 个 `[Fact]`，其中门控那条是 `[Theory]` 展开 4 例）

- [ ] **Step 6: 提交**

```powershell
git add src\PCMotion.Core\Alarms src\PCMotion.Core\Stations\StationId.cs src\PCMotion.Core\Motion\AxisFault.cs tests\PCMotion.Core.Tests\AlarmTests.cs
git commit -m "feat: 报警目录与中心，IO 类码与遗留算术逐项对齐"
```

---

### Task 6: IO 总线与接线表

**Files:**
- Create: `src\PCMotion.Core\Io\IIoBus.cs`
- Create: `src\PCMotion.Simulation\WiringMap.cs`
- Create: `src\PCMotion.Simulation\SimulatedIoBus.cs`
- Test: `tests\PCMotion.Core.Tests\IoBusTests.cs`

**Interfaces:**
- Consumes: `PCMotion.Core.Io.{INPUT, OUTPUT}`
- Produces:
  - `PCMotion.Core.Io.IIoBus`：`void BeginSnapshot()`、`bool Read(INPUT)`、`void Write(OUTPUT, bool)`、`void Commit()`、`bool ReadOutput(OUTPUT)`（读输出镜像，供测试与调试）
  - `PCMotion.Simulation.WiringMap`：`void Link(OUTPUT from, INPUT to)`、`IReadOnlyList<(OUTPUT From, INPUT To)> Links`、`bool TryGetInputs(OUTPUT from, out INPUT[] targets)`
  - `PCMotion.Simulation.SimulatedIoBus`：
    - `SimulatedIoBus(WiringMap map)`
    - `void SetInput(INPUT p, bool v)`（模拟外部信号变化，立即生效）
    - `void ScheduleInput(long tick, INPUT p, bool v)`（到指定 tick 生效）
    - `void SetInputChangeTick(long tick)`（让调度器告知当前 tick；也可由 `ScenarioRunner` 驱动）

**快照语义**：`BeginSnapshot()` 把当前输入镜像复制成 `_readView`，`Read` 只读 `_readView`；`Write` 写入 `_writeBuf`；`Commit()` 把 `_writeBuf` 应用到输出镜像，再按 `WiringMap` 把输出值传播到输入镜像（下一 tick 的 `BeginSnapshot` 才可见）。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\IoBusTests.cs`：

```csharp
using PCMotion.Core.Io;
using PCMotion.Simulation;
using Xunit;

public class IoBusTests
{
    static SimulatedIoBus NewBus(WiringMap map = null)
        => new SimulatedIoBus(map ?? new WiringMap());

    [Fact]
    public void Read_ReturnsWhatWasSet()
    {
        var bus = NewBus();
        bus.SetInput(INPUT.急停, true);
        bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.急停));
    }

    [Fact]
    public void InputSet_AfterSnapshot_NotVisibleUntilNextSnapshot()
    {
        var bus = NewBus();
        bus.SetInput(INPUT.急停, false);
        bus.BeginSnapshot();
        bus.SetInput(INPUT.急停, true);
        Assert.False(bus.Read(INPUT.急停));
        bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.急停));
    }

    [Fact]
    public void Write_NotVisibleUntilCommit()
    {
        var bus = NewBus();
        bus.BeginSnapshot();
        bus.Write(OUTPUT.启动按钮灯, true);
        Assert.False(bus.ReadOutput(OUTPUT.启动按钮灯));
        bus.Commit();
        Assert.True(bus.ReadOutput(OUTPUT.启动按钮灯));
    }

    [Fact]
    public void WiringMap_PropagatesOutputToInput_OnCommit()
    {
        var map = new WiringMap();
        map.Link(OUTPUT.给下游流道1出料请求, INPUT.下游流道1要料请求);
        var bus = NewBus(map);
        bus.SetInput(INPUT.下游流道1要料请求, false);
        bus.BeginSnapshot();
        bus.Write(OUTPUT.给下游流道1出料请求, true);
        bus.Commit();
        bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.下游流道1要料请求));
    }

    [Fact]
    public void WiringMap_DoesNotPropagate_BeforeCommit()
    {
        var map = new WiringMap();
        map.Link(OUTPUT.给下游流道1出料请求, INPUT.下游流道1要料请求);
        var bus = NewBus(map);
        bus.BeginSnapshot();
        bus.Write(OUTPUT.给下游流道1出料请求, true);
        bus.BeginSnapshot();
        Assert.False(bus.Read(INPUT.下游流道1要料请求));
    }

    [Fact]
    public void ScheduledInput_AppliesAtTick()
    {
        var bus = NewBus();
        bus.ScheduleInput(3, INPUT.启动, true);
        bus.SetInputChangeTick(2); bus.BeginSnapshot();
        Assert.False(bus.Read(INPUT.启动));
        bus.SetInputChangeTick(3); bus.BeginSnapshot();
        Assert.True(bus.Read(INPUT.启动));
    }

    [Fact]
    public void WiringMap_LinksAreEnumerable()
    {
        var map = new WiringMap();
        map.Link(OUTPUT.给下游流道1出料请求, INPUT.下游流道1要料请求);
        Assert.Single(map.Links);
        Assert.Equal(OUTPUT.给下游流道1出料请求, map.Links[0].From);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~IoBusTests" --nologo
```
Expected: 编译失败，`IIoBus` / `SimulatedIoBus` 不存在。

- [ ] **Step 3: 实现 `IIoBus`**

纯接口，五个成员如 Interfaces 所述。

- [ ] **Step 4: 实现 `WiringMap`**

内部 `List<(OUTPUT, INPUT)>`，`Link` 追加，`TryGetInputs` 用 LINQ 过滤。构造时可接受 `IEnumerable<(OUTPUT, INPUT)>` 便于从配置文件加载。

- [ ] **Step 5: 实现 `SimulatedIoBus`**

字段：`bool[] _inputs`（长度 `Enum.GetValues(typeof(INPUT)).Length`）、`bool[] _readView`、`bool[] _outputs`、`bool[] _writeBuf`、`List<(long Tick, INPUT P, bool V)> _scheduled`、`long _currentTick`。

`BeginSnapshot`：先应用 `_scheduled` 中 `Tick <= _currentTick` 的项，再 `Array.Copy(_inputs, _readView, ...)`。
`Commit`：`Array.Copy(_writeBuf, _outputs, ...)`，然后对每条 `WiringMap.Links` 令 `_inputs[(int)to] = _outputs[(int)from]`。

- [ ] **Step 6: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~IoBusTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 8`

- [ ] **Step 7: 提交**

```powershell
git add src\PCMotion.Core\Io\IIoBus.cs src\PCMotion.Simulation\WiringMap.cs src\PCMotion.Simulation\SimulatedIoBus.cs tests\PCMotion.Core.Tests\IoBusTests.cs
git commit -m "feat: IO 总线快照/提交语义与可配置接线表"
```

---

### Task 7: 运动系统

**Files:**
- Create: `src\PCMotion.Core\Motion\IMotionSystem.cs`
- Create: `src\PCMotion.Simulation\SimulatedMotionSystem.cs`
- Test: `tests\PCMotion.Core.Tests\MotionTests.cs`

**Interfaces:**
- Consumes: `PCMotion.Core.Motion.AXIS`、`PCMotion.Core.Motion.AxisFaultKind`（Task 5 已建）、`PCMotion.Core.Clock.IClock`
- Produces:
  - `IMotionSystem`：
    - `void Enable(AXIS)`、`bool IsEnabled(AXIS)`
    - `void MoveAbsolute(AXIS, double pos, double rate)`、`bool IsMoveDone(AXIS)`、`bool IsMoveFaulted(AXIS, out AxisFaultKind)`
    - `void Stop(AXIS)`、`void EmergencyStop()`
    - `void StartHome(AXIS, int timeoutMs)`、`bool IsHomeDone(AXIS)`、`bool IsHomeFaulted(AXIS, out AxisFaultKind)`
    - `double GetPosition(AXIS)`、`void SetSoftLimit(AXIS, bool)`、`void ClearAlarm(AXIS)`
    - `void Poll()`（每个 tick 由调度器调用一次；真实实现用于刷新卡缓存并使到位判定去抖，仿真实现推进时间相关状态。与 `IVisionSystem.Poll()` / `IDeviceChannel.Poll()` 对称，调度器才能用同一形状驱动三个硬件子系统）
  - `SimulatedMotionSystem`：
    - `SimulatedMotionSystem(IClock clock)`
    - `void SetMoveDuration(TimeSpan)`（默认 200ms）
    - `void SetHomeDuration(TimeSpan)`（默认 500ms）
    - `void InjectFault(AXIS, AxisFaultKind)`（下一次动作立即失败）
    - `void Poll()`（实现 `IMotionSystem.Poll()`：推进内部时间相关状态）

**行为约定**：`MoveAbsolute` 记录起始位置、目标、开始时间；`Poll` 时若 `clock.Now - start >= MoveDuration` 则置完成并把位置设为目标。`IsMoveFaulted` 在注入故障时返回 true 并给出种类。`StartHome` 类似，超时由 `timeoutMs` 判定。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\MotionTests.cs`：

```csharp
using System;
using PCMotion.Core.Motion;
using PCMotion.Simulation;
using Xunit;

public class MotionTests
{
    static (SimulatedMotionSystem m, VirtualClock c) New()
    {
        var c = new VirtualClock();
        return (new SimulatedMotionSystem(c), c);
    }

    [Fact]
    public void Move_CompletesAfterDuration()
    {
        var (m, c) = New();
        m.SetMoveDuration(TimeSpan.FromMilliseconds(200));
        m.Enable(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 100, 1);
        c.Advance(TimeSpan.FromMilliseconds(199));
        m.Poll();
        Assert.False(m.IsMoveDone(AXIS.PickY));
        c.Advance(TimeSpan.FromMilliseconds(1));
        m.Poll();
        Assert.True(m.IsMoveDone(AXIS.PickY));
        Assert.Equal(100, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void Move_Fault_IsReported()
    {
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.InjectFault(AXIS.PickY, AxisFaultKind.PositionFailed);
        m.MoveAbsolute(AXIS.PickY, 50, 1);
        c.Advance(TimeSpan.FromMilliseconds(300));
        m.Poll();
        Assert.True(m.IsMoveFaulted(AXIS.PickY, out var k));
        Assert.Equal(AxisFaultKind.PositionFailed, k);
    }

    [Fact]
    public void Home_Completes_AndZeroesPosition()
    {
        var (m, c) = New();
        m.SetHomeDuration(TimeSpan.FromMilliseconds(500));
        m.Enable(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 30, 1);
        c.Advance(TimeSpan.FromMilliseconds(300)); m.Poll();
        m.StartHome(AXIS.PickY, 5000);
        c.Advance(TimeSpan.FromMilliseconds(500)); m.Poll();
        Assert.True(m.IsHomeDone(AXIS.PickY));
        Assert.Equal(0, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void Home_TimesOut_WhenDurationExceedsTimeout()
    {
        var (m, c) = New();
        m.SetHomeDuration(TimeSpan.FromMilliseconds(2000));
        m.Enable(AXIS.PickY);
        m.StartHome(AXIS.PickY, 500);
        c.Advance(TimeSpan.FromMilliseconds(600)); m.Poll();
        Assert.True(m.IsHomeFaulted(AXIS.PickY, out var k));
        Assert.Equal(AxisFaultKind.HomeTimeout, k);
    }

    [Fact]
    public void FaultThenRetry_SucceedsOnSecondAttempt()
    {
        // B8：遗留 AxMoveClass 定位失败后重试一次才报警，仿真必须支持"第一次失败、第二次成功"
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.InjectFault(AXIS.PickY, AxisFaultKind.PositionFailed);
        m.MoveAbsolute(AXIS.PickY, 50, 1);
        c.Advance(TimeSpan.FromMilliseconds(300)); m.Poll();
        Assert.True(m.IsMoveFaulted(AXIS.PickY, out _));

        m.ClearAlarm(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 50, 1);
        c.Advance(TimeSpan.FromMilliseconds(300)); m.Poll();
        Assert.True(m.IsMoveDone(AXIS.PickY));
        Assert.False(m.IsMoveFaulted(AXIS.PickY, out _));
        Assert.Equal(50, m.GetPosition(AXIS.PickY));
    }

    [Fact]
    public void EmergencyStop_ClearsMotionState()
    {
        var (m, c) = New();
        m.Enable(AXIS.PickY);
        m.MoveAbsolute(AXIS.PickY, 100, 1);
        m.EmergencyStop();
        c.Advance(TimeSpan.FromSeconds(10)); m.Poll();
        Assert.False(m.IsMoveDone(AXIS.PickY));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~MotionTests" --nologo
```
Expected: 编译失败，`IMotionSystem` 不存在。

- [ ] **Step 3: 实现 `IMotionSystem`**

接口如 Interfaces 所述，每个成员加一行注释说明对应遗留哪个方法（`MoveAbsolute`→`AxMove`、`IsMoveDone`→`AxMoveDone`、`StartHome`→`AxHome1` 三段序列等）。

- [ ] **Step 4: 实现 `SimulatedMotionSystem`**

按 `AXIS` 数量建状态数组（当前本机只有 1 个轴，但代码按 `Enum.GetValues(typeof(AXIS)).Length` 通用处理）。每个轴一个内部状态对象：`Position`、`Target`、`MoveStartAt`、`MoveDuration`、`MoveActive`、`HomeActive`、`HomeStartAt`、`HomeTimeoutMs`、`HomeDuration`、`PendingFault`。

`Poll` 遍历所有轴：若 `MoveActive` 且 `PendingFault != None` → 置故障、清 `MoveActive`；否则若到时 → 置完成。Home 同理，超时优先于完成判定。

- [ ] **Step 5: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~MotionTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 6`

- [ ] **Step 6: 提交**

```powershell
git add src\PCMotion.Core\Motion src\PCMotion.Simulation\SimulatedMotionSystem.cs tests\PCMotion.Core.Tests\MotionTests.cs
git commit -m "feat: 运动系统抽象与可注入故障的仿真实现"
```

---

### Task 8: 视觉与设备通道

**Files:**
- Create: `src\PCMotion.Core\Vision\IVisionJob.cs`
- Create: `src\PCMotion.Core\Vision\IVisionSystem.cs`
- Create: `src\PCMotion.Core\Devices\IDeviceJob.cs`
- Create: `src\PCMotion.Core\Devices\IDeviceChannel.cs`
- Create: `src\PCMotion.Simulation\ScriptedVision.cs`
- Create: `src\PCMotion.Simulation\ScriptedDeviceChannel.cs`
- Test: `tests\PCMotion.Core.Tests\VisionDeviceTests.cs`

**Interfaces:**
- Consumes: 无
- Produces:
  - `IVisionJob`：`bool IsCompleted { get; }`、`bool Success { get; }`、`string Result { get; }`、`bool TryGetFailure(out string reason)`
  - `IVisionSystem`：`IVisionJob Start(string itemName, string recipe)`、`void Poll()`
  - `IDeviceJob`：`bool IsCompleted`、`bool Success`、`string Payload`、`bool TimedOut`、`bool TryGetFailure(out string reason)`（与 `IVisionJob` 对称：`Payload` 只在 `Success` 为真时是有效返回值，其余情况是空串；失败原因一律经 `TryGetFailure` 取）
  - `IDeviceChannel`：`IDeviceJob Start(string command, int timeoutMs)`、`void Poll()`
  - `ScriptedVision`：`ScriptedVision(IClock clock)`、`void Enqueue(string itemName, TimeSpan duration, bool success, string result)`、`IVisionJob Start(...)`、`void Poll()`
  - `ScriptedDeviceChannel`：`ScriptedDeviceChannel(IClock clock)`、`void Enqueue(string command, TimeSpan duration, bool success, string payload)`、`IDeviceJob Start(...)`、`void Poll()`

**为什么保留"发起 + 轮询"而非 `Task`**：遗留工站用 `Testing(...)` 同步等待与 `taskLcdSwitch.GetAwaiter().IsCompleted` 轮询两种写法混用；机制层统一为"发起 + 每 tick 轮询"，与确定性 tick 一致，且不引入并发。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\VisionDeviceTests.cs`：

```csharp
using System;
using PCMotion.Simulation;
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
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~VisionDeviceTests" --nologo
```
Expected: 编译失败，`IVisionSystem` 不存在。

- [ ] **Step 3: 实现四个接口**

`IVisionJob` / `IVisionSystem` / `IDeviceJob` / `IDeviceChannel` 如 Interfaces 所述，纯接口。

- [ ] **Step 4: 实现 `ScriptedVision` 与 `ScriptedDeviceChannel`**

各持一个 `Queue<ScriptEntry>`。`Start` 出队一个条目（队列空时返回一个立即完成且失败的 job，避免"未脚本化就永远挂住"），记录 `startAt = clock.Now`。`Poll` 遍历活动 job，`clock.Now - startAt >= duration` 时置完成。

- [ ] **Step 5: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~VisionDeviceTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 6`

- [ ] **Step 6: 提交**

```powershell
git add src\PCMotion.Core\Vision src\PCMotion.Core\Devices src\PCMotion.Simulation\ScriptedVision.cs src\PCMotion.Simulation\ScriptedDeviceChannel.cs tests\PCMotion.Core.Tests\VisionDeviceTests.cs
git commit -m "feat: 视觉与设备通道改为发起加轮询，仿真按脚本返回"
```

---

### Task 9: 工站契约

**Files:**
- Create: `src\PCMotion.Core\Logging\LogLevel.cs`
- Create: `src\PCMotion.Core\Logging\LogEntry.cs`
- Create: `src\PCMotion.Core\Logging\ILogSink.cs`
- Create: `src\PCMotion.Core\Logging\NullLogSink.cs`
- Create: `src\PCMotion.Core\Stations\LaneState.cs`
- Create: `src\PCMotion.Core\Stations\IStation.cs`
- Create: `src\PCMotion.Core\Stations\StationContext.cs`
- Create: `src\PCMotion.Core\Stations\StepStationBase.cs`
- Test: `tests\PCMotion.Core.Tests\StationContractTests.cs`

**Interfaces:**
- Consumes: `IIoBus`、`IMotionSystem`、`IVisionSystem`、`IDeviceChannel`、`IClock`、`AlarmCenter`
- Produces:
  - `LogLevel`：`Debug, Info, Warn, Error`
  - `LogEntry`：`TimeSpan At`、`LogLevel Level`、`StationId? Station`、`int Lane`、`int Step`、`string Message`
  - `ILogSink`：`void Write(LogEntry entry)`
  - `NullLogSink`：`static ILogSink Instance`（丢弃全部日志，供测试与无日志场景）
  - `LaneState`：`int Step`、`long StepEnteredTick`、`int RetryCount`
  - `IStation`：`StationId Id { get; }`、`int LaneCount { get; }`、`string DisplayName { get; }`、`LaneState[] Lanes { get; }`（调度器做卡步检测、记录器做回放都靠它读步骤，因此必须在接口上暴露）、`void Init(StationContext)`、`void HomeReset(StationContext)`、`void Tick(StationContext)`、`void OnFault(StationContext)`、`void OnResume(StationContext)`、`bool IsHomeDone { get; }`
  - `StationContext`（每工站每 tick 由调度器新建一个；服务入口，不持有流道状态）：
    - 构造：`StationContext(StationId id, long tickCount, TimeSpan now, int tickMs, IIoBus io, IMotionSystem motion, IVisionSystem vision, IDeviceChannel device, AlarmCenter alarms, ILogSink log)`（`motion`/`vision`/`device`/`log` 允许为 null：`log` 退化为 `NullLogSink.Instance`，其余在用到时必须已是真实对象）
    - `StationId Id`、`long TickCount`、`TimeSpan Now`
    - `int TicksFor(int ms)`（按 tick 周期换算）
    - `bool In(INPUT)`、`void Out(OUTPUT, bool)`

    - `void Move(AXIS, double pos, double rate)`、`bool AxisDone(AXIS)`、`bool AxisFaulted(AXIS, out AxisFaultKind)`
    - `IVisionJob StartVision(string item, string recipe)`、`IDeviceJob StartDevice(string cmd, int timeoutMs)`
    - `void RaiseAlarm(AlarmCode code, string message, int lane, int step, AXIS? axis = null)`、`void Log(string)`

  > **为什么 `RaiseAlarm` 还要可选 `axis`**：轴类报警的遗留号是 `遗留段 + (int)axis`（如定位失败 `250 + axis`），不给轴就算不出遗留号。非轴类报警忽略该参数。轴类报警未给 `axis` 时 `LegacyCode` 退化为新码（6001~6006）——这是可见的（新码不在任何遗留段内），不是静默降级。当前只有一根轴，但加第二根轴前必须传。

  > **为什么 `RaiseAlarm` 必须显式传 `lane`**：`StationContext` 是每工站一个、不是每流道一个，它没有"当前流道"这个概念。双流道工站第 2 条流道报警时，报警记录必须写 `Lane = 1`，否则现场按报警找料会找错流道。`StepStationBase` 提供 `protected void RaiseAlarm(AlarmCode, string, int lane)`，自动从 `Lanes[lane].Step` 取步骤号。
  - `StepStationBase`（抽象基类，实现 `IStation`）：
    - `protected StepStationBase(StationId id, int laneCount)`（`laneCount <= 0` 抛 `ArgumentOutOfRangeException`）
    - `StationId Id`、`int LaneCount`、`string DisplayName`、`LaneState[] Lanes`（均为 `public`，实现接口）
    - `protected abstract void OnTick(StationContext ctx)`
    - `protected virtual void OnInit(StationContext ctx)`（默认空）
    - `protected virtual void OnHomeReset(StationContext ctx)`（默认空）
    - `protected bool StepElapsed(StationContext ctx, int lane, int ms)`
    - `protected bool WaitUntil(StationContext ctx, string key, Func<bool> cond, int timeoutMs, out bool timedOut)`（与 `StepElapsed` 同样以工站自己的 tick 计数计时，**不读墙钟**）
    - `protected void Goto(int lane, int step)`（`lane` 越界抛 `ArgumentOutOfRangeException`；同一步号重发也要重写 `StepEnteredTick`）
    - `protected void SetHomeDone(bool)`
    - `protected void RaiseAlarm(AlarmCode code, string message, int lane, AXIS? axis = null)`（从 `Lanes[lane].Step` 自动取步骤号；`lane` 越界抛 `ArgumentOutOfRangeException` 而不是裸 `IndexOutOfRangeException`，Test 与子类都用它）
    - 私有 `long _stationTicks` 与 `int[] _lastStep`；`IStation` 的五个方法由基类实现：`Init` 分配 `Lanes` 与 `_lastStep` 并调 `OnInit`；`HomeReset` 把所有 lane 的 `Step`/`RetryCount`/`StepEnteredTick` 归零、同步 `_lastStep`、`SetHomeDone(false)`、再调 `OnHomeReset`；`Tick` 先 `_stationTicks++` 再兜底同步 `StepEnteredTick`，最后调 `OnTick`；`OnFault`/`OnResume` 默认空实现

**关键约定**：
- 步骤计时由**工站自己**计数，不依赖 `StationContext.TickCount`：`StepStationBase` 每进一次 `Tick` 就 `_stationTicks++`，`StepEnteredTick` 存的是该工站自己的 tick 序号。理由：步骤计时是工站内部语义，若挂在调度器的全局 tick 上，任何手工驱动（测试、单站调试、回放）都无法正确计时。
- `StepEnteredTick` 在两处更新：`Goto()` 内（主动换步）与 `Tick()` 开头（子类直接写 `Lanes[i].Step` 时兜底）。子类不应手工改它。
- `TicksFor(ms)` = `max(1, (int)Math.Round(ms / tickPeriodMs))`，tick 周期由 `StationContext` 构造时注入。
- `StepElapsed(ctx, lane, ms)` 用 `_stationTicks - Lanes[lane].StepEnteredTick >= ctx.TicksFor(ms)`，**不读墙钟**。
- `WaitUntil` 必须带 `key`：同一工站多处等待需要各自计时，否则互相干扰。`key` 首次出现时记录起点，条件满足或超时后移除该 key。
- **`WaitUntil` 在 `StepStationBase` 上而不是 `StationContext` 上**：`StationContext` 每 tick 新建、不持有状态，而等待需要跨 tick 记住起点。若把等待表挂在 `StationContext` 上，每 tick 都是新的空表，永远不记起点；若把它做成静态表则多工站互相污染。放在工站上还顺带解决了"`Now` 来自调度器、手工驱动不推进时钟时永不超时"的同类问题——它用 `_stationTicks` 计时，与 `StepElapsed` 一致。
- `WaitUntil` 的判定顺序：`cond()` 为真 → 移除 key、`timedOut=false`、返回 true；否则 key 未记录则记 `_stationTicks`；`_stationTicks - start >= ctx.TicksFor(timeoutMs)` → 移除 key、`timedOut=true`、返回 false；否则 `timedOut=false`、返回 false。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\StationContractTests.cs`：

```csharp
using System;
using PCMotion.Core.Alarms;
using PCMotion.Core.Clock;
using PCMotion.Core.Io;
using PCMotion.Core.Motion;
using PCMotion.Core.Stations;
using PCMotion.Simulation;
using Xunit;

public class StationContractTests
{
    sealed class ProbeStation : StepStationBase
    {
        public ProbeStation() : base(StationId.NgBelt, 1) { }
        public int Ticks;
        public void GotoFromTest(int lane, int step) { Goto(lane, step); }   // Goto 是 protected，测试要经它
        protected override void OnTick(StationContext ctx)
        {
            Ticks++;
            switch (Lanes[0].Step)
            {
                case 0: Goto(0, 10); break;
                case 10:
                    if (StepElapsed(ctx, 0, 200)) Goto(0, 20);
                    break;
            }
        }
    }

    static (ProbeStation s, StationContext ctx, VirtualClock c) New(int tickMs = 20)
    {
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(
            StationId.NgBelt, 0, c.Now, tickMs,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new ProbeStation();
        s.Init(ctx);
        return (s, ctx, c);
    }

    [Fact]
    public void Init_SetsLaneCount_AndZeroStep()
    {
        var (s, _, _) = New();
        Assert.Single(s.Lanes);
        Assert.Equal(0, s.Lanes[0].Step);
    }

    [Fact]
    public void StepElapsed_UsesTickCount_NotWallClock()
    {
        var (s, ctx, _) = New(20);
        // 200ms / 20ms = 10 ticks
        s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        for (int i = 0; i < 9; i++) s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        s.Tick(ctx);
        Assert.Equal(20, s.Lanes[0].Step);
    }

    [Fact]
    public void Goto_ResetsStepTimer()
    {
        var (s, ctx, _) = New(20);
        s.Tick(ctx);
        for (int i = 0; i < 5; i++) s.Tick(ctx);
        s.Lanes[0].Step = 0;   // 手动回到 0，模拟重新进入
        s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        for (int i = 0; i < 9; i++) s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
    }

    [Fact]
    public void TicksFor_IsAtLeastOne()
    {
        var (_, ctx, _) = New(20);
        Assert.Equal(1, ctx.TicksFor(1));
        Assert.Equal(10, ctx.TicksFor(200));
        Assert.Equal(100, ctx.TicksFor(2000));
    }

    [Fact]
    public void Lanes_AdvanceIndependently()
    {
        var s = new DualProbe();
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.LcdBelt1, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        s.Init(ctx);
        s.Lanes[0].Step = 10;
        s.Lanes[1].Step = 10;
        s.Tick(ctx);   // 注册步骤变更
        s.Tick(ctx);   // 20ms = 1 tick，lane0 到期；lane1 不在 DualProbe 的处理范围
        Assert.Equal(0, s.Lanes[0].Step);
        Assert.Equal(10, s.Lanes[1].Step);
    }

    sealed class DualProbe : StepStationBase
    {
        public DualProbe() : base(StationId.LcdBelt1, 2) { }
        protected override void OnTick(StationContext ctx)
        {
            if (StepElapsed(ctx, 0, 20)) Goto(0, 0);
        }
    }

    [Fact]
    public void RaiseAlarm_ReachesCenter()
    {
        var center = new AlarmCenter();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 7, TimeSpan.Zero, 20,
            bus, null, null, null, center, null);
        ctx.RaiseAlarm(AlarmCatalog.AxisPositionFailed, "定位失败", 1, 7, AXIS.PickY);
        Assert.True(center.HasActive);
        Assert.Equal(7, center.Records[0].Step);
        Assert.Equal(1, center.Records[0].Lane);
        Assert.Equal(250, center.Records[0].LegacyCode);   // 250 + (int)AXIS.PickY
    }

    [Fact]
    public void RaiseAlarm_AxisCodeWithoutAxis_Throws()
    {
        // 轴类报警不给轴就算不出遗留号，6xxx 在新 UI 里没有对照项，
        // 现场按 250 查历史会对不上——必须在开发期炸，不能静默记成 6004
        var center = new AlarmCenter();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 7, TimeSpan.Zero, 20,
            bus, null, null, null, center, null);
        Assert.Throws<ArgumentException>(
            () => ctx.RaiseAlarm(AlarmCatalog.AxisPositionFailed, "定位失败", 0, 7));
    }

    [Fact]
    public void Goto_SameStep_ResetsTimer()
    {
        // 同一步号重发 Goto 应当重新起算计时——对应遗留每次重试回原步号都调 Time1.Now()
        var (s, ctx, _) = New(20);
        s.Tick(ctx);
        for (int i = 0; i < 8; i++) s.Tick(ctx);
        s.GotoFromTest(0, 10);  // 步号不变，但重新起算
        for (int i = 0; i < 9; i++) s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        s.Tick(ctx);
        Assert.Equal(20, s.Lanes[0].Step);
    }

    sealed class DirectWriteProbe : StepStationBase
    {
        public DirectWriteProbe() : base(StationId.NgBelt, 1) { }
        protected override void OnTick(StationContext ctx)
        {
            if (Lanes[0].Step == 0) { Lanes[0].Step = 10; return; }
            if (Lanes[0].Step == 10 && StepElapsed(ctx, 0, 20)) Lanes[0].Step = 20;
        }
    }

    [Fact]
    public void Lanes_AdvancedByDirectWrite_StartsWithTimer()
    {
        // 子类直接写 Step 不走 Goto 时，Tick 开头的兜底必须在 OnTick 之前同步计时起点
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new DirectWriteProbe();
        s.Init(ctx);
        s.Tick(ctx);   // tick1: 0 -> 10
        s.Tick(ctx);   // tick2: 10, 未满 1 tick
        Assert.Equal(10, s.Lanes[0].Step);
        s.Tick(ctx);   // tick3: 满 1 tick -> 20
        Assert.Equal(20, s.Lanes[0].Step);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~StationContractTests" --nologo
```
Expected: 编译失败，`StepStationBase` 不存在。

- [ ] **Step 3: 实现日志四件套与 `LaneState`、`IStation`**

`LogLevel` 为枚举；`LogEntry` 为字段公开的简单类；`ILogSink` 单方法 `Write(LogEntry)`；`NullLogSink` 用 `static readonly ILogSink Instance = new NullLogSink()` 并让 `Write` 空实现。

`LaneState` 三个公开字段（`Step`、`StepEnteredTick`、`RetryCount`）。`IStation` 如 Interfaces 所述。

- [ ] **Step 4: 实现 `StationContext`**

构造参数：`StationId id, long tickCount, TimeSpan now, int tickMs, IIoBus io, IMotionSystem motion, IVisionSystem vision, IDeviceChannel device, AlarmCenter alarms, ILogSink log`（与 Interfaces 一致：**没有 lane 参数**，`StationContext` 是每工站一个，流道号由 `RaiseAlarm` 显式传入）。

`TicksFor` 用 `Math.Max(1, (int)Math.Round((double)ms / _tickMs))`。
`RaiseAlarm(AlarmCode code, string message, int lane, int step)` 构造 `AlarmRecord`（`Station = _id`、`Lane = lane`、`Step = step`、`At = Now`），交给 `AlarmCenter.Raise`。两个可选信息按以下规则填充，`motion`/`io` 为 null 时不得抛异常：

- **轴类报警必须给 `axis`**：`code.Category == AlarmCategory.Axis && !axis.HasValue` 时抛 `ArgumentException`（message 写明"轴类报警必须给出 axis，否则遗留号无法换算"）。轴类码 6001~6006 在新 UI 里没有对照项，静默记成 6004 会让现场按 250 查历史对不上。
- `AxisPositions`：`motion` 非 null 时按 `Enum.GetValues(typeof(AXIS))` 逐个 `GetPosition`；`motion` 为 null 时用 `new double[0]`。
- `InputSnapshot`：`io` 非 null 时按 `Enum.GetValues(typeof(INPUT))` 逐个 `Read` 复制（长度 = 180）；`io` 为 null 时用 `new bool[0]`。
- `LegacyCode`：轴类报警用 `LegacyAlarmCodes.AxisLegacy(...)` 换算；其余报警直接等于 `code.Value`。

`Log(string)` 把 `message` 包成 `LogEntry { At = Now, Level = Info, Station = _id, Message = message }` 交给 `_log.Write`；`_log` 为 null 时用 `NullLogSink.Instance`。

`RaiseAlarm` 的 `LegacyCode` 规则：`axis.HasValue ? AlarmCatalog.LegacyCodeOf(code, axis.Value) : code.Value`。`LegacyCodeOf` 对非轴类直接返回 `c.Value`（所以非轴类传不传 axis 都一样），对轴类走 `AxisLegacy` 换算；轴类的分支判断在 `AlarmCatalog` 内部（`AxisKindOf` 是 private，外部用不到）。

- [ ] **Step 5: 实现 `StepStationBase`**

构造函数接受 `StationId id, int laneCount` 并保存。`IStation.Init`：`Lanes = new LaneState[_laneCount]`，逐个 new；`_lastStep = new int[_laneCount]`；再调 `OnInit(ctx)`。`IStation.HomeReset`：每个 lane 的 `Step = 0`、`RetryCount = 0`、`StepEnteredTick = 0`、`_lastStep[i] = 0`、`_stationTicks = 0`，清空 `_waits`，`SetHomeDone(false)`，再调 `OnHomeReset(ctx)`。`IStation.Tick`：`_stationTicks++`，遍历 lane 若 `Step != _lastStep[i]` 则 `StepEnteredTick = _stationTicks`、`_lastStep[i] = Step`，再调 `OnTick(ctx)`。`Goto(lane, step)`：`Lanes[lane].Step = step; Lanes[lane].StepEnteredTick = _stationTicks; _lastStep[lane] = step;`。`IsHomeDone` 用私有 `bool _homeDone`，`SetHomeDone` 设置。`DisplayName => Id.ToString()`。

`WaitUntil` 用私有 `Dictionary<string, long> _waits` 记每个 key 的起始 `_stationTicks`；`HomeReset` 时清空（回原后旧等待不应跨生命周期存活）。

**测试要覆盖 `WaitUntil` 的两条路径**（它此前完全没有测试，而它是"等外部信号到达"的唯一正确写法）。在 `StationContractTests.cs` 里加：

```csharp
    sealed class WaitProbe : StepStationBase
    {
        public WaitProbe() : base(StationId.NgBelt, 1) { }
        public bool Satisfied;
        public bool Expired;
        protected override void OnTick(StationContext ctx)
        {
            if (Lanes[0].Step != 0) return;
            if (WaitUntil(ctx, "w", () => ctx.In(INPUT.启动), 100, out var timedOut))
            {
                Satisfied = true;
                Goto(0, 1);
            }
            else if (timedOut)
            {
                Expired = true;
                Goto(0, 2);
            }
        }
    }

    [Fact]
    public void WaitUntil_Succeeds_WhenConditionBecomesTrue()
    {
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new WaitProbe();
        s.Init(ctx);
        s.Tick(ctx);
        Assert.False(s.Satisfied);
        bus.SetInput(INPUT.启动, true);
        bus.BeginSnapshot();
        s.Tick(ctx);
        Assert.True(s.Satisfied);
        Assert.Equal(1, s.Lanes[0].Step);
    }

    [Fact]
    public void WaitUntil_TimesOut_AfterTicksNotWallClock()
    {
        // 100ms / 20ms = 5 ticks；时钟一次都不推进，靠工站自己的 tick 计数到期
        var c = new VirtualClock();
        var bus = new SimulatedIoBus(new WiringMap());
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            bus, null, null, null, new AlarmCenter(), null);
        var s = new WaitProbe();
        s.Init(ctx);
        for (int i = 0; i < 5; i++) s.Tick(ctx);
        Assert.False(s.Expired);
        s.Tick(ctx);
        Assert.True(s.Expired);
        Assert.Equal(2, s.Lanes[0].Step);
    }
```

- [ ] **Step 6: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~StationContractTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 12`

- [ ] **Step 7: 提交**

```powershell
git add src\PCMotion.Core\Logging src\PCMotion.Core\Stations tests\PCMotion.Core.Tests\StationContractTests.cs
git commit -m "feat: 工站契约与步进基类，步骤计时改为 tick 换算"
```

---

### Task 10: Tick 调度器

**Files:**
- Create: `src\PCMotion.Core\Scheduling\TickResult.cs`
- Create: `src\PCMotion.Core\Scheduling\TickScheduler.cs`
- Create: `src\PCMotion.Core\Machine\ISafetyEvaluator.cs`
- Create: `src\PCMotion.Core\Machine\SafetyResult.cs`
- Test: `tests\PCMotion.Core.Tests\SchedulerTests.cs`

**Interfaces:**
- Consumes: `IStation[]`、`IIoBus`、`IMotionSystem`、`IVisionSystem`、`IDeviceChannel`、`IClock`、`MachinePhaseMachine`、`AlarmCenter`、`ILogSink`
- 安全评估的**接口**在本任务建立、**实现**在 Task 12：`TickScheduler` 必须在 `BeginSnapshot()` 之后、判断 `EStopped` 之前调 `safety.Evaluate()`，这正是 spec 里 `safety.Evaluate → phase.Evaluate → 工站` 的顺序。若把 `SafetyEvaluator` 整个留到 Task 12，届时必须回头改调度器与它的全部测试，且 Task 15 的端到端场景根本跑不起来。
- Produces:
  - `TickResult`：`long Tick`、`TimeSpan Now`、`MachineState State`、`int StationsExecuted`、`bool FaultedMidTick`
  - `ISafetyEvaluator`：`SafetyResult Evaluate()`
  - `SafetyResult`（`readonly struct`）：`bool EmergencyActive`、`bool DoorOpen`、`bool ShouldPause`、`bool ShouldEStop`、`string Reason`；五个只读属性 + 五参构造
  - `TickScheduler`：
    - `TickScheduler(IStation[] stations, IIoBus io, IMotionSystem motion, IVisionSystem vision, IDeviceChannel device, IClock clock, MachinePhaseMachine machine, AlarmCenter alarms, int tickMs, ILogSink log = null, ISafetyEvaluator safety = null)`（`log` 为 null 时用 `NullLogSink.Instance`，测试无需传；`safety` 为 null 时跳过第 3 步）
    - `TickResult Tick()`（执行一个 tick 并返回结果）
    - `IReadOnlyDictionary<StationId, TimeSpan> MaxTickDuration`
    - `IReadOnlyList<string> StuckWarnings`
    - `int StuckThresholdTicks { get; set; }`（默认 500，即 20ms×500=10s 无步骤变化即告警）

**tick 顺序**（必须严格按此实现，顺序本身是设计的一部分）：
1. `_clock` 采样（`Now` 在整个 tick 内不变）
2. `io.BeginSnapshot()`（此后本 tick 内所有 `io.Read` 看到同一份输入镜像）
3. `safety?.Evaluate()` —— 安全评估**必须**在这之后，它读的正是本 tick 的快照；它可能改状态机（急停）、可能写安全输出。`safety` 为 null 时跳过
4. 若 `machine.Current == EStopped`：跳过第 5~10 步，`io.Commit()` 后**仍然推进时钟**再返回（时间必须继续走，否则急停期间的超时与回放全部失真）。**本 tick 不累积卡步计数**
5. **若 `alarms.HasActive` 且 `machine.Current != Faulted`**：本 tick 不执行任何工站，直接 `machine.TryTransition(Faulted)`、对所有工站调 `OnFault`、置 `FaultedMidTick = true`，跳到第 8 步。理由：报警可能在两次 `Tick()` 之间由界面、安全评估或外部通道置位，不能只靠「本 tick 内新产生」这一条沿检测。**本 tick 不累积卡步计数**
6. **执行门控**：只有 `machine.Current == Homing` 或 `== Running` 才遍历 `stations`（为每个工站新建 `StationContext` → 调 `station.Tick(ctx)` → 记录耗时）；其余状态一律不执行工站、`StationsExecuted = 0`，但第 8~11 步照做。`Ready` 是「已回原、待启动」，`Paused` 是「人工暂停」，`Faulted` 是「等复位」，`Idle` 是「未回原」——这四种状态下让工站继续跑，暂停与故障就形同虚设：门一开料照样流，只是界面显示"已暂停"。
7. 每个工站 Tick 后检查 `alarms.HasActive`：若为 true → 立即 `machine.TryTransition(Faulted)`、对所有工站调 `OnFault`、置 `FaultedMidTick = true`、**跳出循环**
8. `motion.Poll()`、`vision.Poll()`、`device.Poll()`
9. `io.Commit()`
10. 卡步检测（**仅当第 6 步完整跑完所有工站时才累积**）
11. `_clock.Advance(tickMs)`
12. 返回 `TickResult`

> **为什么卡步检测必须能停**：卡步判据是「步骤号连续 N 个 tick 没变」，而急停、故障、报警停机期间工站本来就不跑、步骤号当然不变。若这些 tick 也计入累积，任何一次 10 秒以上的停机都会在下一次启动瞬间喷出一堆假的「卡在 step X」。所以只有「本 tick 所有工站都真的执行了」才累积，停机 tick 一律冻结计数（不增也不减）。

> `TryTransition(Faulted)` 从 `Running` 与 `Paused` 合法；若当前是 `Homing` 或 `Ready` 而报警已存在，`TryTransition` 返回 false —— 此时**不改状态但仍停工站**，并把 `TickResult.FaultedMidTick` 置 true，让上层决定。不要为此放宽状态机的转换表。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\SchedulerTests.cs`：

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using PCMotion.Core.Alarms;
using PCMotion.Core.Io;
using PCMotion.Core.Machine;
using PCMotion.Core.Motion;
using PCMotion.Core.Scheduling;
using PCMotion.Core.Stations;
using PCMotion.Simulation;
using Xunit;

public class SchedulerTests
{
    sealed class RecordingStation : IStation
    {
        public List<string> Trace;
        public StationId Id { get; }
        public int LaneCount => 1;
        public string DisplayName => Id.ToString();
        public LaneState[] Lanes { get; } = new[] { new LaneState() };
        public bool IsHomeDone => true;
        public Action<StationContext> OnTickAction;
        public RecordingStation(StationId id, List<string> trace) { Id = id; Trace = trace; }
        public void Init(StationContext ctx) { }
        public void HomeReset(StationContext ctx) { }
        public void Tick(StationContext ctx) { Trace.Add(Id.ToString()); OnTickAction?.Invoke(ctx); }
        public void OnFault(StationContext ctx) { Trace.Add(Id + ":fault"); }
        public void OnResume(StationContext ctx) { }
    }

    static (TickScheduler s, List<string> trace, VirtualClock c, AlarmCenter a, MachinePhaseMachine m) New(params StationId[] ids)
    {
        var trace = new List<string>();
        var stations = ids.Select(i => (IStation)new RecordingStation(i, trace)).ToArray();
        var c = new VirtualClock();
        var a = new AlarmCenter();
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);   // 只有 Homing/Running 才跑工站，Idle 下什么都没发生
        var s = new TickScheduler(stations, new SimulatedIoBus(new WiringMap()),
            new SimulatedMotionSystem(c), new ScriptedVision(c), new ScriptedDeviceChannel(c),
            c, m, a, 20);
        return (s, trace, c, a, m);
    }

    [Fact]
    public void Stations_TickInDeclarationOrder()
    {
        var (s, trace, _, _, _) = New(StationId.Pick, StationId.NgBelt, StationId.InBelt);
        s.Tick();
        Assert.Equal(new[] { "Pick", "NgBelt", "InBelt" }, trace);
    }

    [Fact]
    public void Tick_AdvancesClockByTickPeriod()
    {
        var (s, _, c, _, _) = New(StationId.Pick);
        s.Tick();
        s.Tick();
        Assert.Equal(TimeSpan.FromMilliseconds(40), c.Now);
    }

    [Fact]
    public void AlarmMidTick_StopsRemainingStations()
    {
        var trace = new List<string>();
        var a = new AlarmCenter();
        var c = new VirtualClock();
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);   // Idle → Faulted 不在转换表，必须从 Running 起跑
        var s1 = new RecordingStation(StationId.Pick, trace)
        { OnTickAction = ctx => ctx.RaiseAlarm(AlarmCatalog.AxisPositionFailed, "boom", 0, 0, AXIS.PickY) };
        var s2 = new RecordingStation(StationId.NgBelt, trace);
        var sch = new TickScheduler(new IStation[] { s1, s2 },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, a, 20);

        var r = sch.Tick();

        Assert.True(r.FaultedMidTick);
        Assert.Equal(MachineState.Faulted, m.Current);
        Assert.DoesNotContain("NgBelt", trace);
        Assert.Contains("Pick:fault", trace);
        Assert.Contains("NgBelt:fault", trace);
    }

    [Fact]
    public void EStopped_SkipsAllStations()
    {
        var (s, trace, _, _, m) = New(StationId.Pick, StationId.NgBelt);
        m.ForceEmergencyStop();
        var r = s.Tick();
        Assert.Empty(trace);
        Assert.Equal(0, r.StationsExecuted);
        Assert.Equal(MachineState.EStopped, r.State);
    }

    [Fact]
    public void Tick_RecordsMaxDurationPerStation()
    {
        var (s, _, _, _, _) = New(StationId.Pick);
        s.Tick();
        Assert.True(s.MaxTickDuration.ContainsKey(StationId.Pick));
    }

    [Fact]
    public void StuckStation_IsWarned_OnlyAfterThreshold()
    {
        var trace = new List<string>();
        var c = new VirtualClock();
        var st = new RecordingStation(StationId.Pick, trace);  // Step 永不变化
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        var sch = new TickScheduler(new IStation[] { st },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };
        for (int i = 0; i < 5; i++) sch.Tick();
        Assert.Empty(sch.StuckWarnings);      // 首次观测计 1，连续 5 次尚未「超过 5」
        sch.Tick();
        Assert.NotEmpty(sch.StuckWarnings);   // 连续 6 次
    }

    [Fact]
    public void EStopped_DoesNotAccumulateStuckTicks()
    {
        // 急停期间工站不跑、步骤号当然不变。若照样累积，一次十秒停机就会在下次
        // 启动瞬间喷出一堆假的「卡在 step」。停机 tick 必须冻结计数。
        var trace = new List<string>();
        var c = new VirtualClock();
        var st = new RecordingStation(StationId.Pick, trace);
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        var sch = new TickScheduler(new IStation[] { st },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };

        sch.Tick();                                   // 计数 1
        m.ForceEmergencyStop();
        for (int i = 0; i < 20; i++) sch.Tick();       // 全部冻结
        Assert.Empty(sch.StuckWarnings);

        m.EmergencyReleased = true;
        m.TryTransition(MachineState.Idle, out _);
        for (int i = 0; i < 4; i++) sch.Tick();        // 计数回到 5，仍不超阈值
        Assert.Empty(sch.StuckWarnings);
    }

    [Fact]
    public void StuckWarning_IsRecordedOncePerStep()
    {
        // 去重键必须是 (站, 流道, step)。拿带动态计数的消息串当键等于没去重：
        // StuckWarnings 每拍长一条，跑一天就是几十万条。
        var trace = new List<string>();
        var c = new VirtualClock();
        var st = new RecordingStation(StationId.Pick, trace);
        var m = new MachinePhaseMachine();
        m.TryTransition(MachineState.Homing, out _);
        var sch = new TickScheduler(new IStation[] { st },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };

        for (int i = 0; i < 40; i++) sch.Tick();
        Assert.Single(sch.StuckWarnings);
    }

    sealed class SnapshotProbeSafety : ISafetyEvaluator
    {
        readonly IIoBus _io;
        public bool SawEmergency;
        public SnapshotProbeSafety(IIoBus io) { _io = io; }
        public SafetyResult Evaluate()
        {
            SawEmergency = _io.Read(INPUT.急停);
            return new SafetyResult(false, false, false, false, null);
        }
    }

    [Fact]
    public void Safety_SeesThisTicksSnapshot_NotThePreviousOne()
    {
        // 安全评估必须排在 BeginSnapshot 之后，它判断的是"这一拍"的急停状态。
        // 挪到前面，它读到的就是上一拍的镜像，急停整体晚一拍才生效。
        var c = new VirtualClock();
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        io.BeginSnapshot();                        // 上一拍：急停正常
        var probe = new SnapshotProbeSafety(io);
        var sch = new TickScheduler(new IStation[0], io, new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c,
            new MachinePhaseMachine(), new AlarmCenter(), 20, null, probe);

        io.SetInput(INPUT.急停, false);             // 本拍：急停断开
        sch.Tick();

        Assert.False(probe.SawEmergency);           // 必须看到本拍快照
    }

    [Fact]
    public void TickResult_ReportsCountAndState()
    {
        var (s, _, _, _, m) = New(StationId.Pick, StationId.NgBelt);   // New 里已转到 Homing
        var r = s.Tick();
        Assert.Equal(2, r.StationsExecuted);
        Assert.Equal(MachineState.Homing, r.State);
        Assert.False(r.FaultedMidTick);
    }

    [Theory]
    [InlineData(MachineState.Idle)]
    [InlineData(MachineState.Ready)]
    [InlineData(MachineState.Paused)]
    [InlineData(MachineState.Faulted)]
    public void NonHomingAndRunning_DoNotTickStations(MachineState state)
    {
        // Ready 待启动、Paused 人工暂停、Faulted 等复位、Idle 未回原。
        // 这四种状态下跑工站，暂停与故障就形同虚设：门一开料照样流，界面却显示已暂停。
        var trace = new List<string>();
        var c = new VirtualClock();
        var m = new MachinePhaseMachine();
        AdvanceTo(m, state);
        Assert.Equal(state, m.Current);
        var s = new TickScheduler(new IStation[] { new RecordingStation(StationId.Pick, trace), new RecordingStation(StationId.NgBelt, trace) },
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20)
        { StuckThresholdTicks = 5 };

        var r0 = s.Tick();
        for (int i = 0; i < 39; i++) s.Tick();

        Assert.Empty(trace);
        Assert.Empty(s.StuckWarnings);   // 停机期间步骤号当然不变，卡步计数必须冻结
        Assert.Equal(0, r0.StationsExecuted);
        Assert.Equal(state, r0.State);
    }

    [Fact]
    public void DuplicateStationId_IsRejected()
    {
        // 两站同名时 _maxTickDuration 与 _laneTracking 会互相覆盖，症状是"某站永远不卡步"或"某站耗时忽大忽小"，
        // 排查时几乎不可能联想到构造参数。构造期就拒绝。
        var c = new VirtualClock();
        var trace = new List<string>();
        var stations = new IStation[] { new RecordingStation(StationId.Pick, trace), new RecordingStation(StationId.Pick, trace) };
        var m = new MachinePhaseMachine();
        Assert.Throws<ArgumentException>(() => new TickScheduler(stations,
            new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
            new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20));
    }

    static void AdvanceTo(MachinePhaseMachine m, MachineState target)
    {
        if (target == MachineState.Idle) return;
        Assert.True(m.TryTransition(MachineState.Homing, out _));
        if (target == MachineState.Homing) return;
        if (target == MachineState.Faulted) { Assert.True(m.TryTransition(MachineState.Faulted, out _)); return; }
        Assert.True(m.TryTransition(MachineState.Ready, out _));
        if (target == MachineState.Ready) return;
        Assert.True(m.TryTransition(MachineState.Running, out _));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~SchedulerTests" --nologo
```
Expected: 编译失败，`TickScheduler` 不存在。

- [ ] **Step 3: 实现 `TickResult` 与安全接口**

`TickResult` 五个只读属性，构造时赋值。

`ISafetyEvaluator` 单方法 `SafetyResult Evaluate()`；`SafetyResult` 为 `readonly struct`，五个只读属性 + 五参构造。这两个类型在 Core、不含任何实现——真正的 `SafetyEvaluator` 在 Task 12。

- [ ] **Step 4: 实现 `TickScheduler`**

严格按 Interfaces 里的 9 步顺序。要点：
- 每 tick 为每个工站新建一个 `StationContext`（`new StationContext(station.Id, tick, now, tickMs, io, motion, vision, device, alarms, log)`）。`StationContext` 是无状态的轻量服务入口，流道状态在工站自己身上，因此新建不会丢状态。
- `MaxTickDuration` 用 `Stopwatch` 测每个工站耗时，保留最大值。
- 卡步检测：为每个工站的每条流道记录 `(lastStep, unchangedTicks)`。**首次观测计 1**（第一个 tick 就走「未见过的 step」分支），之后同 step 每 tick +1、step 变化即重置为 1。`unchangedTicks > StuckThresholdTicks` 时往 `StuckWarnings` 加一条 `"NgBelt lane0 卡在 step 140 已 500 tick"`（**去重键是 `(站, 流道, step)` 三元组，不能拿消息串当键**——消息里带"已 N tick"这类动态计数，每 tick 都不一样，拿它当键等于完全不去重，`StuckWarnings` 会每拍长一条）。**停机 tick 冻结**：`EStopped` 分支与「报警已存在」分支都在卡步检测之前就返回/跳过，`FaultedMidTick` 的 tick 也不累积。
- 构造校验：`stations == null` 抛 `ArgumentNullException`；`tickMs <= 0` 抛 `ArgumentOutOfRangeException`；**`stations` 里 `Id` 重复抛 `ArgumentException`** —— `_maxTickDuration` 与 `_laneTracking` 都以 `StationId` 为键，两站同名会静默互相覆盖（最大值取错、卡步计数串台），而这种错误只会在跑起来很久之后以"警告莫名其妙"的形式暴露。
- 安全评估：第 3 步 `if (_safety != null) _safety.Evaluate();`。**不要**在这里 `try/catch` 吞异常——安全评估失败必须让整台机器停下来，而不是静默继续跑工站。
- 时钟推进：`Tick()` 末尾 `_clock.Advance(TimeSpan.FromMilliseconds(_tickMs))`。
- `MaxTickDuration` 用 `Stopwatch` 测。这是**性能观测**，不参与任何业务判断，也不影响 tick 顺序与回放；`Stopwatch` 在这一处出现是墙钟隔离原则的明确例外（虚拟时钟下测出的耗时接近 0，测试只断言键存在）。

- [ ] **Step 5: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~SchedulerTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 15`（11 个 `[Fact]`，其中门控那条是 `[Theory]` 展开 4 例）

- [ ] **Step 6: 提交**

```powershell
git add src\PCMotion.Core\Scheduling tests\PCMotion.Core.Tests\SchedulerTests.cs
git commit -m "feat: 确定性 tick 调度器，报警即停本 tick 并记录卡步"
```

---

### Task 11: 工站注册表

**Files:**
- Create: `src\PCMotion.Core\Stations\StationDescriptor.cs`
- Create: `src\PCMotion.Core\Stations\StationRegistry.cs`
- Test: `tests\PCMotion.Core.Tests\RegistryTests.cs`

**Interfaces:**
- Consumes: `StationId`
- Produces:
  - `StationDescriptor`：`StationId Id`、`string DisplayName`、`int Lanes`、`StationDescriptor(StationId, string, int)`
  - `StationRegistry`：`static IReadOnlyList<StationDescriptor> All`、`static int TotalInstances`、`static string ModuleName(StationId, int lane)`（返回 `"1轨道LCD测试皮带1"` 或 `"取料移栽"`）

**注册内容**（顺序即执行顺序，来自遗留反射顺序的权威记录，见 Spec §4.9）：

| Id | DisplayName | Lanes |
|---|---|---|
| `Pick` | 取料移栽 | 1 |
| `NgBelt` | NG皮带 | 1 |
| `InBelt` | 进料皮带 | 2 |
| `CodeBelt` | 扫码皮带 | 2 |
| `LcdBelt1` | LCD测试皮带1 | 2 |
| `LcdBelt2` | LCD测试皮带2 | 2 |
| `BlackBelt` | 黑卡测试皮带 | 2 |
| `BlackBuf` | 黑卡测试皮带缓存 | 2 |
| `CamBelt` | Cam测试皮带 | 2 |
| `CamBuf` | Cam测试皮带缓存 | 2 |
| `LightBelt` | 白卡测试皮带 | 2 |
| `LightBuf` | 白卡测试皮带缓存 | 2 |
| `OutBelt` | 出料皮带 | 2 |
| `AdbInit` | ADB初始化 | 2 |

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\RegistryTests.cs`：

```csharp
using System;
using System.Linq;
using PCMotion.Core.Stations;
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
    public void ModuleName_SingleLane_IsPlain()
        => Assert.Equal("取料移栽", StationRegistry.ModuleName(StationId.Pick, 0));

    [Fact]
    public void ModuleName_DualLane_HasLanePrefix()
    {
        Assert.Equal("1轨道LCD测试皮带1", StationRegistry.ModuleName(StationId.LcdBelt1, 0));
        Assert.Equal("2轨道LCD测试皮带1", StationRegistry.ModuleName(StationId.LcdBelt1, 1));
    }

    [Fact]
    public void All_CoversEveryStationId()
    {
        // 注册表是执行顺序的唯一权威。往后加一个工站却忘了登记，它就会静默不跑——
        // 没有任何报警、没有任何日志，只是那条流道永远不动。
        Assert.Equal(Enum.GetValues(typeof(StationId)).Length, StationRegistry.All.Count);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~RegistryTests" --nologo
```
Expected: 编译失败，`StationRegistry` 不存在。

- [ ] **Step 3: 实现 `StationDescriptor` 与 `StationRegistry`**

`StationRegistry.All` 为静态只读数组，顺序如上表。`TotalInstances` = `All.Sum(d => d.Lanes)`。`ModuleName`：`Lanes == 1` 返回 `DisplayName`，否则返回 `$"{lane + 1}轨道{DisplayName}"`；`lane` 越界抛 `ArgumentOutOfRangeException`（与 `StepStationBase` 的流道校验一致，这一处异常类型退化不影响正确性，测试不锁）。

`StationDescriptor.DisplayName` 是**配置事实**（这一站叫什么、几条流道），`IStation.DisplayName` 是**实现自报**。两者将来必然重复，不在本任务解决：`StepStationBase.DisplayName` 这一版就返回枚举名，中文名与注册表的一致性由真实工站实现时统一，Task 14 的假站不碰它。

- [ ] **Step 4: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~RegistryTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 8`

- [ ] **Step 5: 提交**

```powershell
git add src\PCMotion.Core\Stations\StationDescriptor.cs src\PCMotion.Core\Stations\StationRegistry.cs tests\PCMotion.Core.Tests\RegistryTests.cs
git commit -m "feat: 显式工站注册表取代反射，顺序与双流道实例数固定"
```

---

### Task 12: 安全评估与安全输出

**Files:**
- Create: `src\PCMotion.Core\Machine\SafetyEvaluator.cs`
- Create: `src\PCMotion.Core\Alarms\SafeOutputs.cs`
- Test: `tests\PCMotion.Core.Tests\SafetyTests.cs`

**Interfaces:**
- Consumes: `IIoBus`、`INPUT`、`OUTPUT`、`MachinePhaseMachine`、`IClock`、`ILogSink`
- Produces:
  - `SafetyEvaluator`：**实现 Task 10 已定义的 `Machine.ISafetyEvaluator`**，本任务不重复定义接口与 `SafetyResult`，只加 `: ISafetyEvaluator`
  - `SafetyEvaluator(IIoBus io, IMotionSystem motion, MachinePhaseMachine machine, IClock clock, ILogSink log = null)`、`SafetyResult Evaluate()`（`motion` 可空，单测不必造一套运动系统）
    - **不接 `AlarmCenter`**：安全门只记日志不报警（B5），急停走 `EStopped` 而不是 `Faulted`，两者都不进报警中心。留着参数就是留一个永不使用的依赖。
    - **要接 `IClock`**：`LogEntry.At` 是 `TimeSpan`，不填就只能恒为 `TimeSpan.Zero`，等到接上真实日志落盘或界面时，同一秒里几十条日志没法排序。`Evaluate()` 无参（Task 10 定的接口），时钟只能由构造注入。
  - `SafeOutputs`：`static IReadOnlyList<OUTPUT> All`、`static void TurnOffAll(IIoBus)`（**只 `Write(o, false)`，不 `Commit`**——提交由调度器在 tick 第 9 步统一做，否则安全评估会在工站读到一半时把输出镜像换掉）

**安全规则**：
- `INPUT.急停` 为 `false`（断开）→ `EmergencyActive = true`、`ShouldEStop = true`，**先无条件 `machine.EmergencyReleased = false`**，再调 `machine.ForceEmergencyStop()`、`motion?.EmergencyStop()`，并 `SafeOutputs.TurnOffAll(io)`。**轴必须在软件层也停下**：状态机说"急停"、轴还在走，是最坏的一种不一致，而且恰恰发生在最不该发生的时候。
  - **为什么要自己清零 `EmergencyReleased`**：`ForceEmergencyStop()` 对已经是 `EStopped` 的状态直接 `return`（Task 4 的幂等设计），不会碰 `EmergencyReleased`。于是「按下急停 → 松开（`EmergencyReleased = true`）→ 再按下」这一串之后，`EmergencyReleased` 仍停在 `true`，第二次急停按住期间就能转 `Idle`。`Evaluate` 每 tick 都跑，清零写在这里才盖得住每一次急停，而不是只盖第一次。
  - 急停的日志按沿写（`_prevEmergency` 从 false 变 true 那一次记 `LogLevel.Error`「急停断开」），不每 tick 刷。
- `INPUT.前安全门` 为 `false` → `DoorOpen = true`、`ShouldPause = true`。若当前是 `Running` → 转 `Paused`；**不产生报警记录**（B5），只写一条 `LogLevel.Warn` 日志。
  - **安全门只暂停，不关安全输出**。门开时人就在机器旁边，把夹紧气缸断电磁阀松脱、把料掉下来，比让它保持夹持更危险；要断电的是急停。遗留也是这个行为：`SafeSenser()` 返回 false 只让 `AutoRun=false`（工站不推进），输出保持原样。真正的"关输出"动作在人工 `Pause()`（Task 15 的 `ScenarioRunner`）里，那是操作员主动要求停机。
- 急停恢复（`INPUT.急停` 变 true 且此前 `EmergencyActive`）→ 置 `machine.EmergencyReleased = true`，**不自动恢复状态**。

**幂等是硬要求**：`Evaluate()` 每 tick 都被调用，同一条件会连续成立几十上百个 tick。已经 `EStopped` 时再急停、已经 `Paused` 时再开安全门，都必须**不重复转换、不重复打日志、不重复触发状态事件**（`ForceEmergencyStop` 自身对 `EStopped` 幂等，`TryTransition` 对非法转换返回 false，你要做的是在这些 false 上安静地什么都不做）。安全门的 `LogLevel.Warn` 只在 `Running → Paused` 真正发生的那一次写。

**沿检测的状态**：`_prevEmergency`（上一次 `Evaluate` 时急停是否断开）与 `_prevDoorOpen`。两者构造时初始化为 `false`。`Evaluate` 末尾更新。

`SafeOutputs.All` 初始内容（后续按遗留 `PauseStop` 标志补全）：

```csharp
OUTPUT.启动按钮灯,
OUTPUT.NG皮带启动,
OUTPUT.LCD测试1_1光源开启,
OUTPUT.LCD测试2_1光源开启
```

> 实现时先确认这四个名称存在于生成的 `OUTPUT` 枚举中；若名称不符，用 `Select-String` 在 `src\PCMotion.Core\Io\OUTPUT.cs` 里找实际名称替换。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\SafetyTests.cs`：

```csharp
using System;
using PCMotion.Core.Alarms;
using PCMotion.Core.Io;
using PCMotion.Core.Machine;
using PCMotion.Simulation;
using Xunit;

public class SafetyTests
{
    static (SafetyEvaluator s, SimulatedIoBus io, MachinePhaseMachine m, AlarmCenter a) New()
    {
        var io = new SimulatedIoBus(new WiringMap());
        io.SetInput(INPUT.急停, true);
        io.SetInput(INPUT.前安全门, true);
        io.BeginSnapshot();
        var m = new MachinePhaseMachine();
        var a = new AlarmCenter();
        var c = new VirtualClock();
        var motion = new SimulatedMotionSystem(c);
        return (new SafetyEvaluator(io, motion, m, c), io, m, a);
    }

    static SafetyResult Eval(SafetyEvaluator s, SimulatedIoBus io)
    {
        io.BeginSnapshot();   // Evaluate 只读快照；每 tick 由调度器负责刷新
        return s.Evaluate();
    }

    [Fact]
    public void AllSafe_NothingHappens()
    {
        var (s, io, m, _) = New();
        m.TryTransition(MachineState.Homing, out _);
        var r = Eval(s, io);
        Assert.False(r.ShouldEStop);
        Assert.False(r.ShouldPause);
        Assert.Equal(MachineState.Homing, m.Current);
    }

    [Fact]
    public void EmergencyStop_ForcesEStopped()
    {
        var (s, io, m, _) = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
        io.SetInput(INPUT.急停, false);
        var r = Eval(s, io);
        Assert.True(r.ShouldEStop);
        Assert.Equal(MachineState.EStopped, m.Current);
    }

    [Fact]
    public void DoorOpen_WhileRunning_PausesWithoutAlarm()
    {
        var (s, io, m, a) = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
        io.SetInput(INPUT.前安全门, false);
        var r = Eval(s, io);
        Assert.True(r.ShouldPause);
        Assert.Equal(MachineState.Paused, m.Current);
        Assert.False(a.HasActive);
    }

    [Fact]
    public void EmergencyRelease_SetsFlag_ButDoesNotResume()
    {
        var (s, io, m, _) = New();
        m.ForceEmergencyStop();
        io.SetInput(INPUT.急停, false); Eval(s, io);
        io.SetInput(INPUT.急停, true);  Eval(s, io);
        Assert.True(m.EmergencyReleased);
        Assert.Equal(MachineState.EStopped, m.Current);
    }

    [Fact]
    public void RepeatedEmergency_WhileHeld_KeepsReleasedFalse()
    {
        // 第一次急停松开后 EmergencyReleased = true；第二次急停按住期间若不清零，
        // 操作员可以在急停还没松开时就把整机拉回 Idle —— 安全逻辑失效最典型的形态。
        var (s, io, m, _) = New();
        io.SetInput(INPUT.急停, false); Eval(s, io);      // 第一次急停
        io.SetInput(INPUT.急停, true);  Eval(s, io);      // 松开
        Assert.True(m.EmergencyReleased);
        io.SetInput(INPUT.急停, false); Eval(s, io);      // 第二次急停，仍按住
        Assert.False(m.EmergencyReleased);
        Assert.False(m.TryTransition(MachineState.Idle, out _));
    }

    [Fact]
    public void SafeOutputs_TurnOffAll()
    {
        var io = new SimulatedIoBus(new WiringMap());
        foreach (var o in SafeOutputs.All) io.Write(o, true);
        io.Commit();
        SafeOutputs.TurnOffAll(io);   // 只写不提交
        io.Commit();                  // 由调度器在 tick 末尾做的这一步
        foreach (var o in SafeOutputs.All) Assert.False(io.ReadOutput(o));
    }

    [Fact]
    public void EmergencyStop_TurnsOffSafeOutputs()
    {
        var (s, io, m, _) = New();
        m.TryTransition(MachineState.Homing, out _);
        m.TryTransition(MachineState.Ready, out _);
        m.TryTransition(MachineState.Running, out _);
        foreach (var o in SafeOutputs.All) io.Write(o, true);
        io.Commit();

        io.SetInput(INPUT.急停, false);
        Eval(s, io);
        io.Commit();                  // Evaluate 只写，提交归调度器

        foreach (var o in SafeOutputs.All) Assert.False(io.ReadOutput(o));
    }

    [Fact]
    public void SafeOutputs_IsNotEmpty()
        => Assert.NotEmpty(SafeOutputs.All);
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~SafetyTests" --nologo
```
Expected: 编译失败，`SafetyEvaluator` 不存在。

- [ ] **Step 3: 实现 `SafetyResult` 与 `SafetyEvaluator`**

`Evaluate()` 按 Safety 规则执行，内部保留 `_prevEmergency` 用于检测释放沿。注意 `Evaluate` 读的是 `io.Read`，因此调用方必须先 `BeginSnapshot()`。

- [ ] **Step 4: 实现 `SafeOutputs`**

`All` 为静态只读数组。`TurnOffAll` 遍历写 `false` 并 `Commit()`。

- [ ] **Step 5: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~SafetyTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 8`

- [ ] **Step 6: 提交**

```powershell
git add src\PCMotion.Core\Machine\SafetyEvaluator.cs src\PCMotion.Core\Alarms\SafeOutputs.cs tests\PCMotion.Core.Tests\SafetyTests.cs
git commit -m "feat: 安全评估与集中安全输出集，安全门暂停不产生报警"
```

---

### Task 13: Tick 记录与回放

**Files:**
- Create: `src\PCMotion.Simulation\TickRecorder.cs`
- Create: `src\PCMotion.Simulation\ReplayPlayer.cs`
- Test: `tests\PCMotion.Core.Tests\ReplayTests.cs`

**Interfaces:**
- Consumes: `TickResult`、`StationId`
- Produces:
  - `TickRecord`：`long Tick`、`TimeSpan Now`、`string State`、`int[] Steps`（按工站**添加顺序** × 流道展平，不是按 `StationId` 排序）、`bool[] Inputs`、`bool[] Outputs`、`string[] Alarms`（**存遗留报警码的数字串**，如 `"3004"`；不存消息文本）
  - `TickRecorder`：`void Capture(long tick, TimeSpan now, string state, int[] steps, bool[] inputs, bool[] outputs, string[] alarms)`、`IReadOnlyList<TickRecord> Records`、`string ToJsonLines()`、`static TickRecorder FromJsonLines(string)`
  - `ReplayPlayer`：`ReplayPlayer(IReadOnlyList<TickRecord>)`、`IReadOnlyList<TickRecord> Records`、`bool Matches(ReplayPlayer other)`（逐 tick 比较 `Tick`/`State`/`Steps`/`Inputs`/`Outputs`/`Alarms`；**不比较 `Now`**）

**JSON 格式**（每行一条，便于 `git diff` 与文本比对）：
```json
{"tick":0,"now":0,"state":"Running","steps":[0,0],"inputs":[true,false],"outputs":[false,false],"alarms":[]}
```
用 `System.Text.Json`（net48 需 NuGet 包）或手写字符串拼接。**选择手写拼接**，避免为仿真层引入额外包依赖，且格式完全可控。

三条格式硬约束，每条都有对应的测试在锁：

- `now` 用**总毫秒整数**，不用 `hh:mm:ss.fff`：`TimeSpan` 的 `hh` 分量只有 0~23，虚拟时钟跑过 24 小时后会静默回绕，两条不同的记录会给出相同的 `now`。
- `alarms` 存**遗留报警码**（`"3004"`），不存消息文本：手写拼接不转义引号与反斜杠，而消息是中文、将来可能带引号，一条消息就能把整行 JSON 弄坏；比对语义上也不必比文本。
- 行分隔一律 `'\n'`，**不要用 `StringBuilder.AppendLine()`**（它在 Windows 给 `\r\n`、Linux 给 `\n`，同一份录制文件在两台机器上 diff 不同）。`FromJsonLines` 用 `Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)` 容错。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\ReplayTests.cs`：

```csharp
using System;
using PCMotion.Simulation;
using Xunit;

public class ReplayTests
{
    static TickRecorder Sample()
    {
        var r = new TickRecorder();
        r.Capture(0, TimeSpan.Zero, "Running", new[] { 10, 20 }, new[] { true, false }, new[] { false, true }, new string[0]);
        r.Capture(1, TimeSpan.FromMilliseconds(20), "Running", new[] { 10, 30 }, new[] { true, false }, new[] { false, true }, new string[0]);
        return r;
    }

    [Fact]
    public void CapturesAllTicks()
        => Assert.Equal(2, Sample().Records.Count);

    [Fact]
    public void JsonRoundTrip_PreservesEverything()
    {
        var a = Sample();
        var b = TickRecorder.FromJsonLines(a.ToJsonLines());
        Assert.True(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void Matches_DetectsStepDifference()
    {
        var a = Sample();
        var b = new TickRecorder();
        b.Capture(0, TimeSpan.Zero, "Running", new[] { 10, 99 }, new[] { true, false }, new[] { false, true }, new string[0]);
        Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void Matches_DetectsInputDifference()
    {
        var a = Sample();
        var b = new TickRecorder();
        b.Capture(0, TimeSpan.Zero, "Running", new[] { 10, 20 }, new[] { false, false }, new[] { false, true }, new string[0]);
        Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void Matches_DetectsStateDifference()
    {
        var a = Sample();
        var b = new TickRecorder();
        b.Capture(0, TimeSpan.Zero, "Paused", new[] { 10, 20 }, new[] { true, false }, new[] { false, true }, new string[0]);
        Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void Matches_DetectsAlarmDifference()
    {
        var a = Sample();
        var b = new TickRecorder();
        b.Capture(0, TimeSpan.Zero, "Running", new[] { 10, 20 }, new[] { true, false }, new[] { false, true }, new[] { "3004" });
        Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
    }

    [Fact]
    public void JsonRoundTrip_PreservesNow()
    {
        // Matches 不比 Now（它由 tick 决定），所以 Now 的序列化只能靠这条锁
        var a = Sample();
        var b = TickRecorder.FromJsonLines(a.ToJsonLines());
        Assert.Equal(TimeSpan.FromMilliseconds(20), b.Records[1].Now);
    }

    [Fact]
    public void JsonLine_IsSingleLinePerTick()
    {
        var lines = Sample().ToJsonLines().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("{\"tick\":0,", lines[0]);
    }

    [Fact]
    public void JsonLine_UsesBareLineFeed()
    {
        // 用 AppendLine 会在 Windows 上产出 \r\n，同一份录制在两台机器上 diff 不同
        Assert.DoesNotContain('\r', Sample().ToJsonLines());
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~ReplayTests" --nologo
```
Expected: 编译失败，`TickRecorder` 不存在。

- [ ] **Step 3: 实现 `TickRecord` 与 `TickRecorder`**

`ToJsonLines` 用 `StringBuilder` 手工拼 JSON，行间 `sb.Append('\n')`；布尔数组输出 `[true,false]`；`now` 输出 `(long)Now.TotalMilliseconds`，解析用 `TimeSpan.FromMilliseconds`。`FromJsonLines` 用正则或简单字符串切分解析（不引入 JSON 库），必须能解析自己产出的每一行——往返测试是唯一防线。

- [ ] **Step 4: 实现 `ReplayPlayer`**

`Matches` 比较记录条数与每条记录的 `Tick`/`State`/`Steps`/`Inputs`/`Outputs`/`Alarms`。`State` 必须比：两条运行的步骤与 IO 完全一致、但一个在 `Running` 一个在 `Paused`，是真实差异。`Now` 不比：它由 `tick × tickMs` 唯一决定，比它等于重复比 `Tick`。回放器每次进站必须先调 `station.Tick(ctx)`（走 `OnFault` 的站则是 `OnFault(ctx)`）再读 `Lanes`/比对 —— `StepStationBase` 把 ctx 暂存在私有字段供 `RaiseAlarm` 取 `Now`、`LegacyCode`、`InputSnapshot`，不先调 `Tick` 拿到的是上一拍的上下文（或 `null` 抛 `InvalidOperationException`）。

- [ ] **Step 5: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~ReplayTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 15`（11 个 `[Fact]`，其中门控那条是 `[Theory]` 展开 4 例）

- [ ] **Step 6: 提交**

```powershell
git add src\PCMotion.Simulation\TickRecorder.cs src\PCMotion.Simulation\ReplayPlayer.cs tests\PCMotion.Core.Tests\ReplayTests.cs
git commit -m "feat: 逐 tick 记录与回放比对，格式为每行一条 JSON"
```

---

### Task 14: 假工站与可扩展性

**Files:**
- Create: `src\PCMotion.Simulation\DummyStation.cs`
- Test: `tests\PCMotion.Core.Tests\DummyStationTests.cs`

> `StepStationBase.DisplayName` 当前返回 `_id.ToString()`（枚举名）且非虚。假站不需要中文名，**不要**为它改基类、也不要覆写——`DisplayName` 的中文名一致性是真实工站实现（后续里程碑）的事，Task 11 的注册表已保证每个 `StationId` 都有登记。

**Interfaces:**
- Consumes: `StepStationBase`、`StationContext`
- Produces: `DummyStation : StepStationBase`
  - `DummyStation(StationId id, int lanes, INPUT trigger, OUTPUT response)`
  - 步骤（每条流道各自独立走）：
    | Step | 动作 |
    |---|---|
    | 0 | `In(trigger)` 为 true 则 `Goto(lane, 10)` |
    | 10 | `Out(response, true)` 然后 `Goto(lane, 20)` |
    | 20 | `StepElapsed(ctx, lane, 200)` 为 true 则 `Goto(lane, 30)` |
    | 30 | `Out(response, false)` 然后 `Goto(lane, 40)` |
    | 40 | 完成，停在此步 |
  - `IsHomeDone` 在 `HomeReset` 后立即为 true（假站无需回原）

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\DummyStationTests.cs`：

```csharp
using System;
using PCMotion.Core.Alarms;
using PCMotion.Core.Io;
using PCMotion.Core.Stations;
using PCMotion.Simulation;
using Xunit;

public class DummyStationTests
{
    static (DummyStation s, StationContext ctx, SimulatedIoBus io, VirtualClock c) New()
    {
        var io = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
            io, null, null, null, new AlarmCenter(), null);
        var s = new DummyStation(StationId.NgBelt, 1, INPUT.启动, OUTPUT.启动按钮灯);
        s.Init(ctx);
        return (s, ctx, io, c);
    }

    [Fact]
    public void HomeDone_IsTrueAfterReset()
    {
        var (s, ctx, _, _) = New();
        s.HomeReset(ctx);
        Assert.True(s.IsHomeDone);
    }

    [Fact]
    public void WaitsForTrigger_BeforeResponding()
    {
        var (s, ctx, io, _) = New();
        s.HomeReset(ctx);
        io.SetInput(INPUT.启动, false);
        io.BeginSnapshot();
        s.Tick(ctx);
        Assert.Equal(0, s.Lanes[0].Step);
        Assert.False(io.ReadOutput(OUTPUT.启动按钮灯));
    }

    [Fact]
    public void FullSequence_RespondsThenClears()
    {
        var (s, ctx, io, c) = New();
        s.HomeReset(ctx);
        io.SetInput(INPUT.启动, true);
        io.BeginSnapshot();
        s.Tick(ctx);                       // 0 -> 10
        Assert.Equal(10, s.Lanes[0].Step);

        io.BeginSnapshot(); s.Tick(ctx);   // 10：写输出并转 20
        io.Commit();
        Assert.True(io.ReadOutput(OUTPUT.启动按钮灯));
        Assert.Equal(20, s.Lanes[0].Step);

        for (int i = 0; i < 9; i++) { c.Advance(TimeSpan.FromMilliseconds(20)); s.Tick(ctx); }
        Assert.Equal(20, s.Lanes[0].Step);  // 9 tick = 180ms，还差一次

        c.Advance(TimeSpan.FromMilliseconds(20));
        s.Tick(ctx);                        // 满 200ms：20 -> 30。本 tick 只做跳转，30 步的写入还没发生
        Assert.Equal(30, s.Lanes[0].Step);
        io.Commit();
        Assert.True(io.ReadOutput(OUTPUT.启动按钮灯));

        s.Tick(ctx);                        // 30：写 false 并转 40
        io.Commit();
        Assert.False(io.ReadOutput(OUTPUT.启动按钮灯));
        Assert.Equal(40, s.Lanes[0].Step);
    }

    [Fact]
    public void BothLanes_Advance()
    {
        var io = new SimulatedIoBus(new WiringMap());
        var c = new VirtualClock();
        var ctx = new StationContext(StationId.LcdBelt1, 0, c.Now, 20,
            io, null, null, null, new AlarmCenter(), null);
        var s = new DummyStation(StationId.LcdBelt1, 2, INPUT.启动, OUTPUT.启动按钮灯);
        s.Init(ctx);
        s.HomeReset(ctx);
        io.SetInput(INPUT.启动, true);
        io.BeginSnapshot(); s.Tick(ctx);
        Assert.Equal(10, s.Lanes[0].Step);
        Assert.Equal(10, s.Lanes[1].Step);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~DummyStationTests" --nologo
```
Expected: 编译失败，`DummyStation` 不存在。

- [ ] **Step 3: 实现 `DummyStation`**

`DummyStation(StationId id, int lanes, INPUT trigger, OUTPUT response) : base(id, lanes)` 保存 `trigger`/`response`。`OnTick` 内 `for (int i = 0; i < Lanes.Length; i++)` 遍历流道，按 Interfaces 的步骤推进。`OnHomeReset` 调 `SetHomeDone(true)`（`Step` 归零已由基类完成）。

- [ ] **Step 4: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~DummyStationTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 4`

- [ ] **Step 5: 提交**

```powershell
git add src\PCMotion.Simulation\DummyStation.cs tests\PCMotion.Core.Tests\DummyStationTests.cs
git commit -m "feat: 假工站验证新增工站只需一个文件加一行注册"
```

---

### Task 15: 端到端验收场景

**Files:**
- Create: `src\PCMotion.Simulation\ScenarioRunner.cs`
- Test: `tests\PCMotion.Core.Tests\EndToEndTests.cs`

**Interfaces:**
- Consumes: `TickScheduler`、`DummyStation`、`SimulatedIoBus`、`VirtualClock`、`MachinePhaseMachine`、`AlarmCenter`、`SafetyEvaluator`、`TickRecorder`、`ReplayPlayer`
- Produces:
  - `ScenarioRunner`：
    - `ScenarioRunner(int tickMs = 20)`
    - `MachinePhaseMachine Machine`、`AlarmCenter Alarms`、`VirtualClock Clock`、`SimulatedIoBus Io`、`TickScheduler Scheduler`、`TickRecorder Recorder`
    - `IReadOnlyList<IStation> Stations`
    - `void AddStation(IStation)`、`void Build()`（构造调度器，必须在使用前调用）
    - `TickResult Step()`（执行一 tick：`Scheduler.Tick` → 记录 → 若处于 `Homing` 且所有站 `IsHomeDone` 则转 `Ready`。**不要**在这里重复 `BeginSnapshot` / `Safety.Evaluate`——调度器 tick 的第 2、3 步就是它们）
    - `void Home()`（转 `Homing`，对所有站 `HomeReset`，循环 `Step()` 直到 `Ready` 或超时）
    - `void Start()`、`void Pause()`、`void Resume()`
    - `void RunUntil(Func<bool> cond, int maxTicks)`
    - `IReadOnlyList<TickRecord> StepRecords()`

**端到端场景要求**（验收标准 §8）：用 `DummyStation` × 2（单流道 + 双流道），跑完
`Idle → Homing → Ready → Running → Faulted → Idle → Homing → Ready → Running → Paused → Running`，
全程虚拟时间 < 1 秒，两次回放逐 tick 一致。

- [ ] **Step 1: 写失败测试**

`tests\PCMotion.Core.Tests\EndToEndTests.cs`：

```csharp
using System;
using System.Linq;
using PCMotion.Core.Alarms;
using PCMotion.Core.Io;
using PCMotion.Core.Machine;
using PCMotion.Core.Stations;
using PCMotion.Simulation;
using Xunit;

public class EndToEndTests
{
    static ScenarioRunner NewScenario()
    {
        var r = new ScenarioRunner(20);
        r.AddStation(new DummyStation(StationId.Pick, 1, INPUT.启动, OUTPUT.启动按钮灯));
        r.AddStation(new DummyStation(StationId.LcdBelt1, 2, INPUT.启动, OUTPUT.LCD测试1_1光源开启));
        r.Build();
        return r;
    }

    [Fact]
    public void FullCycle_ReachesAllStates_UnderOneVirtualSecond()
    {
        var r = NewScenario();
        Assert.Equal(MachineState.Idle, r.Machine.Current);

        r.Home();
        Assert.Equal(MachineState.Ready, r.Machine.Current);

        r.Start();
        Assert.Equal(MachineState.Running, r.Machine.Current);
        r.RunUntil(() => r.Clock.Now > TimeSpan.FromMilliseconds(300), 100);

        // 报警 → Faulted（工站报警由报警中心置位，调度器下一拍检测到）
        r.Alarms.Raise(TestAlarm(StationId.Pick, 0, 0));
        r.Step();
        Assert.Equal(MachineState.Faulted, r.Machine.Current);

        // Faulted 只能回 Idle，且不能直接起机
        Assert.True(r.Machine.TryTransition(MachineState.Idle, out _));
        Assert.False(r.Machine.TryTransition(MachineState.Running, out _));

        r.Alarms.Clear();
        r.Home();
        Assert.Equal(MachineState.Ready, r.Machine.Current);
        r.Start();
        Assert.Equal(MachineState.Running, r.Machine.Current);

        r.Pause();
        Assert.Equal(MachineState.Paused, r.Machine.Current);
        r.Resume();
        Assert.Equal(MachineState.Running, r.Machine.Current);

        Assert.True(r.Clock.Now < TimeSpan.FromSeconds(1),
            $"虚拟时间应小于 1 秒，实际 {r.Clock.Now}");
    }

    [Fact]
    public void EmergencyStop_OverridesRunning_AndRequiresHoming()
    {
        var r = NewScenario();
        r.Home(); r.Start();

        r.Io.SetInput(INPUT.急停, false);
        r.Step();
        Assert.Equal(MachineState.EStopped, r.Machine.Current);

        r.Io.SetInput(INPUT.急停, true);
        r.Step();                                    // 释放沿，置 EmergencyReleased
        Assert.True(r.Machine.EmergencyReleased);
        Assert.Equal(MachineState.EStopped, r.Machine.Current);   // 不自动恢复

        Assert.True(r.Machine.TryTransition(MachineState.Idle, out _));
        Assert.False(r.Machine.TryTransition(MachineState.Running, out _));   // 必须先回原
        r.Home();
        Assert.Equal(MachineState.Ready, r.Machine.Current);
    }

    static AlarmRecord TestAlarm(StationId station, int lane, int step) => new AlarmRecord
    {
        Code = AlarmCatalog.AxisPositionFailed,
        Message = "测试注入",
        Station = station,
        Lane = lane,
        Step = step,
        At = TimeSpan.Zero,
        AxisPositions = new double[0],
        InputSnapshot = new bool[0],
        LegacyCode = 250
    };

    [Fact]
    public void TwoRuns_ProduceIdenticalRecords()
    {
        var a = NewScenario(); a.Home(); a.Start();
        a.RunUntil(() => a.Clock.Now > TimeSpan.FromMilliseconds(400), 100);

        var b = NewScenario(); b.Home(); b.Start();
        b.RunUntil(() => b.Clock.Now > TimeSpan.FromMilliseconds(400), 100);

        Assert.True(new ReplayPlayer(a.Recorder.Records).Matches(new ReplayPlayer(b.Recorder.Records)));
    }

    [Fact]
    public void PauseResume_ContinuesFromCurrentStep()
    {
        var r = NewScenario();
        r.Home(); r.Start();
        r.Io.SetInput(INPUT.启动, true);
        r.RunUntil(() => r.Clock.Now > TimeSpan.FromMilliseconds(200), 50);
        var before = r.StepRecords().Last().Steps.ToArray();
        Assert.Contains(before, s => s > 0);   // 前提：确实已经推进过步骤

        r.Pause();
        r.Resume();
        r.Step();                              // 恢复后再跑一拍
        var after = r.StepRecords().Last().Steps.ToArray();

        // B1：从当前步继续，不得回到 0 重头开始
        for (int i = 0; i < before.Length; i++)
            Assert.True(after[i] >= before[i], $"lane{i} 步骤从 {before[i]} 倒退到 {after[i]}");
    }

    [Fact]
    public void Home_DoesNotBecomeReady_UntilEveryStationDone()
    {
        var r = new ScenarioRunner(20);
        r.AddStation(new DummyStation(StationId.Pick, 1, INPUT.启动, OUTPUT.启动按钮灯));
        r.AddStation(new DelayedHomeStation(StationId.LcdBelt1, 2, homeTicks: 50));
        r.Build();

        r.Machine.TryTransition(MachineState.Homing, out _);
        foreach (var s in r.Stations) s.HomeReset(null);

        for (int i = 0; i < 20; i++) r.Step();
        Assert.False(r.Stations[1].IsHomeDone);
        Assert.NotEqual(MachineState.Ready, r.Machine.Current);   // 慢站未完成，不得 Ready

        for (int i = 0; i < 40; i++) r.Step();
        Assert.True(r.Stations[1].IsHomeDone);
        Assert.Equal(MachineState.Ready, r.Machine.Current);
    }

    [Fact]
    public void Stations_FollowRegistryOrder()
    {
        // 注册表自称执行顺序的唯一权威，但没有任何机制强制实例数组遵循它：AddStation 可以按任意顺序调。
        // 这条测试把"照 All 的顺序造站"这个用法钉住 —— 顺序错了不会报警，只会让整机节拍悄悄变掉。
        var r = new ScenarioRunner(20);
        foreach (var d in StationRegistry.All)
            r.AddStation(new DummyStation(d.Id, d.Lanes, INPUT.启动, OUTPUT.启动按钮灯));
        r.Build();

        Assert.Equal(StationRegistry.All.Select(d => d.Id), r.Stations.Select(s => s.Id));
        Assert.Equal(StationRegistry.TotalInstances, r.Stations.Sum(s => s.LaneCount));
    }

    sealed class DelayedHomeStation : StepStationBase
    {
        readonly int _homeTicks;
        int _remaining;
        public DelayedHomeStation(StationId id, int lanes, int homeTicks) : base(id, lanes)
        {
            _homeTicks = homeTicks;
            _remaining = homeTicks;
        }
        protected override void OnHomeReset(StationContext ctx) { _remaining = _homeTicks; }
        protected override void OnTick(StationContext ctx)
        {
            if (_remaining-- <= 0) SetHomeDone(true);
        }
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~EndToEndTests" --nologo
```
Expected: 编译失败，`ScenarioRunner` 不存在。

- [ ] **Step 3: 实现 `ScenarioRunner`**

要点：
- 构造时把安全输入置为「设备可运行」的初值：`Io.SetInput(INPUT.急停, true)`、`Io.SetInput(INPUT.前安全门, true)`。`SimulatedIoBus` 的底层数组默认全 false，若不设初值，`SafetyEvaluator` 会把每一拍都判成急停断开，测试永远停在 `EStopped`。这是**仿真场景的初始条件**，不是生产默认值。
- `AddStation` 收集到 `List<IStation>`；`Build()` 构造 `SimulatedMotionSystem`/`ScriptedVision`/`ScriptedDeviceChannel`/`SafetyEvaluator`/`TickScheduler`，并对每个站调一次 `Init`（用该站自己的 `StationContext`）。
- `Step()`：**只调 `Scheduler.Tick()`**。`BeginSnapshot` 与 `safety.Evaluate()` 已经是 tick 的第 2、3 步，在这里再来一遍会让 `SafetyEvaluator` 的 `_prevEmergency` 沿检测每拍走两遍——急停恢复的那一拍会被自己的第一次调用消耗掉，第二次调用看不到沿，`EmergencyReleased` 永远置不上。顺序：`Scheduler.Tick()` → 按 `Stations` 添加顺序 × 流道展平各站 `Lanes[i].Step` → 取 `Alarms.Records` 中**自上次记录以来新增**的条目、映射成 `LegacyCode` 数字串 → `Recorder.Capture(...)` → 若 `Machine.Current == Homing` 且所有站 `IsHomeDone` 则 `TryTransition(Ready)` → 返回 `TickResult`。
- `Recorder` 的 `alarms` 记**本 tick 新增**而不是累积全部：累积列表到第 100 拍就有 100 个元素，单行 JSON 越写越长，而 `Matches` 比的是「这一拍发生了什么」不是「历史发生过什么」。
- `Home()`：`Machine.TryTransition(Homing)` → 对所有站 `HomeReset` → 循环 `Step()` 直到 `Machine.Current == Ready` 或达 `maxTicks`（默认 500）。
- `Start()`：`Machine.TryTransition(Running)`，并对所有站 `OnResume`（重置等待基准）。
- `Pause()`：`Machine.TryTransition(Paused)` + `SafeOutputs.TurnOffAll(Io)` + `Io.Commit()`。`TurnOffAll` 只写不提交（Task 12 的约定），不在 tick 里调用时得自己补一次提交，否则灯根本没灭。
- `Resume()`：`Machine.TryTransition(Running)` + 对所有站 `OnResume`。
- `RunUntil(cond, maxTicks)`：循环 `Step()` 直到 `cond()` 或达上限。
- `StepRecords()`：返回 `Recorder.Records`（供测试取最后一条）。
- 暴露 `IReadOnlyList<IStation> Stations`。

- [ ] **Step 4: 运行测试验证通过**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --filter "FullyQualifiedName~EndToEndTests" --nologo
```
Expected: `已通过! - 失败: 0，通过: 6`

- [ ] **Step 5: 跑全部测试**

```powershell
dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --nologo
```
Expected: `已通过! - 失败: 0，通过: 132`（这是下限：Task 1~9 实际 82 个，Task 10~15 计划 50 个；实现者补充的测试会让实际数更高，以此条为准只在数字低于下限时才算异常）

- [ ] **Step 6: 确认遗留工程未被破坏**

```powershell
& "C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe" PCMotion.sln /t:Build /p:Configuration=Debug /v:minimal
```
Expected: `PCMotion -> ...PCMotion.exe`，0 error。

- [ ] **Step 7: 提交**

```powershell
git add src\PCMotion.Simulation\ScenarioRunner.cs tests\PCMotion.Core.Tests\EndToEndTests.cs
git commit -m "feat: 端到端仿真场景跑通整机状态循环并可逐 tick 回放"
```

---

## 完成后的状态

机制层交付完成，对应 Spec §8 的七条验收标准：

| 验收项 | 由哪个任务保证 |
|---|---|
| 可构建（Core 无 UI/厂商/墙钟依赖） | Task 1 架构测试 |
| 可测试（123 个单元测试） | Task 3~15，累计 ≥123 个 |
| 可跑通（整机状态循环 < 1 虚拟秒） | Task 15 `FullCycle_ReachesAllStates_UnderOneVirtualSecond` |
| 可复现（两次回放逐 tick 一致） | Task 15 `TwoRuns_ProduceIdenticalRecords` |
| 可定位（报警含工站/流道/步骤/轴/输入快照） | Task 5 `AlarmRecord_CarriesStationStepAndSnapshot` |
| 可对照（报警码与遗留算术一致） | Task 5 `Catalog_IoCodes_EqualLegacyArithmetic_ForAll180Points` |
| 可扩展（新增工站一个文件 + 一行注册） | Task 14 `DummyStation` 证明实现本身只需一个文件；「忘了加那一行」由 Task 11 `All_CoversEveryStationId` 当场变红 |

**未覆盖、留给下一阶段的部分**（不在本计划范围）：

- 真实硬件适配层 `PCMotion.Hardware.LS_EMC`（`LTDMC.dll` 封装）。
- 15 个真实工站的迁移（每个工站单独评审 + 单独计划）。
- UI 层重建。
- MES / SCADA 集成。
- 接线表 `WiringMap` 的实际内容（需电气图纸，见 Spec R1）。
