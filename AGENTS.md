# AGENTS.md

本文件是给在本仓库工作的编码代理（以及人类工程师）的项目上下文与硬约束。动手前先读第 1、2 节。

## 1. 项目身份

- **名称**：MotionSimulator
- **前身**：PCMotionCore（2026-12-05 更名；工程、程序集、命名空间同步由 `PCMotion.*` 改为 `MotionSimulator.*`，外层目录 `PCMotionCore` → `MotionSimulator`）
- **技术栈**：C# 7.3 / .NET Framework 4.8（`net48`）/ xUnit
- **开发环境**：VSCode + C# Dev Kit；目标框架固定 .NET Framework 4.8，不得升级（见 §3 与 §5.1）
- **定位**：LCD 产线运控软件的**运行机制重制版**——确定性 tick 调度器、整机状态机、工站契约、报警中心、硬件抽象接口与整机仿真。
- **当前范围**：只做运行机制。各工站的工艺逻辑（步骤划分、判据、节拍）、WinForms 操作界面、真实硬件适配均**不在**本仓库当前范围内，见设计文档 §9「与后续工作的接口」。

## 2. 与 PCMotion 的关系（核心声明）

**MotionSimulator 是参照遗留项目 PCMotion 的重制版本。**

| 项 | 遗留 PCMotion | 本仓库 MotionSimulator |
|---|---|---|
| 位置 | `E:\Git\LCD20261109\PCMotion`（兄弟目录） | `E:\Git\LCD20261109\MotionSimulator` |
| 形态 | 单工程 WinForms，约 8.3 万行 | 分层三工程 + 228 个单元测试 |
| 角色 | **只读参照，不得修改** | 重制目标 |

- 设计基线：`docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md`。
- **照搬的是现场运行语义，不是实现方式。** spec §5 的 B1–B10 每条都必须有对应测试：
  暂停/报警恢复后从当前步继续（不重头）、恢复时 `Wait()` 计时基准重设、回原完成才允许运行、
  全部工站回原才算回原完成、安全门打开只记日志不报警、急停不可软件复位、报警时关闭安全输出、
  轴定位失败重试一次后才报警、轴回原超时取参数表 `HomeTime`、非轴类报警码与遗留逐项一致。
- **抛弃**的是遗留机制：`while (true)` 单线程轮询、`switch (RunStep)` 硬编码步骤、反射扫方法名注册、
  静态硬件单例、直接读系统墙钟等待、全局布尔汤。
- `INPUT`（180 点）/ `OUTPUT`（108 点）/ `AXIS` / 遗留枚举由 `tools/extract-io-points.ps1`
  从 `PCMotion\UseDefine` 抽取生成，**不要手改**这几个文件。

## 3. 硬约束（违反即回归）

1. **框架版本**：net48 + C# 7.3，不得升级（Cognex VisionPro v59.2 只支持 .NET Framework）。
2. **依赖方向**：`MotionSimulator.Simulation → MotionSimulator.Core`，单向。
   - Core 的引用集合只允许 `mscorlib`、`System`、`System.Core`（`ArchitectureTests.Core_ReferencesOnly_BaseClassLibrary` 正面白名单）。
     SDK 自动带入的 `netstandard` / `System.Runtime` facade 一并放行——它们是 net48 参考程序集的转发层，不构成实质依赖。
   - Core 禁止 WinForms、`System.Drawing`、`Cognex.*`、`yu.Infrastructure`；禁止引用 Simulation。
3. **确定性**：Core 不读墙钟。
   - `DateTime` / `Stopwatch` 只允许出现在 `src/MotionSimulator.Core/Clock/SystemClock.cs`；
     `TickScheduler` 里的 `Stopwatch` 仅做性能观测，不进记录、不参与业务分支。
   - 时间一律来自 `IClock`、`StationContext.Now`、`ctx.Tick`。
   - 禁止 `Random`；`Dictionary` 只做查找，枚举顺序不得影响行为。
4. **单线程 tick**：不引入贯穿工站的 `async/await`，不做工站内多线程（spec §6 YAGNI）。
5. **每 tick 原子**：`BeginSnapshot → Safety.Evaluate → Phase.Evaluate → 推工站 → axes.Poll → Commit → 推进时钟`；
   只有 `Homing` / `Running` 推进工站。工站**禁止阻塞**——`StationContext` 不暴露 `Thread.Sleep` / `Task.Wait`，
   用 API 形状让阻塞写不出来，而不是靠纪律。
6. **改行为前先查 spec §5**：涉及暂停、回原、报警、急停、安全门的改动，先核对 B1–B10 对应测试。

## 4. 目录结构

```
MotionSimulator/
├── MotionSimulator.sln
├── src/
│   ├── MotionSimulator.Core/          # 机制核心，无 UI、无硬件依赖
│   │   ├── Alarms/       AlarmTypes, AlarmCatalog, AlarmCenter, SafeOutputs, LegacyAlarmCodes, LegacyEnums(脚本生成)
│   │   ├── Clock/        SystemClock.cs（含 IClock；文件名受 §3 限定，接口不得另立文件）
│   │   ├── Devices/      Devices.cs（IDeviceChannel, IDeviceJob）
│   │   ├── Io/           IIoBus, INPUT(180，脚本生成), OUTPUT(108，脚本生成)
│   │   ├── Logging/      Logging.cs（LogLevel, LogEntry, ILogSink, NullLogSink）
│   │   ├── Machine/      MachineTypes, MachinePhaseMachine, SafetyEvaluator
│   │   ├── Motion/       IMotionSystem（含 AxisFaultKind）, AXIS(脚本生成)
│   │   ├── Scheduling/   TickScheduler, TickResult
│   │   ├── Stations/     StationTypes, StepStationBase, StationContext, StationRegistry
│   │   ├── Vision/       Vision.cs（IVisionSystem, IVisionJob）
│   │   └── Workpieces/   Workpiece, WorkpieceTracker
│   └── MotionSimulator.Simulation/    # 仿真实现
│       ├── SimulatedIoBus, VirtualClock, SimulatedMotionSystem
│       ├── ScriptedVision, ScriptedDeviceChannel
│       ├── WiringMap, ScenarioRunner, DummyStation
│       └── TickRecorder, ReplayPlayer
├── tests/MotionSimulator.Core.Tests/  # xUnit，228 例
├── tools/extract-io-points.ps1        # 从遗留 PCMotion 抽取 IO 点表
└── docs/superpowers/                  # 设计规格 / 实施计划 / 实施台账 / 最终评审
```

### 4.1 文件组织原则

本仓库出现过一次「文件数远多于职责数」的膨胀：63 个手写文件承载 51 个类型、12 个关注点。原因是实现时机械执行「一个类型一个文件」，把接口、枚举、数据载体、实现各自摊成独立文件。已合并为 46 个（src 34 + tests 12），类型、测试用例、运行行为一项未变；2026-12 跨站流水再增 8 个（src 2 + tests 6），现为 54 个（src 36 + tests 18）。新增代码按下面的判据走，不要退回旧粒度。

**按关注点分文件，不按类型分文件。** 判据只有一条：*这个文件将来会因为什么它自己的原因被改？* 两个类型总是一起改、改的是同一件事，就该同处一个文件；改动原因不同（一个随工艺变、一个随协议变），才拆开。

**可以并入已有文件的三种情形：**

| 情形 | 现有例子 |
|---|---|
| 纯声明的类型簇（枚举、`readonly struct` 数据载体、`sealed class` 记录） | `Alarms/AlarmTypes.cs`、`Machine/MachineTypes.cs`、`Logging/Logging.cs`、`Stations/StationTypes.cs` |
| 接口 + 它唯一（或首发）的实现 | `Clock/SystemClock.cs`（含 `IClock`）、`Vision/Vision.cs`、`Devices/Devices.cs` |
| 测试：同一被测模块的用例 | `HardwareTests.cs`（时钟 / 运动 / 视觉设备）、`DataIntegrityTests.cs`（枚举抽取 / 工站注册） |

**必须独立成文件的情形：**

- 脚本生成的四个文件（`Io/INPUT.cs`、`Io/OUTPUT.cs`、`Motion/AXIS.cs`、`Alarms/LegacyEnums.cs`）——会被 `tools/extract-io-points.ps1` 覆盖，不得与人写代码混放。
- `Clock/SystemClock.cs` —— 它的路径被 §3 当作约束本身引用，改名或拆分即削弱那条约束。
- 体量大且与其他类型无耦合的行为型文件（如 `Scheduling/TickScheduler.cs`、`Stations/StepStationBase.cs`）。

**不追溯既有文件。** 合并已经做完，不要再为了统一风格去拆现有文件，也不要把新类型硬塞进不相干的文件。300 行是**拆分**信号，不是合并上限。

## 5. 开发环境与验证

### 5.1 VSCode 加载（硬要求）

本仓库固定用 **VSCode + C# Dev Kit** 开发，目标框架固定 **.NET Framework 4.8（`net48`）**。

- **打开方式**：在 VSCode 里打开 `MotionSimulator` 文件夹（不是父目录）。C# Dev Kit 依据 `.vscode/settings.json`
  的 `dotnet.defaultSolution` 加载 `MotionSimulator.sln`，不应手动逐个添加工程。
- **必需扩展**：`ms-dotnettools.csdevkit`、`ms-dotnettools.csharp`（`.vscode/extensions.json` 已推荐）。
- **加载前提（最常踩的坑）**：工程必须是 SDK 样式（`<Project Sdk="Microsoft.NET.Sdk">`），
  否则 C# Dev Kit 报「项目文件格式不受支持 / 未能加载项目」。本仓库三个工程均满足，新增工程也必须保持 SDK 样式。
- **.NET SDK 版本要求（2026-12 实测）**：C# Dev Kit 11.12.6 要求本机 .NET SDK **≥ 10.0.400**；
  低于该版本时其日志报「选择了 SDK 10.0.302，早于支持的最低 SDK 10.0.400 / 无法为工作区选择兼容的 .NET SDK 主机」，
  工程加载被暂停。此要求与工程的 net48 无关（用任意 10.x SDK 构建 net48 都可以）；SDK 偏旧时按 C# Doctor 提示升级即可。
  本机已由 Dev Kit 自动把 10.0.404 装到 `C:\Program Files\dotnet`，加载 3/3 工程成功。
- **.NET Framework 4.8 环境**：编译需要 4.8 参考程序集
  （`C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8`），
  运行时需要 4.8 或更高（当前机器为 4.8.1）。缺参考程序集时 `dotnet build` 会报找不到 `mscorlib` 类型。
- **操作入口**：`Ctrl+Shift+B` 跑默认任务「生成（Debug）」；「测试（全部）」任务先构建再跑 228 个测试；
  调试单个测试用 Testing 面板的 Debug Test。本项目是类库（无启动入口），因此不提供 `launch.json`，也不要为 F5 伪造入口。
- 任务定义见 `.vscode/tasks.json`，其命令与下面命令行完全一致。

### 5.2 命令行构建与验证

```bash
dotnet build MotionSimulator.sln
dotnet test  MotionSimulator.sln --no-build
```

当前基线（2026-12-06）：**0 warning / 0 error，228 个测试全部通过，耗时 < 0.2 s**。

- 改动 `src/` 后必须至少跑一次 `dotnet test`；改动 Core 的依赖或公开 API 形状后，必须重跑 `ArchitectureTests`。
- `dotnet test -t:Rebuild` 不合法（MSB1008）。需要重建时先 `dotnet build -t:Rebuild`，再 `dotnet test --no-build`。

## 6. 设计文档

| 文件 | 作用 |
|---|---|
| `docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md` | 设计基线：遗留机制解剖、新机制、B1–B10、YAGNI、风险、验收标准 |
| `docs/superpowers/specs/2026-12-06-cross-station-pipeline-design.md` | 跨工站流水与工件追踪：`Workpiece`、位置表、在检队列、B11–B20 |
| `docs/superpowers/plans/2026-12-06-cross-station-pipeline.md` | 跨站流水 8 个 Task 的实施计划（已完成，45 处 checkbox 已回填） |
| `docs/superpowers/plans/2026-11-30-runtime-mechanism-implementation.md` | T1–T15 实施计划 |
| `docs/superpowers/implementation-log.md` | 实施台账（逐任务产出与测试数、变异验证记录） |
| `docs/superpowers/final-review.md` | 整分支评审：C1/C2、I1–I5、Minor、7 个变异实测与 5 个探针 |

历史文档中的 `PCMotion.sln` / `PCMotion.Core` / `PCMotion.Simulation` / `PCMotion.Core.Tests` 是更名前的旧名，
对应现名 `MotionSimulator.*`；单独出现的 `PCMotion` 与 `PCMotion\...` 路径指遗留工程。
历史正文保持原样，**不要**在历史文档里批量替换旧名。

## 7. 工作约定

- **测试先行**：本仓库按 TDD 建立，每个用例都做过变异验证（改坏实现后测试必须变红）。新增机制行为先写失败测试。
- **不做范围外重构**：spec §6 明确不做 .NET 8、DI 容器、async 贯穿、流程 DSL、状态机生成器；扩大范围前先确认。
- **IO 点表不要手改**：`Io/INPUT.cs`、`Io/OUTPUT.cs`、`Motion/AXIS.cs`、`Alarms/LegacyEnums.cs` 由
  `tools/extract-io-points.ps1` 生成；改点表要重跑脚本并更新 `tests/MotionSimulator.Core.Tests/Golden/*.names.txt`。
- **报警码**：非轴类码必须与遗留算术一致（B10，180 个 IO 点逐点比对）；轴类用稳定码并保留 `LegacyCode` 旧值。
- **新增文件前先读 §4.1**：按「改动原因」判断该不该新建文件，不要退回一个类型一个文件。
- **提交前**：`dotnet build` 与 `dotnet test` 全绿；提交信息用中文。

## 8. 当前已核实的缺口（2026-12-06）

接真实工站前仍需补齐，不要误以为机制已经完备：

- **设备气压检测**（`INPUT.设备气压检测`）只存在于点表，Core 中无消费者——气压异常不会停机。
  语义未定：报警写在哪一级（全局 / 工站）、是否允许运行中降级，定清后再实现。
- **`WiringMap` 仍是代码内硬编码表**（spec §4.6 要求独立配置文件），现场改接线表需要重新编译。
- **B8 定位失败重试一次**在 `StepStationBase` 尚无封装原语，只有 `LaneState.RetryCount` 字段；
  可重试错误边界与重试间隔要等真机驱动细节才能定 API。
  （B2 恢复重设等待基准已裁定为「注释错、实现对」并关闭，见 implementation-log 2026-12-06 条。）
- **单站空转调试路径**未实现（spec §9）：`ScenarioRunner.Build()` 当前要求至少一个工站（空集合会抛异常）。
- **跨站流水 B17 无变异验证**：它是「报警时不清位置表」，没有可改坏的现存代码，只有用例，见 implementation-log。
- **UI 与真实硬件适配**（LTDMC / LS_EMC）尚未开始，属于本仓库范围之外。
