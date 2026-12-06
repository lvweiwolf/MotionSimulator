# SDD ledger — plan: docs/superpowers/plans/2026-11-30-runtime-mechanism-implementation.md

> **命名变更（2026-12-05）**：本仓库已由 `PCMotionCore` 更名为 `MotionSimulator`，
> 三个工程同步更名为 `MotionSimulator.*`。本文是更名前的历史记录，正文保留原样：
> 文中的 `PCMotion.sln`、`PCMotion.Core`、`PCMotion.Simulation`、`PCMotion.Core.Tests`
> 分别对应现名 `MotionSimulator.sln`、`MotionSimulator.Core`、`MotionSimulator.Simulation`、
> `MotionSimulator.Core.Tests`；单独出现的 `PCMotion` 及 `PCMotion\...` 路径仍指遗留工程。

## Setup

- Worktree: `E:\Git\LCD20261109\.agents\worktrees\runtime-mechanism-core`，分支 `runtime-mechanism-core`，基点 `0330a0f`（含计划文档）。
- 遗留工程基线：`MSBuild PCMotion.sln /t:Build /p:Configuration=Debug` 通过，0 error（只有既有的 CS0414 未使用字段警告）。
- 环境准备：`PCMotion\bin\Debug` 与 `PCMotion\Libs` 被 `.gitignore` 忽略、未随 worktree 过来，已从主 checkout 复制构建所需部分（根目录 124 个文件 = 83 个托管 DLL + XML 文档 + Libs 全部）。跳过 `data`(410MB)/`APK`(32MB) 纯运行期资源。
- Spec 可达：`docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md`，与计划同基点提交。

## 预检扫描（Task 1 派发前）

### 逐任务自洽性

| 任务 | Fact 数 | 计划声明的通过数 | 一致 | 备注 |
|---|---|---|---|---|
| T1 | 2 | 2 | ✓ | 架构测试对空程序集 `Assembly.Load` 可行 |
| T2 | 9 | 9 | ✓ | 测试先于 StationId/枚举存在，Step 2 预期编译失败（TDD 正常） |
| T3 | 5 | 5 | ✓ | |
| T4 | 10 | 10 | ✓ | |
| T5 | 8 | 8 | ✓ | Step 1 测试引用 StationId，Step 3 才创建 —— TDD 预期失败 |
| T6 | 7 | 7 | ✓ | |
| T7 | 6 | 6 | ✓ | |
| T8 | 5 | 5 | ✓ | |
| T9 | 6 | 6 | ✓ | |
| T10 | 7 | 7 | ✓ | |
| T11 | 6 | 6 | ✓ | |
| T12 | 6 | 6 | ✓ | |
| T13 | 5 | 5 | ✓ | |
| T14 | 4 | 4 | ✓ | |
| T15 | 5 | 5 | ✓ | |
| 合计 | 91 | 91 | ✓ | |

### 共享接口对（生产者 → 消费者）

| 生产者 | 消费者 | 共享接口 | 结果 |
|---|---|---|---|
| T2 | T5 | `INPUT`/`OUTPUT`/`AXIS`/`ErrCode`/`smname`/`TCPName` | ✓ 顺序正确，T2 先于 T5 |
| T3 | T7,T9,T10,T13,T15 | `IClock`/`VirtualClock` | ✓ |
| T4 | T10,T12,T15 | `MachinePhaseMachine`/`MachineState` | ✓ |
| T5 | T9,T10,T12,T14,T15 | `AlarmCenter`/`AlarmCatalog`/`AlarmRecord`/`AxisFaultKind`/`StationId` | 见 R1、R4 |
| T6 | T9,T10,T12,T14,T15 | `IIoBus`/`SimulatedIoBus`/`WiringMap` | ✓ |
| T7 | T9,T10,T15 | `IMotionSystem`/`SimulatedMotionSystem` | ✓ |
| T8 | T9,T10,T15 | `IVisionSystem`/`IVisionJob`/`IDeviceChannel`/`IDeviceJob` | ✓ |
| T9 | T10,T12,T14,T15 | `IStation`/`StationContext`/`StepStationBase`/`LaneState`/`ILogSink` | 见 R2、R3 |
| T10 | T15 | `TickScheduler`/`TickResult` | 见 R5 |
| T11 | — | `StationRegistry`/`StationDescriptor` | ✓ 无消费者（T15 的 Consumes 已移除该误列） |
| T12 | T15 | `SafetyEvaluator`/`SafeOutputs` | 见 R6 |
| T13 | T15 | `TickRecorder`/`TickResult` 记录 | ✓ |
| T14 | T15 | `DummyStation` | ✓ |

### 共享文件对

| 文件 | 涉及任务 | 结果 |
|---|---|---|
| `PCMotion.sln` | T1 | ✓ 仅 T1 修改一次 |
| `Stations\StationId.cs` | T5 建、T11 引用 | ✓ 无重复创建 |
| `Motion\AxisFault.cs` | T5 建、T7 引用 | ✓ T7 已改为不重复创建 |
| 三个 `.csproj` | T1 建、T2~T15 仅加文件 | ✓ 不重复创建 |

### 裁定

**R1 — `AlarmCenter` 构造参数多余**
发现：`AlarmCenter(TimeSpan now)` 的 `now` 全文未被任何实现使用（`AlarmRecord.At` 由 `StationContext.RaiseAlarm` 提供）。
Ruling: 改为无参 `AlarmCenter()`，计划中 12 处调用点一并更新。若错，代价是将来要给 `AlarmCenter` 加时间源时需改构造签名（一次机械替换）。

**R2 — `StationContext` 的 `lane` 参数与流道语义冲突**
发现：原设计 `StationContext` 带 `int Lane`，但它每工站一个、双流道工站只有一个实例，`Lane` 无意义；而 `RaiseAlarm` 缺 lane 会导致第 2 条流道报警记错流道。
Ruling: 删 `lane` 构造参数，`RaiseAlarm(code, message, lane, step)` 显式传流道号；`StepStationBase` 提供 `RaiseAlarm(code, message, lane)` 自动补步骤号。若错，代价是双流道报警定位到错误流道，现场按报警找料会找错地方。

**R3 — `IStation` 未暴露步骤，调度器与记录器读不到**
发现：卡步检测和 tick 回放都要读各站步骤，但原 `IStation` 只有 `Id/LaneCount/DisplayName`。
Ruling: `IStation` 增加 `LaneState[] Lanes { get; }`。若错，代价是步骤观测改由事件推送，多一层间接。

**R4 — `StepElapsed` 挂在全局 tick 上，手工驱动永远不到期**
发现：原设计用 `StationContext.TickCount` 计时，但测试/单站调试/回放不经过调度器时该值不变，2000ms 等待永不到期。
Ruling: 改为工站自持 `_stationTicks` 计数，`Goto` 与 `Tick` 两处同步 `StepEnteredTick`。若错，代价是步骤计时与全局 tick 漂移（调度器下两者恒等，无实际影响）。

**R5 — 调度器缺「tick 开始时报警已存在」分支**
发现：报警可能由界面/安全评估/外部通道在两次 `Tick()` 之间置位，原设计只检测「本 tick 内新产生」的沿，这类报警会被忽略，机器带故障继续跑。Task 15 的 `FullCycle` 用例正是这种时序，必挂。
Ruling: tick 第 4 步增加「`alarms.HasActive` 且 `current != Faulted` → 不执行工站、置 `FaultedMidTick`」。若错，代价是多停一拍（保守方向，不危险）。

**R6 — `ScenarioRunner` 未初始化安全输入，全场景恒 EStopped**
发现：`SimulatedIoBus` 底层数组默认全 `false`，而 `急停`/`前安全门` 是「闭合为 true」的常闭信号。不设初值时 `SafetyEvaluator` 每拍都判急停断开，Task 15 全部用例卡在 `EStopped`。
Ruling: `ScenarioRunner` 构造时置 `INPUT.急停 = true`、`INPUT.前安全门 = true`，并在计划中注明这是仿真场景初始条件而非生产默认。若错，代价是仿真默认状态与真机相反，需在使用处显式覆盖。

**R7 — 枚举抽取脚本的编码陷阱**
发现：`Out-File`/`Set-Content` 默认编码会把 180 个中文枚举名写成乱码，而乱码编译**不报错**，生成一批不可读标识符，测试仍绿。
Ruling: 规定脚本用 `UTF8Encoding($false)` 写入，并在末尾回读断言能查到 `"急停"`。若错，代价是点表不可读但测试通过 —— 比编译失败更危险，故写成硬断言。

**R8 — Task 12/15 的 Review Focus 归属标注错误**
发现：Review Focus 第 2 条（一条流道完成回原）标注 Task 12，实际用例在 Task 15。
Ruling: 已改为指向 Task 15 `Home_DoesNotBecomeReady_UntilEveryStationDone`，并与 T4/T15 的相关用例一并标注。若错，仅影响文档索引，不影响代码。

## 任务进度

### Task 1: 三工程骨架与架构约束 — 完成

BASE `6cae2ca` → HEAD `dd987ae`
- `07b5d68` build: 新增 Core / Simulation / Tests 三工程骨架与架构约束测试（5 文件，+109 行）
- `dd987ae` build: 测试工程显式关闭 ImplicitUsings（控制方补齐评审 Minor）

评审：已通过。核对 5 个文件全部落地；net48 / 7.3 / Nullable disable / Core 仅 System+System.Core / 三工程 AppendTargetFrameworkToOutputPath=false / 两工程 ProjectReference 到 Core / 遗留 csproj 零改动 / sln 保持 Any CPU（实现者已清理 `dotnet sln add` 带进来的 x64/x86 映射与 8 条遗留工程映射）。
测试：2/2 通过，实现者与我的复跑信号一致。

已记录但**不裁定要改**的两条评审 [Important]（均为计划原文所定，非实现偏差）：
1. `ArchitectureTests` 位于全局命名空间。核对计划后确认 15 个测试类全部无命名空间，是系统性一致选择。改它需为 15 个文件加块作用域（C# 7.3 无文件作用域命名空间）并整体缩进，同时让后续每个 brief 里的代码片段与实现者产出产生缩进差异，风险高于收益。保留现状。
2. 两条架构测试在 Task 1 阶段是空真断言（Core 无类型，引用表只有 mscorlib）。实现者用两轮探针实验确认了边界：**未使用**的 Forms 引用不会进引用表所以测试仍绿，真实使用 Forms/Drawing 类型时才变红且定位准确。即测试约束的是「编译产物实际用了什么」而非「csproj 写了什么」。这是有意为之——架构违规的定义就是实际依赖，写了没用的引用不构成违规。真正的保护从 Task 2 起生效，最终整分支评审时需确认约束被触发过。

评审未验证的两点（我已知悉，无需行动）：新工程在 sln 里用 `{FAE04EC0-...}` 项目类型 GUID 而遗留工程用 `{9A19103F-...}`，这是 `dotnet sln add` 对 SDK 风格工程的正常写法，MSBuild 全解决方案构建已通过；「测试输出零警告」已由我的复跑确认。

### Task 2: 从遗留工程抽取 IO/轴/报警枚举 — 完成

BASE `dd987ae` → HEAD `f1741f8`
- `8e14416` feat: 从遗留工程抽取 IO/轴/报警枚举，项数由脚本断言
- `b7b77bd` fix: 枚举抽取加固——黄金序列断言防错位、统一 CRLF、脚本路径锚定当前 checkout
- `f1741f8` test: 黄金断言补使用边界说明，ErrCode 描述断言改为全成员覆盖（控制方补齐复核 Minor）

产出：`Io\INPUT.cs`(180)、`Io\OUTPUT.cs`(108)、`Motion\AXIS.cs`(1，仅 PickY)、`Alarms\LegacyEnums.cs`(ErrCode 15 / smname 2 / TCPName 4)、`tools\extract-io-points.ps1`、`EnumExtractionTests.cs`(12 个 Fact)、`Golden\INPUT.names.txt` + `OUTPUT.names.txt`。全量 14 通过。

首轮评审 Approved，但我判定 3 条 Important 必须修，已派回原实现者修复并复核通过：
1. **点表错位无防线**（评审核实：项数不变而中间两项交换时 9 个测试全绿）。这是本任务最危险的错误类别——真机上按错点位。修法采用黄金文件方案，且经复核者独立三方比对确认黄金文件确实源自遗留源码的 Description 配对而非脚本输出冻结。
2. **换行混排**（3 行裸 LF + 其余 CRLF），而脚本注释与实现者报告都声称"统一 LF"。已改为先构造行数组再一次性按 CRLF 拼接，四处产物裸 LF 均为 0。
3. **脚本默认路径写穿主仓库**（硬编码 `E:\Git\LCD20261109\...`，而项目跑在 worktree）。已改为从 `$PSScriptRoot` 父目录锚定当前 checkout，`param` 默认值置 `$null` 后在正文补。

复核者提出的 Minor-1（给 `Golden/*.txt` 加 `eol=crlf`）**我判定其分析有误，不采纳**：`File.ReadAllLines` 内部是 `StreamReader.ReadLine()`，本身归一化 CRLF/LF/CR，读出的行不含行尾符，所以测试对换行风格天然健壮。但原代码里 `line.TrimEnd('\r')` 确是空操作，已删。
Minor-2/3 已修：黄金函数注释补上「只能从遗留源码手工推导，禁止用脚本输出重新生成」的使用边界；`ErrCode_HasNoInventedDescription` 从只查 `系统错误` 一个成员改为遍历全部静态字段。

实现者自报一次操作事故：负向验证时误改遗留源文件 `PCMotion\UseDefine\Motion\INPUT.cs`，恢复时丢了 BOM，已 `git checkout --` 还原。我独立核实：worktree 内 `git status --short PCMotion/` 为空、遗留 UseDefine 与 HEAD 无差异、五个源文件（含 Com.cs / ErrorCode.cs）BOM 全部在位，无残留。主仓库 `git status` 与基线一致。

裁定：`RFIDname`（遗留 `UseDefine\Com\Com.cs` 第 3 个枚举，1 项）**不抽取**。它只服务于 RFID 调试画面与工站读写逻辑，属用户明确排除的"工站具体内容"范畴；报警层面 `ErrCode` 已有 `RFID读取失败`/`RFID写入失败` 两项，覆盖足够。延后到工站阶段。

### Task 3: 可注入时钟 — 完成

BASE `f1741f8` → HEAD `178be6e`
- `92b6a3f` feat: 新增可注入时钟，仿真用虚拟时钟与墙钟解耦
- `178be6e` fix: 时钟契约措辞与 SetNow 边界写清，虚拟时钟防溢出回绕

产出：`Core\Clock\IClock.cs`（只有 `Now` / `Advance`）、`Core\Clock\SystemClock.cs`（基于 `Stopwatch`，免疫系统时间调整）、`Simulation\VirtualClock.cs`、`ClockTests.cs`（11 个 Fact）。全量 25 通过。

评审 Needs fixes → 已派回修复并复核：
1. **契约自相矛盾**：`IClock` 注释称"`Now` 必须单调递增"，但 `VirtualClock.SetNow` 能回退。裁定保留 `SetNow` 可回退（Task 13 回放定位要用），改注释如实写明「接口层面单调、接口不提供回退入口、`SetNow` 是接口之外的仿真设施且不得在调度循环内调用」。这样按 `IClock` 编程的调度器用 `Now - t0` 当步长是安全的。
2. **`HourLongSequence` 的 1000ms 断言会偶发失败**（慢 CI / 覆盖率 / 调试器）。阈值放宽到 5000ms，断言消息写明本条防的是"把 `VirtualClock` 改成带 `Thread.Sleep` 或墙钟等待的实现"，只要求量级正确。
3. **`Advance` 溢出静默回绕**成负数会绕过"只前进"不变式。加 `if (delta > TimeSpan.MaxValue - _now) throw`，配测试并确认抛异常后 `Now` 未变。

`VirtualClock` 放在 `PCMotion.Simulation` 而非 Core 是正确的：仿真设施，Core 只留抽象，引用方向与 Task 1 的 `Core_DoesNotReference_Simulation` 架构测试一致。

全仓 grep 确认 `src\` 下 `DateTime.Now|UtcNow|Today|Environment.TickCount|Stopwatch` 只在 `SystemClock.cs` 出现（一处注释 + 一处实现），墙钟隔离达成。

### Task 4: 整机七状态状态机 — 完成

BASE `178be6e` → HEAD `813f921`
- `7c22e3f` feat: 整机状态机以单一权威状态取代遗留 7 个布尔量
- `65e6c4d` fix: 急停进入 EStopped 时清除 EmergencyReleased（首轮修复）
- `b582997` fix: 进入 EStopped 时按目标状态清零 EmergencyReleased，覆盖 Faulted→EStopped 等全部进入边
- `813f921` docs: 修正 EmergencyReleased 注释（控制方）

产出：`Core\Machine\MachineState.cs`（7 状态）、`MachinePhaseMachine.cs`、`MachinePhaseMachineTests.cs`（13 个 Fact）。全量 38 通过。

**首轮评审抓到我自己的裁定漏洞**：我的裁定 6 只写"`ForceEmergencyStop` 进入 `EStopped` 时清零"，漏了 `Faulted → EStopped` 这条同样合法的 `TryTransition` 入边。安全属性当时挂在"调用了哪个方法"上，而非"进入 `EStopped` 这个语义事件"上。已改为按 `target == EStopped` 判，覆盖全部 6 条进入路径（`Homing`/`Ready`/`Running`/`Paused`/`Faulted` 经 `TryTransition`，加 `ForceEmergencyStop`），并补 `EmergencyReleased_PresetBeforeFaultToEStop_DoesNotAllowImmediateExit` 锁住该边（旧实现下该测试会在 `Assert.False(...Idle)` 变红，是真锁）。

实现者一处合理偏差：删掉 `from == EStopped` 的离开时清零分支。复核确认正确——`EStopped` 唯一出边是 `Idle`，该分支不可达；`EmergencyReleased` 全仓只有三处读写（`:45` 闸门、`:56`/`:70` 清零），非 `EStopped` 状态下残留 `true` 不参与任何判断，下次进入必被清零。

遗留 3 条 Minor 不阻断、不修：转换表底层用数组"事实上不可变"而非类型强制；`ForceEmergencyStop` 在 `EStopped` 中早退是空操作（注释已隐含，语义无害）；一处测试命名风格不一致。

记录给 Task 10 的契约：`Transitioned` 事件在状态已改完之后触发，订阅者抛异常会原样冒到 `TryTransition`/`ForceEmergencyStop` 的调用方，后续订阅者收不到通知。

### Task 5: 报警目录与报警中心 — 完成

BASE `813f921` → HEAD `9e7ef69`
- `b0eba2c` feat: 报警目录与中心，IO 类码与遗留算术逐项对齐
- `9e7ef69` fix: 轴类遗留号映射缺失时抛异常，并补全 IO 奇数偏移的 180 点覆盖

产出：`Core\Motion\AxisFault.cs`（`AxisFaultKind` 7 项）、`Core\Alarms\{AlarmCategory, AlarmCode, AlarmRecord, LegacyAlarmCodes, AlarmCatalog, AlarmCenter}.cs`、`Core\Stations\StationId.cs`（14 站）、`AlarmTests.cs`（8 个 Fact）。全量 46 通过。

**码算术与遗留逐条对齐**：IO `1000 + 2*(int)p + (on?0:1)` 极性正确（`AutoRun.cs:304` 的 `num = on ? 0 : 1`）；扫码 2000+、业务 3000+、通信 5000+；轴类六段 `100/150/200/250/300/10000 + (int)a`（`AutoRun.cs:330-362` 逐区间核实）。新轴码 6001~6006，经 `LegacyCodeOf` 换算回遗留号。

评审 Needs fixes → 已修：`AxisLegacy(AxisFaultKind.None)` 原返回 `0` 是静默降级（`0` 不在任何遗留码段，最小 100，会以"合法号"面目进入 `AlarmRecord.LegacyCode` 和日志）。改为抛 `ArgumentOutOfRangeException`。同时把 `ForInput(p, false)` 的奇数偏移覆盖从单点扩到全部 180 点。

评审裁定 `AlarmCode.ToString()` **保留**：`object` 既有虚方法的覆写，不增 API 面；默认 struct `ToString()` 返回类型全名，对报警这种要靠号查手册的东西在日志里毫无用处。

**留待后续的信息落点**（已确认是分层设计而非丢失）：`AlarmCode.Text` 是目录项（一类事件，如"定位失败"），不含轴名；轴身份由 `LegacyCode == 250 + (int)a` 与 `AlarmRecord.AxisPositions` 承载，人类可读的带轴名 `Message`（如 "NG移载Y轴,定位失败"）由 Task 9 `RaiseAlarm` 与 Task 7 运动层拼。**Task 7/9 实现时需落实这一点**，否则加第二根轴后两条报警的 Message 会一样。

遗留文本标点与新文本的差异（"定位失败！" vs "定位失败"、"回零结束，检测到原点感应器没有信号" vs "原点无信号"）**不追平**：新系统新日志，`Text` 由目录定义，不复刻遗留拼接文本；`LegacyCode` 才是与历史对照的键。

### Task 6: IO 总线与接线表 — 完成

BASE `9e7ef69` → HEAD `fba9167`
- `6ea849f` feat: IO 总线快照/提交语义与可配置接线表
- `fba9167` fix: 同 tick 同点位调度改为后调度者生效，并注明接线目标输入不接受 SetInput

产出：`Core\Io\IIoBus.cs`(15 行，五成员，与 brief 一字不差，**接口面最小**：`SetInput`/`ScheduleInput`/`SetInputChangeTick` 只在 `SimulatedIoBus` 具体类上，`TickScheduler` 只见 `IIoBus`)、`Simulation\WiringMap.cs`(36 行)、`Simulation\SimulatedIoBus.cs`、`IoBusTests.cs`(8 Fact)。全量 54 通过。

**快照语义三条时间线经评审逐行推演确认成立**：① `SetInput` 写 `_inputs`、`Read` 只读 `_readView`，`_readView` 只在 `BeginSnapshot` 由 `Array.Copy` 刷新 → 快照后 `SetInput` 下 tick 前不可见；② `Write` 写 `_writeBuf`、`ReadOutput` 读 `_outputs`，`BeginSnapshot` 不碰 `_outputs` → 未提交输出在快照里也不可见；③ `Commit` 先 `Array.Copy(_writeBuf,_outputs)` 再按 `Links` 令 `_inputs[(int)to]=_outputs[(int)from]`，故接线值要等下个 `BeginSnapshot` 才进 `_readView`。

**输出保持（latch）语义**：`_writeBuf` 从不清空，工站本 tick 不写某输出则 `Commit` 原样重提上 tick 值。这是 PLC 输出寄存器常规语义，且意味着安全侧要关输出**必须显式 `Write(false)`**，`SafeOutputs.TurnOffAll` 据此实现。

**修掉的缺陷（我裁定，评审给复现）**：`ApplyScheduled` 原为倒序遍历 + `RemoveAt`，列表靠前的项在倒序中后写入 → 同 tick 同点位多次调度时**先调度者赢**，反直觉且依赖无人会去想的实现细节（将来改成正序行为会静默翻转而测试全绿）。改为正序遍历按序应用（后调度者天然覆盖）+ 局部 `due` 收集下标 + 倒序 `RemoveAt`。补 `ScheduledInput_SameTickSamePoint_LastScheduledWins`，旧实现下会红（`Expected: False / Actual: True`），已端到端复现。

**已裁定不改的四项**（不要在后续任务重开）：
1. **`WiringMap.Links` 每次 get 都 `_links.ToArray()`，`Commit` 每 tick 分配一次** —— link 数是个位到几十条，net48 gen0 小数组，20ms 节拍下不可测；改成缓存会给目前无状态的 `WiringMap` 引入第二数据源与失效逻辑。**留到 Task 15 端到端性能验收有实测再说**，改法是预生成 `INPUT[] _tos` / `OUTPUT[] _froms` 扁平数组。
2. `WiringMap_DoesNotPropagate_BeforeCommit` 不加反向断言 —— 与 `WiringMap_PropagatesOutputToInput_OnCommit`（预置 false 再断言 true）成对，后者已能抓"永远不传播"。
3. **接线目标输入会被 `Commit` 每 tick 覆盖**（接线压过本 tick 的 `SetInput`）—— 物理上正确（被接线的点在真机上没有外部源）。配置错误时表现为"信号闪一下就没、无任何报警"，校验需要"哪些点是外部设备输入"这份与接线表同源的知识（Spec R1 待定），**Task 6 做不了，落点是 Task 15 `ScenarioRunner.Build` 装配接线表时**。校验内容：① 任一 `link.To` 不得在外部设备输入集内；② 任一 `INPUT` 被多条 link 指向时显式报错。
4. **`SetInputChangeTick` 回退不重放已应用的调度项**（应用即从 `_scheduled` 移除）—— 当前无真实调用者，计划里 Task 13 `ReplayPlayer` 是拿录制好的 `TickRecord` 序列逐 tick **比对**，不是 seek 驱动。**将来真要做 seek，必须重建 `SimulatedIoBus` 并重灌整段调度表与输出镜像，单靠回退 tick 不够。**

### Task 7: 运动系统 — 完成

BASE `fba9167` → HEAD `595cfe7`
- `33de87f` feat: 运动系统抽象与可注入故障的仿真实现
- `174da71` fix: 定位下发中止进行中的回原，Stop 清回原完成标志
- `595cfe7` fix: 复位报警与回原超时不再吞掉注入的故障，回原超时参数校验

**计划先行修正**（`c25eb83`）：预检时发现 `IMotionSystem` 缺 `void Poll()` 但 Task 10 调度器第 7 步要调 `motion.Poll()`（计划 :1554），而 `IVisionSystem`/`IDeviceChannel` 都有 `Poll()`。补进接口，与两者对称。

产出：`Core\Motion\IMotionSystem.cs`（15 个成员，每个带一行遗留方法映射注释）、`Simulation\SimulatedMotionSystem.cs`、`MotionTests.cs`(10 Fact)。全量 64 通过。

**接口最终形状**：`Enable/IsEnabled`、`MoveAbsolute(axis, pos, rate)`/`IsMoveDone`/`IsMoveFaulted(out AxisFaultKind)`、`Stop`/`EmergencyStop`、`StartHome(axis, timeoutMs)`/`IsHomeDone`/`IsHomeFaulted(out)`、`GetPosition`/`SetSoftLimit`/`ClearAlarm`、`Poll`。仿真专用（`SetMoveDuration` 默认 200ms、`SetHomeDuration` 默认 500ms、`InjectFault`）**只在具体类上，不进接口**。

**两轮修复的三个真缺陷**（都出在我给的规格上）：
1. **`MoveAbsolute` 不清回原状态 → move 永久不完成**（我发现）：`PollAxis` 的 `if (s.HomeActive) { ... return; }` 在末尾无条件 `return`，home 未完成时下发定位，move 分支永远被跳过；等 home 自己完成时位置被写成 0，目标静默丢失。修成与 `StartHome` 对称清 `HomeActive/HomeDone/HomeFault`。补 `MoveDuringHome_AbortsHomeAndCompletes`。
2. **`Stop` 不清 `HomeDone`**（实现者提出）：与 `EmergencyStop`/`ClearAlarm` 行为不一致，"回原完成后 Stop"仍报 `IsHomeDone == true`。补 `s.HomeDone = false;` 与 `Stop_AfterHomeDone_ClearsHomeDone` 测试。
3. **`ClearAlarm` 清 `PendingFault` → "注入故障→复位→重试"丢失故障**（评审发现，**根因是我写错了规格**）：评审实测 `InjectFault → ClearAlarm → MoveAbsolute → Poll` 得到 `fault=none, done=True, pos=50`；并证明把测试里 `ClearAlarm` 那行删掉 `FaultThenRetry` 照样全绿。遗留对应物 `GTN_ClrSts`（`GTS_800_Card.cs:1219`）只清驱动状态位，与"尚未发生的故障"无关。删掉该行，补 `InjectedFault_SurvivesClearAlarm`。**同理 `PollAxis` 的 home 超时分支也不清 `PendingFault`**：这一次是超时失败，注入的故障留给下一次动作（真机上超时与传感器无信号是两个根因，吞掉后者会让 Task 14/15 在超时边界附近看到错的故障种类）。超时仍赢。

**最终语义（后续任务不可改）**：
- `PendingFault` 一次性、`Poll` 空转不消耗（move 未激活时直接 return）、急停不清、`ClearAlarm` 不清、超时不清。
- `PollAxis` 判定顺序：home 超时 → home `PendingFault` → home 完成；move `PendingFault` → move 完成。`>=` 比较（边界归入"已满足"）。
- `StartHome(timeoutMs <= 0)` 抛 `ArgumentOutOfRangeException`。
- `Stop` 不产生新故障、**也不消除既有故障标志**，复位须经 `ClearAlarm`。
- `StartHome` 清 `HomeFault`（否则超时后重新回原会立刻读到旧故障），`MoveAbsolute` 清 `MoveFault`。
- home 完成置 `Position = 0`（对应遗留 `SetEncoder`/`SetCommander` 置零）。
- `SetMoveDuration`/`SetHomeDuration` 是**整机级**（非轴级），`rate` 不参与时长计算。

**`PollAxis` 的结构约束**：home 分支末尾的 `return` 会跳过其后所有分支；新增动作类型必须在各分支入口显式互斥清理，不能只在末尾追加 `if`。已写成方法头注释。

**工具教训（每次做变异验证必读）**：`Copy-Item -Force` 还原文件会保留备份的旧 `LastWriteTime`，`dotnet test` 的增量构建据此跳过重编译，于是**测的是变异后的旧 DLL**。我做变异验证时踩了这个坑——注入回归后 1 红，还原后仍 1 红，差点误判成真 bug。**变异验证后必须 `dotnet build -t:Rebuild` 或 touch 文件再跑**。

### Task 8: 视觉与设备通道 — 完成

BASE `595cfe7` → HEAD `d37ef1a`
- `699aefb` feat: 视觉与设备通道改为发起加轮询，仿真按脚本返回
- `1cd4a7e` fix(plan): Task 8 补齐设备未脚本化与 payload 泄漏的测试，接口加 TryGetFailure
- `d37ef1a` fix: 未脚本化不再走时钟推进，失败原因与结果分字段，设备侧补 TryGetFailure

产出：`Core\Vision\{IVisionJob, IVisionSystem}.cs`、`Core\Devices\{IDeviceJob, IDeviceChannel}.cs`、`Simulation\ScriptedVision.cs`、`Simulation\ScriptedDeviceChannel.cs`、`VisionDeviceTests.cs`(6 Fact)。全量 70 通过。

**接口最终形状**：
- `IVisionJob`：`IsCompleted` / `Success` / `Result`（**只在 `Success` 为真时有值，其余为 `null`**）/ `TryGetFailure(out reason)`。
- `IVisionSystem`：`IVisionJob Start(string itemName, string recipe)`、`Poll()`。
- `IDeviceJob`：`IsCompleted` / `Success` / `Payload`（**只在 `Success` 为真时有值，其余为空串**）/ `TimedOut` / `TryGetFailure(out reason)`（与 `IVisionJob` 对称，**修订时新增**）。
- `IDeviceChannel`：`IDeviceJob Start(string command, int timeoutMs)`、`Poll()`。
- 仿真专用（`Enqueue`、`PendingCount`、`SetMoveDuration` 式的时长注入）只在具体类上，不进接口。

**仿真语义（Task 14/15 依赖，不可改）**：
- `Start` **按名字校验脚本队首**（视觉按 `itemName`、设备按 `command`），不匹配时**不出队**，返回 `Start` 返回时即已完成、`Success=false` 的 job，`TryGetFailure` 原因以 **`未脚本化: ` 前缀**开头（这是写进接口契约的，Task 9 可依赖）。**不做向前查找**——向前查找会让"跳过一次调用"变成静默用掉别人的条目，正是要防的故障。
- 零时长条目仍在**下一次 `Poll`** 完成，不同步完成（保证所有 job 完成时刻落在 tick 边界）。
- `_active` 用倒序 `for` + `RemoveAt(i)`；job 移除后 `IsCompleted` 仍为 true。
- 设备**超时优先于脚本完成**，`duration == timeoutMs` 判超时；超时时 `_failureReason = "超时: " + command`。
- **超时后脚本条目已被 `Start` 出队**，重试会拿下一个条目（要模拟"重试后成功"需脚本写两条）。
- `Start(command, timeoutMs <= 0)` 抛 `ArgumentOutOfRangeException`；`null` clock 抛 `ArgumentNullException`。
- `PendingCount` 暴露未消费脚本条目数，**Task 15 跑完场景应断言为 0**（多余条目原本完全静默）。

**修掉的三个缺陷**（评审做了 7 组变异实验）：
1. **`UnscriptedCall_FailsFast_RatherThanHanging` 是空洞测试**（M1 变异：改成"60 秒后失败"仍全绿，因为测试自己先 `Advance(60s)` 再 `Poll`）。改为不推进时钟、不 `Poll` 就断言 `IsCompleted`，并补设备侧 `UnscriptedDeviceCall_FailsFast`（此前设备未脚本化**完全无测试**）。
2. **超时 job 的 `Payload` 泄漏脚本内容**（实测 `"OK1"`）：契约说超时时内容无意义，遗留 `TestFunction.cs:124-125` 在超时分支主动 `_testStr = ""`。改为 `Success ? _payload : string.Empty`。
3. **`Result`/`Payload` 失败时仍非空**，使 `if (result != null)` 会把错误串当坐标用。改为失败时 `null` / 空串，原因只经 `TryGetFailure` 取。

**遗留事实（Task 9 依赖）**：视觉失败在遗留里**没有可用报警号**——`CCDItems` 是空枚举（`PCMotion\UseDefine\CCD\CCDItem.cs:42-47`），`AutoRun.cs:321-325` 的 `4000+(int)CCDItems` 分支是死代码；`CCDFunction.cs:162` 调 `ErrorShow(item)` 时 `item` 类型就是空的 `CCDItems`。设备超时对应 `AutoRun.cs:311-315` 的 `5000+(int)TCPName`，由 `TestFunction.cs:128` 的 `ErrorShow(tcp)` 触发。





## Task 9 工站契约 — 完成（提交 1c666ab + 3894ad6，计划 22b469b）

产出：`src\PCMotion.Core\Logging\{LogLevel,LogEntry,ILogSink,NullLogSink}.cs`、`Core\Stations\{LaneState,IStation,StationContext,StepStationBase}.cs`、`tests\PCMotion.Core.Tests\StationContractTests.cs`（12 Fact）。全量 82 通过。

- `IStation` 九成员：`Id`/`LaneCount`/`DisplayName`/`Lanes`/`Init`/`HomeReset`/`Tick`/`OnFault`/`OnResume`/`IsHomeDone`。`Lanes` 必须在接口上（R3：调度器卡步检测与回放读它）。
- `StationContext` 无状态、**无 lane 参数**（每工站一个）；`RaiseAlarm(code,msg,lane,step,AXIS? axis)` 显式传流道号（R2）。
- `StepStationBase.Tick` 顺序固定：`_current = ctx` → `_stationTicks++` → 遍历 lane 兜底同步 `StepEnteredTick`（步号变了才写）→ `OnTick(ctx)`。**兜底必须在 `OnTick` 之前**，`Lanes_AdvancedByDirectWrite_StartsWithTimer` 锁住它。
- `Goto` 无条件重写 `StepEnteredTick`（同一步号重发也重算），`Goto_SameStep_ResetsTimer` 锁住。
- `StepElapsed` 用 `_stationTicks - StepEnteredTick >= ctx.TicksFor(ms)`，不碰墙钟（R4）。
- `WaitUntil` 在工站上、不在 `StationContext` 上（ctx 每 tick 新建不持状态）。
- `Goto`/`RaiseAlarm`/`StepElapsed` 入口 `CheckLane`，`laneCount <= 0` 构造即抛 `ArgumentOutOfRangeException`。
- `StationContext.RaiseAlarm` 对 `AlarmCategory.Axis && !axis.HasValue` 抛 `ArgumentException`：轴类遗留号要 `+ (int)axis`，漏传会得 6004，而遗留 `ErrorShow(int)` 没有 6001~6006 分支、现场查历史对不上。
- 测试里调 `Goto` 需经 `ProbeStation.GotoFromTest`（`Goto` 是 protected，`22b469b` 已同步计划）。

评审确认非问题：`StepEnteredTick` 两处更新自洽（五条序列推演）；`WaitUntil` 首次调用当 tick 记起点；`_current` 暂存让回放能复现 `At`/`LegacyCode`/`InputSnapshot`，前提是**回放方每次进站都先调 `Tick(ctx)`/`OnFault(ctx)`（Task 13 brief 必须写）**。

不补的测试：`HomeReset` 清 `_waits` —— 防御性措施，构造场景代价大于收益，测试不锁。

---

## Task 10 确定性 tick 调度器（eb78419 + ea172c1）

产出：`src\PCMotion.Core\Scheduling\TickResult.cs`、`Scheduling\TickScheduler.cs`、`Core\Machine\ISafetyEvaluator.cs`、`Machine\SafetyResult.cs`、`tests\PCMotion.Core.Tests\SchedulerTests.cs`。全量 **96 通过 0 失败**（`--filter SchedulerTests` 单跑 14 例 = 10 Fact + 1 Theory×4）。

tick 十二步顺序（`TickScheduler.cs:84-128`）：① 时钟采样 ② `_io.BeginSnapshot()` ③ `if (_safety != null) _safety.Evaluate()`（异常原样冒泡，不吞） ④ `EStopped`：只 `_io.Commit()`、不 Poll 不跑站、仍推进时钟 ⑤ `alarms.HasActive && Current != Faulted` → `FaultAll` ⑥ `else if (Current == Homing || Current == Running)` → `ExecuteStations` ⑦ 三个 `Poll()` ⑧ `_io.Commit()` ⑨ `if (!faulted) AccumulateStuck(tick)` ⑩ `_clock.Advance(tickMs)` ⑪ `_tick = tick + 1` ⑫ 返回 `TickResult`。

`FaultAll`：`TryTransition(Faulted)` 失败不伪造转换、不放宽转换表，记 `LogLevel.Error`「报警时整机无法转入 Faulted，已停站待上层处理：」+reason，工站照样停跑、`OnFault` 照样调。

卡步：`LaneTracking { LastStep, UnchangedTicks, Primed }`，首次观测 `Primed = true; UnchangedTicks = 1;`；同 step `++`；`> StuckThresholdTicks`（默认 500）告警；去重键 `HashSet<(StationId, int, int)>` = `(station.Id, lane, step)`。

`MaxTickDuration` 用独立 `Stopwatch`，只做性能观测，不参与业务判断。构造 `stations == null` 抛 `ArgumentNullException`、`tickMs <= 0` 抛 `ArgumentOutOfRangeException`、`_stations = (IStation[])stations.Clone()`。

**我复核抓到的三处缺陷（首版 eb78419）**：

1. **缺执行门控**——只挡了 `EStopped`，`Idle`/`Ready`/`Paused`/`Faulted`（报警已清）照样跑工站。后果具体：`Paused` 时 `SafeOutputs` 已关灯，工站下一拍又写回 true；`Faulted` 时等复位却还在推进。
2. **去重键用消息串**——`msg` 含动态 `UnchangedTicks`，每 tick 都不同，`_warnedStuck.Add(msg)` 次次成功，等于没去重、`StuckWarnings` 每拍长一条。
3. **M1 变异（`Evaluate` 移到 `BeginSnapshot` 之前）没被测到**——可实现者称"构造不出可观测差异"。实际可构造：`SetInput` 写 `_inputs`、`Read` 读 `_readView`、`_readView` 只在 `BeginSnapshot` 刷新。

修复（ea172c1）后四条变异全红：M1 快照时序 → `Safety_SeesThisTicksSnapshot_NotThePreviousOne`；M2 去门控 → `NonHomingAndRunning_DoNotTickStations` 四个 InlineData 全红；M3 去重键换消息串 → `StuckWarning_IsRecordedOncePerStep`；M4 报警后继续跑 → `AlarmMidTick_StopsRemainingStations`。

**M2 第一次没抓到的教训**：原有测试要么在 `New(...)` 里显式转 `Homing`，要么直接 `ForceEmergencyStop`，**没有任何测试站在 Ready/Paused/Faulted/Idle 上跑过**。补 `[Theory]` + `AdvanceTo(m, state)`（`Faulted` 走 `Homing → Faulted`，是转换表里唯一合法路径）。

**实现者两处正确判断**：① `AlarmMidTick_StopsRemainingStations` 原稿从默认 `Idle` 起跑并断言 `Faulted`，但转换表没有 `Idle → Faulted`，改成 `Idle → Homing → Ready → Running` 三步起跑（"运行中报警"更贴近真实），其余五条断言逐字未动。② 实现者首份报告自称"急停期间三个 Poll() 照常跑"是**错的**，`TickScheduler.cs:119-122` 的 `else` 分支一直只有 `_io.Commit()`。

遗留未测（认可不补）：安全评估抛异常必须冒泡 —— 任务书未要求，`Tick()` 里确实没 try/catch。

同步计划的提交：`64ccc59`、`f0dde34`、`131e6b3`、`21f4039`、`3898785`(spec)、`7a279b4`、`4d59e36`、`e90bdd1`、`a78e802`、`6666a2e`。

### Task 10 评审（review-10，结论 Approve，3 条 Minor）

评审逐条验证了 19 项，包括：全文件只有一处 `Stopwatch` 且只写观测字段、无 `DateTime`/`Random`/`GetHashCode`/`Task`/`Thread`、所有字典只 `TryGetValue`/`Add` 从不枚举（迭代顺序进不了可观测输出）、`stations` 是 `Clone()` 的定长数组按声明顺序 for、`Commit` 每 tick 恰好一次、`EStopped` 分支只做 `Commit`+`Advance`（时间继续走、输出仍落地，否则急停期间 `TurnOffAll` 永远提交不出去）、`FaultAll` 对**全部**工站调 `OnFault`（与 spec :619 一致，已 `Faulted` 的站也要在新报警这一刻再停一次轴）、`Faulted` 但报警已清时两条件皆假落到 Poll+`Commit` 不重复 `OnFault`、`>` 而非 `>=`（`StuckStation_IsWarned_OnlyAfterThreshold` 卡在边界两侧）、`StationsExecuted` 在 `Tick` 返回后、报警检查前 `++` 所以"报了数就真跑过"、`Advance` 在 `_tick+1` 之前且异常时两者都不执行。

**评审认可不改的 Minor**：
- `Tick_RecordsMaxDurationPerStation` 只断言键存在（计划明确如此）。加 `Thread.Sleep` 会把墙钟引入测试，为锁一个纯性能观测的"取最大值"细节，代价大于收益。
- `StuckThresholdTicks <= 0` 无 setter 校验。内部配置、不来自外部输入，按"只在系统边界校验"不处理。
- `_warnedStuck` 从不清空（复位后重卡同一 step 不再警告）：刻意防日志刷屏，同一步骤重复卡住是同一个问题。

**评审发现、我判定必修的两条**（`f8202d8`）：

1. **卡步计数在门控不通过时仍累加**（评审 M1，真缺陷）。`if (!faulted) AccumulateStuck(tick)` 与"工站真的跑了"无关：`Idle`/`Ready`/`Paused`/`Faulted`（报警已清）时 `executed == 0`、`faulted == false`，照样每拍 +1。后果：整机停在 `Paused` 十秒，`StuckWarnings` 就喷一遍所有工站的"卡在 step N"假告警，而工站根本没在跑。修成 `tickedAll = !faulted && executed == _stations.Length`，`if (tickedAll) AccumulateStuck(now, tick);`。判据必须用"所有站都跑完"而不是 `executed > 0`：中途报警那拍 `executed` 是 1 但也得冻结。
   - 配套测试由评审留在工作区（`{ StuckThresholdTicks = 5 }` + 39 拍 + `Assert.Empty(s.StuckWarnings)`），**它是真的会红** —— 证实了缺陷，也证实 `EStopped_DoesNotAccumulateStuckTicks` 只盖了 `EStopped` 一条分支。

2. **卡步告警日志二次读时钟**（评审 M2）。`At = _clock.Now` 绕过了 `Tick()` 开头的采样。全 tick"时间不变"的保证靠的就是只采一次。改成 `AccumulateStuck(TimeSpan now, long tick)`，调用点传 `now`。现在 `VirtualClock` 只在 `Advance` 里变所以结果一致，但接上 `SystemClock` 或未来有人在累积前插一个 `Advance` 就会错拍。

**我另外加的两条**：
3. **构造期拒绝同名工站**：`_maxTickDuration` 与 `_laneTracking` 都以 `StationId` 为键，两站同名会静默互相覆盖（最大值取错、卡步计数串台），症状是"某站永远不卡步"或"某站耗时忽大忽小"，排查时联想不到构造参数。`HashSet<StationId>` 扫一遍，重复抛 `ArgumentException`。测试 `DuplicateStationId_IsRejected`。
4. **`AlarmMidTick_StopsRemainingStations` 补 `Assert.Equal(1, r.StationsExecuted)`**：这一位在 UI 上会显示"本拍跑了几个站"，之前没有断言锁它。

变异验证：把 `tickedAll` 改回 `!faulted` → `NonHomingAndRunning_DoNotTickStations` 四个 data row 全红；`-t:Rebuild` 重建后 104/104 全绿。

**最终状态**：`f8202d8`，全量 104 通过 0 失败，`SchedulerTests` 15 例（11 Fact + 1 Theory×4）。我复核 `TickScheduler.cs:58-62`（`HashSet` + `ArgumentException`）、`:97/:117/:128-129`（`tickedAll` 判据）、`:200`（签名）逐行确认。

---

## Task 11 工站注册表（5a86440）

产出：`src\PCMotion.Core\Stations\StationDescriptor.cs`（18 行）、`StationRegistry.cs`（64 行）、`tests\PCMotion.Core.Tests\RegistryTests.cs`（48 行，7 Fact）。全量 103 通过。

`StationRegistry`：`static readonly StationDescriptor[] _all`（14 项，内联初始化）、`All`、`TotalInstances`（每次 `Sum`，不缓存——避免"表改了数字没改"）、`ModuleName(StationId, int lane)`（单流道返回纯名、双流道返回 `(lane + 1) + "轨道" + DisplayName`）、`Find`（线性扫描，未登记抛 `ArgumentOutOfRangeException("id")`）。

**注册表 14 项**（顺序即执行顺序）：`Pick 取料移栽 1`、`NgBelt NG皮带 1`、`InBelt 进料皮带 2`、`CodeBelt 扫码皮带 2`、`LcdBelt1 LCD测试皮带1 2`、`LcdBelt2 LCD测试皮带2 2`、`BlackBelt 黑卡测试皮带 2`、`BlackBuf 黑卡测试皮带缓存 2`、`CamBelt Cam测试皮带 2`、`CamBuf Cam测试皮带缓存 2`、`LightBelt 白卡测试皮带 2`、`LightBuf 白卡测试皮带缓存 2`、`OutBelt 出料皮带 2`、`AdbInit ADB初始化 2`。12×2 + 2×1 = 26 实例。

### 评审（review-11，Approve，14 条中文名逐条核对全一致）

评审把 14 个 `DisplayName` 逐条对照 `PCMotion\自动AutoPro\*.cs` 的 `[Description]` 核对，全部逐字一致，并特别确认：`NG` 大写、`LCD` 全大写、`Cam` 首字母大写其余小写（非 `CAM`/`cam`）、数字半角紧跟"皮带"无空格、"缓存"两字齐全。

**评审的独立发现（都有价值）**：
- 目录里**没有** `09LCDBeltBuf.cs`（`08BlackBeltBuf` 直接跳到 `10CamBelt`），14 个带数字前缀的工站文件与 14 个 `StationId` 一一对应，不存在漏登记的遗留工站。
- `BletNum` 的真实路径是 `PCMotion\UseDefine\Consts.cs:18`，**不是**任务书写的 `PCMotion\Classes\Consts.cs`。
- 遗留 `AutoRun.cs` 有两套 `ModuleDec` 规则：public `ActionFunction[]` 字段走 `:205` 的 `$"{(j + 1)}轨道{_name}"`（带"轨道"），非 public 字段走 `:138` 的 `_name + (j + 1)`（**不带"轨道"**）。所有工站的 `Action` 字段都是 public，所以 `:205` 是适用规则，注册表的 `ModuleName` 与之对齐。
- `ModuleName` 的 lane 越界异常与 `StepStationBase.cs:180-184` 的 `CheckLane` **逐字相同**（类型/参数名/消息），任务书那句"异常类型退化"没有依据。
- 静态初始化无风险：内联初始化器只分配 14 个 POCO，无可能抛异常的语句，不存在 `TypeInitializationException` 粘滞失败。
- `01Pick.cs`/`02NGBelt.cs` 确是标量 `public static ActionFunction Action`，其余 12 个是 `ActionFunction[Consts.BletNum]`——单/双流道划分依据扎实。

**我判定要补的两条**：
1. **`DeclarationOrder_IsFixed` 只钉首、次、末三项**——中间任意两项对调（如 `BlackBelt`/`BlackBuf` 颠倒）时，`Has14Stations`、`TotalInstances_Is26`、`TwoStations_AreSingleLane` 全部照绿，因为总数和流道数都没变，只有整机节拍变了。改成 `Assert.Equal(new[]{ ...14 项... }, ids)` 全序列比较。
2. **14 个中文名只有 2 个被 `ModuleName` 测到**——中文名是图纸、电柜标签、培训材料上的同一个词，改错不会报错只会让现场对不上。加 `DisplayNames_MatchLegacy` 逐个钉死 14 条。

**评审认可不改的**：`All` 暴露底层数组的只读视图（可强转后改写）——工程内无跨程序集调用方，风险低；`TotalInstances` 每次现算（争议点其实是它根本不会变，现算只是 14 次加法）；`StationDescriptor` 未校验 `lanes > 0`/空名（数据全来自源码常量，防御性冗余）。

**评审指出的设计缝（已写进 Task 15 的计划）**：`StationRegistry` 在 `src\` 下**没有任何消费者**——`TickScheduler.cs:48` 接 `IStation[]`，`ScenarioRunner` 从 `AddStation` 收集实例，两者都不从注册表派生。于是"注册表顺序即执行顺序"这个权威没有任何机制强制。Task 15 的 `Stations_FollowRegistryOrder` 把"照 `All` 的顺序造站"钉住：按 `StationRegistry.All` 循环 `AddStation(new DummyStation(d.Id, d.Lanes, ...))`，断言 `r.Stations.Select(s => s.Id)` 与注册表序列相等、`Sum(LaneCount) == TotalInstances`。

**任务 11 新增测试（合计 8 Fact）**：`Has14Stations`、`TotalInstances_Is26`、`TwoStations_AreSingleLane`、`DeclarationOrder_IsFixed`（全序列）、`DisplayNames_MatchLegacy`（14 条）、`ModuleName_SingleLane_IsPlain`、`ModuleName_DualLane_HasLanePrefix`、`All_CoversEveryStationId`。

**实现者报告的违规**：为跑自己的验证对他人未提交的 `SchedulerTests.cs` 做过单文件 `git stash push` 再 `pop`。文件已完整还原，但这属于"不要动工作区里别人的改动"。已记录；后续派任务时重申。

### Task 11 评审补充与测试补强（e28af2c）

评审（review-11）结论 Approve，14 个中文名逐条对照遗留 `[Description]` 全部一致，并额外核实出三条事实：目录里没有 `09LCDBeltBuf.cs`（`08` 直接跳 `10`）；`BletNum` 真实路径是 `PCMotion\UseDefine\Consts.cs:18`（任务书写的 `Classes` 是错的）；遗留 `AutoRun.cs` 的 public 字段分支（`:205`）带"轨道"前缀、非 public 分支（`:138`）不带，而所有工站 `Action` 字段都是 public，所以 `:205` 是适用规则。

我判定补两处覆盖缺口：
1. `DeclarationOrder_IsFixed` 原只钉 `ids[0]`/`ids[1]`/`ids[13]`，中间任意两项对调时 `Has14Stations`/`TotalInstances_Is26`/`TwoStations_AreSingleLane` 全绿（总数和流道数都没变，只有节拍变了）。改为全 14 项序列比较。
2. 14 个中文名只有 2 个被 `ModuleName` 测到。加 `DisplayNames_MatchLegacy` 逐个钉死。

变异：对调 `LcdBelt1`/`LcdBelt2` → `DeclarationOrder_IsFixed` 红（增强前会绿）；`LCD测试皮带1` → `LCD测试皮带一` → `DisplayNames_MatchLegacy` 红。全量 120 通过。

评审认可不改：`All` 暴露底层数组的只读视图（无跨程序集调用方）；`TotalInstances` 每次现算（14 次加法）；`StationDescriptor` 未校验 `lanes > 0`/空名（数据全来自源码常量）。

**评审指出的设计缝**（已写进 Task 15 计划 `Stations_FollowRegistryOrder`）：`StationRegistry` 在 `src\` 下零消费者——`TickScheduler` 接 `IStation[]`、`ScenarioRunner` 从 `AddStation` 收集，两者都不从注册表派生，"注册表顺序即执行顺序"这个权威没有任何机制强制。

---

## Task 12 安全评估与安全输出（7797a70 + 70037e5 + eedb7cf）

产出：`src\PCMotion.Core\Machine\SafetyEvaluator.cs`、`src\PCMotion.Core\Alarms\SafeOutputs.cs`、`tests\PCMotion.Core.Tests\SafetyTests.cs`。全量最终 137 通过。

最终签名 `SafetyEvaluator(IIoBus io, IMotionSystem motion, MachinePhaseMachine machine, IClock clock, ILogSink log = null)`。**不接 `AlarmCenter`**：安全门只记日志（B5）、急停走 `EStopped` 不走 `Faulted`，两者都不进报警中心，留着就是永不使用的依赖。**要接 `IClock`**：`LogEntry.At` 是 `TimeSpan`，不填恒为 0，同一秒几十条日志没法排序。

### 三条不可动摇的规则

1. **急停先无条件 `_machine.EmergencyReleased = false`，再 `ForceEmergencyStop()`**。因为 `ForceEmergencyStop()`（`MachinePhaseMachine.cs:60-70`）对已是 `EStopped` 的状态直接 `return`、不碰这个标志。于是「按下 → 松开（置 true）→ 再按下」之后，第二次按住期间它仍是 true，操作员能把整机拉回 `Idle`。`Evaluate()` 每 tick 都跑，清零写在这里才盖得住第二次及以后。测试 `RepeatedEmergency_WhileHeld_KeepsReleasedFalse`。
2. **`SafeOutputs.TurnOffAll` 只 `Write(false)` 不 `Commit`**。提交归调度器在 tick 末尾统一做；自己提交会提前把写缓冲落到输出镜像，与调度器本 tick 稍后写同一槽位的工站输出争用。
3. **安全门只暂停、不断电**。门开时人就在机器旁边，让夹紧气缸断电磁阀松脱、把料掉下来，比保持夹持更危险。遗留 `SafeSenser()` 返回 false 也只让 `AutoRun=false`，输出保持原样。真正的"关输出"在人工 `Pause()`（Task 15）里。**我在派任务时一度把这个搞错，让实现者去查"门开为什么不关输出"，查了半小时——错在我的测试前提，不是实现。**

### 评审（review-12，结论 Needs fixes）与我的裁定

**I1「安全输出集不完整」——部分采纳。** 评审查证属实：`OUTPUT` 枚举里 128 处气缸、28 个流道/皮带转动、10 个光源，`SafeOutputs.All` 只列 4 项。而且遗留 `PauseStop()`（`AutoRun.cs:375-384`）按 `OutputParamsList[i].PauseStop` 筛选，该标志默认 `false`（`PCMotion\Motion\IOClass.cs:39`）、加载逻辑（`MotionMain.cs:213-243`）也不反序列化它——**遗留现场实际一路输出都不关，`PauseStop()` 是空操作**。所以新实现那 4 项连"照抄遗留"都算不上，是新增的。
  - **不扩清单**：气缸急停该断电还是保持，取决于单控阀（断电泄压复位）还是双控阀（断电保持原位），是机械设计事实，没有电气图纸就是拍脑袋。
  - 已写成 spec 风险项 **R10**（`ac19c38`），标 P0 待现场确认；`SafeOutputs.cs` 注释改为"新系统新增的最小已确认集，不是完整清单"。
**I1 的第二点「工站边 tick 边写会盖掉安全写的 false」——驳回。** 门开那拍 `Evaluate()` 先把状态转 `Paused`，调度器执行门控随后看到 `Current == Paused` 跳过工站，本拍只有 `TurnOffAll` 写的 false 进 `_writeBuf`。缝隙不存在。
**I2「测试没有判别力，删掉 `EmergencyReleased = false` 仍是 118 绿」——实测驳回。** 我亲自删掉那行跑 `SafetyTests`：1 红 14 绿，红的就是 `RepeatedEmergency_WhileHeld_KeepsReleasedFalse`。实现者的记录是对的，评审错了。
**M2 急停解除不记日志——采纳**。遗留 `MainForm.cs:1545` 记了 `Remind: 急停解除!`。补 `Write(LogLevel.Info, "急停解除")`（沿检测，不是每拍），测试 `EmergencyRelease_LogsInfoOnce` 断言恰好 1 条。
**M3 注释不准确——采纳**。原注释称"遗留 PauseStop 标志覆盖的那一组输出"和"这里提交会让工站读到一半的输出镜像被换掉"，两句都错（前者实际什么都没覆盖；后者 `Write` 只写 `_writeBuf`、快照与写缓冲物理分离）。
**M5 缺整机链路测试——采纳**，拆成两条：`DoorOpen_WhileRunning_PausesAndKeepsOutputs`（门开→Paused、工站不跑、输出保持 true）与 `EmergencyStop_WhileRunning_TurnsOffOutputsInSameTick`（急停→EStopped、工站不跑、输出 false）。两条一起才说明白"开门与急停的区别"，单看任何一条都会让人以为两种停机行为一样。
**M6 `HomeTimeoutMs` 可能与测试跨度同量级——采纳**，改 30000，让 `Assert.False(motion.IsHomeDone)` 只可能因为急停而成立。
**不采纳**：`Assert.False(a.HasActive)` 恒真——对，但它是回归保护（将来有人误加报警会红），恒真有恒真的用途；`Reason` 字段无消费者——它是 `SafetyResult` 的语义字段，Task 15 与将来 UI 要显示"为什么停"。

### 收尾事故

实现者改注释时误删了 `TurnOffAll` 的 null 守卫，已补回。另有一次"门开那拍 `TurnOffAll` 没被调用"的误报，根因是他自己多处编辑失误（刷新压平转义、拆括号丢行）造成的噪音，不是进程内状态污染。

`StepStationBase` 的 `Init` 必须调用，否则 `Lanes` 为 null、`Tick` 抛异常——`OutputWritingStation` 这类测试桩也要在构造函数里 `Init`（或用 `base(id, lanes)` 后由调度器/测试调 `Init`）。

---

## Task 13 逐 tick 记录与回放比对（8fb62b4 + 9d6dab8）

产出：`src\PCMotion.Simulation\TickRecorder.cs`（357 行，`TickRecord` + 手写 JSON 编解码）、`ReplayPlayer.cs`（91 行）、`tests\PCMotion.Core.Tests\ReplayTests.cs`（200 行，14 用例）。另给 `TickScheduler.cs` 加了 6 行只读 `Stations` 访问器（记录器要按"添加顺序 × 流道展平"取步骤，调度器不暴露工站数组就做不到）。全量 134 → 137（Task 12 收尾后）。

### 三条格式纪律（手写 JSON 的硬约束）

1. **`now` 用总毫秒整数**，不用 `hh:mm:ss` 分量——`hh` 只有 0~23，跑过 24 小时静默回绕。
2. **`alarms` 存遗留报警码数字串**，不存消息文本——消息是中文、可能带引号或反斜杠，手写拼接要转义，转义写错就是坏 JSON。`AlarmRecord.LegacyCode` 本身就是 `string`，直接用。
3. **行分隔一律 `'\n'`，绝不用 `StringBuilder.AppendLine()`**——Windows 给 `\r\n`、Linux 给 `\n`，同一份录制在两台机器上 diff 全红。

### 比对语义

`Matches` 比 `Tick`/`State`/`Steps`/`Inputs`/`Outputs`/`Alarms`，**不比 `Now`**（它由 `tick × tickMs` 唯一决定，比它等于重复比 `Tick`）。但 `Now` 仍要序列化，由 `JsonRoundTrip_PreservesNow` 单独锁。

**回放器每次进站必须先调 `station.Tick(ctx)`（或 `OnFault(ctx)`）再读 `Lanes`/比对**：`StepStationBase` 把 `StationContext` 暂存在私有字段供 `RaiseAlarm` 取 `Now`/`LegacyCode`/`InputSnapshot`，不先调 `Tick` 拿到的是上一拍的上下文，甚至可能是 `null` 抛 `InvalidOperationException`。

### 实现者自报的两条偏离（我接受）

1. **测试数 133 不是 129**：任务书 Step 1 只给 9 个 `[Fact]`，他另加 4 条堵变异缺口（`Records_AreImmutableSnapshots` 等）。
2. **改了 `TickScheduler.cs`**：加只读 `Stations` 访问器，纯读、不改行为。**注意：Task 10 刚被评审过这个文件，此改动记在案。**
3. **两个解析 bug 由开发期测试发现**：`Bracketed` 用 `LastIndexOf` 会跨到后面字段；`ParseLine` 数字字段把逗号一起解析进去。已修，有往返测试兜底。

### 我发现并让他补的缺口

`Matches_Detects*` 系列全是一条记录，**证明不了 `Tick` 被比较**——实现者自己也观察到"第一组变异把 `Tick` 和 `State` 比较一起误删且全绿"。补 `Matches_DetectsTickDifference`：构造 `Tick=5` 与 `Tick=6`、其余字段全同的两条记录，断言 `Matches` false。删掉 `Tick` 比较后仅该测试红。全量 134。

### 变异验证（5 组全红）

去 `State` 比较；换 `AppendLine()`；`now` 改 `hh:mm:ss`（5 条红）；`Capture` 不拷贝数组（补测试后才红）；报警不按本拍新增截取（同上）。

---

## Task 15 端到端场景验收（6c88094，计划原文 + 我修的报警基准）

`ScenarioRunner` 220 行、`EndToEndTests` 182 行、6 个测试。全量 **147 通过 0 失败**。

### 实现者交回时是 1 红，根因是实现缺陷不是测试缺陷

`TwoRuns_ProduceIdenticalRecords` 失败在 `withAlarm.Length == 1`。实现者把报警基准取成"本拍 tick 之前"：

```csharp
var alarmCountBeforeTick = Alarms.Records.Count;   // Step() 里
var result = Scheduler.Tick();
Recorder.Capture(Scheduler, Io, Alarms, alarmCountBeforeTick);
```

测试在 tick **之外** `Alarms.Raise(...)`，所以基准已经包含它，`Capture` 认为本拍新增 0 条，`withAlarm` 为空。

**这是真缺陷不是写法问题**：Task 10 的 R5 已经明确承认"界面/安全/外部通道在两次 Tick 之间置位的报警"是合法场景，`TickScheduler` 第 5 步专门处理它。如果记录器只认"tick 期间产生的"，tick 间隙的报警不属于任何一拍，回放会静默丢掉这段历史——而两次运行丢得一样，`Matches` 也检测不出来。

修法：`ScenarioRunner` 自持 `_recordedAlarmCount`，基准取"上次记录到的位置"，Capture 之后更新；报警中心被 `Clear()` 后 count 回退，靠 `if (_recordedAlarmCount > Alarms.Records.Count) _recordedAlarmCount = 0;` 复位。

变异：把基准换回 `Alarms.Records.Count` → `TwoRuns_ProduceIdenticalRecords` 红；还原 + `-t:Rebuild` 后 147 全绿。

### 实现者残留

`ScenarioRunner.Step()` 和 `EndToEndTests` 里各有一段写 `%TEMP%\diag.txt` 的调试代码，已删。

### 六条测试各锁什么

- `FullCycle_ReachesAllStates_UnderOneVirtualSecond`：Idle→Homing→Ready→Running→（注入报警）Faulted→Idle→Homing→Ready→Running→Paused→Running 全链路，且虚拟时间 < 1 秒（证明仿真不靠真实等待）。
- `EmergencyStop_OverridesRunning_AndRequiresHoming`：急停当拍进 EStopped；松开只置 `EmergencyReleased` 不自动恢复；释放后仍不能直接 `Running`，必须先回原。
- `TwoRuns_ProduceIdenticalRecords`：两次独立运行逐拍记录完全一致（`ReplayPlayer.Matches`），且一条报警只落在新增它的那一拍。
- `PauseResume_ContinuesFromCurrentStep`：`Pause()` 当场熄灯（证明 `Pause` 里那行 `Io.Commit()` 不可省）；`Resume()` 后各流道步号不倒退（B1）。
- `Home_DoesNotBecomeReady_UntilEveryStationDone`：慢站（50 tick）未完成前不得 Ready，完成后才 Ready。这是遗留 `AllHomed()` 的等价物——遗留判据是 `ActionList[i].RunStep < 100`，新系统用工站自己的 `IsHomeDone`。
- `Stations_FollowRegistryOrder`：按 `StationRegistry.All` 造站后，调度器执行序列与注册表序列逐项相等、`Sum(LaneCount) == TotalInstances`（26）。钉住"注册表顺序即执行顺序"这个权威——它没有任何机制强制，改了不报警、只会让整机节拍悄悄变。

### 未覆盖（我认可）

`Step()` 里 `Machine.TryTransition(Homing→Ready)` 的时机是"tick 返回之后"，所以记录里那一拍的 `State` 是 `Homing`、下一拍 `TickResult` 才是 `Ready`。回放比对看的是记录之间是否一致，不受影响；但如果将来要用录制推断"哪一拍完成的回原"，会差一拍。已记在此，暂不改。

---

## 整分支最终评审与收尾（412d0ae）

评审范围 `0330a0f..6c88094`，59 提交 / 70 文件 / 6307 行。结论：2 Critical + 5 Important，修完 C1、C2 可作基线。

### C1 安全门 —— 两个问题，其中一个是重大发现

**发现**：`PCMotion\UseDefine\Consts.cs` 里 `public static readonly bool UseSafeDoor = true;`，而 `SafeSenser()` 是
`return Consts.UseSafeDoor || (前 && 后 && 右 && 左);` —— **短路后整句恒为 true，遗留现场四扇门一扇都没查过**。
评审说"遗留检查四扇门"是照字面读代码，没查常量的值。所以新系统补四门检查**不是回归、是修复**，但现场行为会变严（调试开盖会被停机），必须告知。已写 spec R11。

**真缺陷**：`SafetyEvaluator` 只读 `INPUT.前安全门`。已改为遍历 `{前, 后, 左, 右}`，日志带具体门名。

**真缺陷**：开门只在 `Running` 时暂停，`Homing` 时不停。已加 `Homing → Idle`：回原没有可续跑的中间态，恢复只能是重头 `HomeReset`；不给 `Homing → Paused`，因为 `Paused` 的"恢复"是从当前步继续，混在一起会让 `Resume` 对"回原被打断的站"做错事。遗留对应语义是开门置 `AutoHome = false`。

**连带**：`SafetyTests.New()` 与 `ScenarioRunner` 都只置了 `急停` 与 `前安全门`，其余三门默认 false（= 全开）。补到四门后 `DoorOpen_WhileNotRunning_LogsNothing` 从 `Homing` 起跑会变红，改为从 `Ready` 起跑（`Homing` 已属"要中断的流程"）。

### C2 零工站假 Ready

`AllHomeDone()` 对空集返回 true。`ScenarioRunner.Build()` 加零工站拒绝。**这不是仿真便利设施的洁癖**：真机上"先接一部分工站"或"配置读空"都会命中。

### I5 回放比对 —— 根因比评审描述的更糟

评审说"比较器被弱化时测试仍绿"。实测根因：**全部 `Matches_Detects*` 都只造 1 条记录，而 `Sample()` 有 2 条**，`Matches` 在 `_records.Count != other._records.Count` 就返回 false，字段比较一次都没跑。这五条测试（含 Task 13 我补的 `Matches_DetectsTickDifference`）**全是空的**。

重写：`DiffersAtTick0(...)` 造 2 条记录只改第 0 条一个字段；补 `Matches_DetectsOutputDifference`（此前 `Outputs` 完全没有差异测试）；补 `Matches_IdenticalSamples_Match`——没有它，"永远返回 false"的 `Matches` 能通过全部差异测试。

变异：删 `Outputs` 比较 → `Matches_DetectsOutputDifference` 红；`Matches` 恒 false → 4 红（含 `EndToEndTests.TwoRuns`）。

### I2 架构测试只有负面清单

补 `Core_ReferencesOnly_BaseClassLibrary`，白名单 `mscorlib`/`System`/`System.Core`/`netstandard`/`System.Runtime`。负面清单挡不住"顺手引一个第三方包"。

### I3 / I4 / I1 → 记为风险与后续工作，不改代码

- **R12**：轴定位失败"重试一次"（遗留 `AxMoveClass.cs` case 40 `MoveNum++`）在 `IMotionSystem` 上无原语。重试前是否 `ClearAlarm`、间隔多少、失败后是否回原都依赖真机驱动，现在拍脑袋必返工。
- **R13**：`WiringMap` 是代码内硬编码而非 spec §4.6 要求的独立配置，且当前场景用空表；`Commit` 会覆盖被接线的输入点。外置成文件 + `Build` 校验留在接真机前。
- **I1**：单站空转调试路径（一站 + 假站补位）机制阶段不做，写进 spec §9。

### B2 等待基准：注释错，实现对

`ScenarioRunner.ResumeAll` 原注释"每次起机/恢复都重置工站的等待基准"，但 `OnResume` 不重置任何东西。实际效果靠 `_stationTicks` 只在工站 tick 时递增——暂停期间工站不 tick，`WaitUntil`/`StepElapsed` 天然不计暂停时间。改注释说明真实机制。

### 收尾测试数
147 → **156**（+4 门与回原中断、+1 启动前 Idle 转换、+1 零工站、+1 输出差异、+1 相同样本匹配、+1 引用白名单）。四组新变异全部变红并已还原复跑。

---

## 2026-12-05 补记：步骤跳转追踪与步骤枚举

spec §4.4 承诺「基类补上步骤计时/超时/跳转追踪」「每站把裸数字换成 `enum Steps : int`」，
此前只落地了步骤计时与超时，跳转追踪与枚举两项缺失。本次补齐。

### 新增 `StepTransition` 与 `RecentTransitions`

`StepStationBase` 为每条流道维护一个容量 8 的环形缓冲，`Goto` 与「子类直接写 `Lanes[i].Step`」
两条路径都会记录 `From`/`To`/`AtTick`/`ElapsedTicks`。同号 `Goto`（只重置计时）不算跳转，不记录。
`HomeReset` 清空历史。`RecentTransitions` 返回拷贝，调用方拿不到内部缓冲。

### `DummyStation` 步骤号改为枚举

`const int Step*` → `enum Steps : int`，显式写死数值（现场日志与回放记录里是整数，改值会让历史对不上）。
新增重复值测试：`const int` 撞号编译器不报，枚举至少能被测试抓住。

### 明确不改的部分

工站步骤**不改为状态机**。整机层 `MachinePhaseMachine` 已经是转换表状态机，那层需要「非法转换必须被拒绝」；
工站步骤跳转是工艺表达（重试回跳、跨段跳转都合法），转换表会退化成随时要破例的约束。
spec §4.4 与 §6 YAGNI 的原判断成立，本次只是把承诺的框架改进补齐。

### 测试数
156 → **165**（+8 跳转追踪、+1 枚举重复值）。五组变异全部变红并已还原复跑：
停留时长恒 0 → `Goto_RecordsElapsedTicksInPreviousStep` 红；
环形缓冲不推进队头 → `History_KeepsOnlyMostRecent_AndStaysInOrder` 红；
同号 `Goto` 也记录 → `Goto_SameStep_DoesNotRecordTransition` 红；
`HomeReset` 不清历史 → `HomeReset_ClearsHistory` 红；
枚举加撞号值 → `DummyStation_StepEnum_HasNoDuplicateValues` 红。

## 2026-12-06 跨工站流水（`docs/superpowers/plans/2026-12-06-cross-station-pipeline.md`）

> 补记：计划执行期间只落了代码与测试，本节在收尾时一次补齐。

**结论：8 个 Task 全部落地，228 = 165 + 63，0 warning / 0 error。** B11–B20 与 5 条 Review Focus 逐条核对见下，全部有测试锁住；唯一例外是 B17，它是「报警时什么都不做」，没有一行现存代码可以在不新增功能的前提下改坏，只做了用例、没做变异（见末节）。

### 任务进度

| Task | 产出 | 提交（短哈希） | 用例 |
|---|---|---|---|
| 1 `Workpiece` 判定与检测记录 | `Workpieces/Workpiece.cs` | `060859c`、`9eb1f7e`、`a0d2589` | `WorkpieceTests` 7 |
| 2 位置表 | `Workpieces/WorkpieceTracker.cs` | `b3b8efb`、`0fdc89b`、`2837a50` | `WorkpieceTrackerTests` 20 |
| 3 `StationContext` 工件 API | 五个方法 + 未接线统一抛 `InvalidOperationException` | `2ad5d54`、`b7620ff` | `StationWorkpieceTests` 10 |
| 4 在检作业队列 | `StepStationBase.TrackJob` / `DrainCompletedJobs` | `9599937`、`83356b7` | `StepStationJobQueueTests` 6 |
| 5 `TickScheduler` 接线 | 构造期按 `LaneCount` 注册 + 每拍 ctx 透传 | `75e382a`、`bece3ac` | `SchedulerWorkpieceWiringTests` 4 |
| 6 录制与回放 | `TickRecord.Workpieces`、`"wp"` 字段、`ReplayPlayer` 比较 | `e3136e0`、`bfa1e86`、`9378509`、`f099aa6` | `ReplayTests` 新增 7 |
| 7 `ScenarioRunner` 与端到端 | 暴露 `Workpieces`、回原清表、`Step` 一拍 | `79e0ea2`、`bb0ff2a`、`eba20cc`、`a9f7e5c`、`13ecbfd` | `PipelineTests` 8 + `Step_AdvancesExactlyOneTick` 1 |
| 8 文档同步 | `AGENTS.md` §4 / §5.2 / §6 + 基线 spec §4.3 补注 | `391e220` | 0 |

计划对各 Task 的期望依次为 7 / 20 / 10 / 6 / 4 / 4 / 5（共 56 例），实际 7 / 20 / 10 / 6 / 4 / 7 / 9（共 63 例）。多出的 7 例全部来自下节的缺陷修复，不是范围扩张。

### 执行中修掉的 7 处缺陷（6 个提交）

| 缺陷 | 根因 | 锁住它的用例 |
|---|---|---|
| `NgReason` 不记录「先 Pass 后 Fail」的原因 | 写入条件写成 `if (State == Pending)`，而进入判定前 `State` 已可能是 `Pass` | `WorkpieceTests.Judge_False_AfterPass_StillRecordsReason` |
| 一次 `Step()` 推进两拍 | `Step()` 先调 `Scheduler.Tick()`、再调 `Recorder.Capture(...)`，后者内部也 tick，返回值与录制错位 | `EndToEndTests.Step_AdvancesExactlyOneTick` |
| `Home()` 返回后位置表不空 | 只在回原 tick 前 `Clear()` 一次；`Homing` 期间调度器仍推工站，工站上件会写回 | `PipelineTests.Home_StationPlacedWorkpieceDuringHoming_TableIsEmptyAfterReturn` |
| 未接线时 `TryTransfer` 抛错类型不对 | 先判 `to == _id` 再取 tracker；spec §5.3.1 要求未接线时五个方法都抛 `InvalidOperationException`，且优先于参数校验 | `StationWorkpieceTests.NoTracker_AnyWorkpieceCall_ThrowsInvalidOperation` |
| 录制解析不认转义引号与方括号 | 手写扫描只按裸字符切分，`A"B]C` 这类 ID 无法往返 | `ReplayTests.JsonRoundTrip_PreservesSpecialCharsInWorkpieceId` |
| 含 `}` 的 ID 截断记录 | 行边界扫描不跳过字符串字面量，`A}B` 被当成记录结束 | `ReplayTests.JsonRoundTrip_PreservesBraceInWorkpieceId` |
| 以反斜杠结尾的 ID 被误判缺收尾引号 | 收尾引号要求「零个反斜杠」，实际应为「偶数个」 | 同一 `PreservesSpecialChars` 用例的 `A\` 样本 |

### 变异验证（2026-12-06 收尾补做）

计划要求每个 Task 做一次变异验证，执行期间未留记录。收尾时对 Task 1–7 各补一组，实测结果：

| # | Task | 改坏点 | 实测变红的用例 |
|---|---|---|---|
| M1 | 1 | `Judge` 每次失败都覆盖 `NgReason` | `WorkpieceTests.Judge_False_RecordsFirstReasonOnly` |
| M2 | 2 | `TryPlace` 删掉 `_placement` 去重 | `WorkpieceTrackerTests.TryPlace_SameWorkpieceAgain_ReturnsFalse` |
| M3 | 3 | `TryTransfer` 先摘源、再校验目标 | 3 个：`TryTransfer_IllegalTarget_ThrowsBeforeTouchingSource`、`TryTransfer_WhenDownstreamOccupied_ReturnsFalseAndKeepsUpstream`、`Pipeline_DownstreamOccupied_UpstreamNeverReleases` |
| M4 | 4 | `DrainCompletedJobs` 只看队尾 | `StepStationJobQueueTests.Drain_FiresInStartOrder_WhenCompletingOutOfOrder` |
| M5 | 5 | `TickScheduler.NewContext` 不传 tracker | 7 个：`Scheduler_PassesTrackerToStationContext` + 6 个 `PipelineTests` |
| M6 | 6 | 录制写出 `"wq"` 而非 `"wp"` | 4 个：`TickRecord_SerializesWorkpieces_BetweenStepsAndInputs`、`FromJsonLines_RoundTripsWorkpieces`、两个特殊字符往返用例 |
| M7 | 7 | 删掉 `Home()` 循环后的第二次 `Clear()` | `Home_StationPlacedWorkpieceDuringHoming_TableIsEmptyAfterReturn` |

七组均为「改坏 → 全量测试变红 → `git checkout` 还原」，还原后复跑 228 例全绿。

### B11–B20 核对

| 条目 | 落点 | 结论 |
|---|---|---|
| B11 移交同一引用 | `StationWorkpieceTests.TryTransfer_MovesSameInstanceToDownstream`、`Pipeline_UpstreamReleasesBeforeVerdict_DownstreamSeesLateNg`（均 `Assert.Same`） | 锁住 |
| B12 迟到结果可见 | `Pipeline_UpstreamReleasesBeforeVerdict_DownstreamSeesLateNg`：移交后 `wp.Judge(false)`，下一拍下游读到 `Ng` | 锁住 |
| B13 位置表唯一事实源 | `TryPlace_SameWorkpieceAgain_ReturnsFalse`（工件唯一）、`TryPlace_OccupiedSlot_ReturnsFalseAndKeepsFirst`（槽位唯一）、`Active_IsOrderedByStationThenLane` | 锁住；未做 `Active` 遍历式去重断言，语义等价 |
| B14 目标占用返回 false、两侧不变 | `TryTransfer_WhenDownstreamOccupied_ReturnsFalseAndKeepsUpstream`、`Pipeline_DownstreamOccupied_UpstreamNeverReleases` | 锁住 |
| B15 回调按发起顺序 | `Drain_FiresInStartOrder_WhenCompletingOutOfOrder`（后发先至不得越过） | 锁住 |
| B16 回原清空位置表与在检队列 | `Home_ClearsWorkpieceTable`、`Home_StationPlacedWorkpieceDuringHoming_…`、`HomeReset_ClearsQueue_AndNoCallbackFires` | 锁住 |
| B17 报警不清位置表 | `Alarm_DoesNotClearWorkpieceTable`、`OnFault_KeepsQueue` | 锁住（无变异，理由见末节） |
| B18 ID 唯一、重号抛 | `Create_RejectsDuplicateAndBlankId`（重复 / `null` / 空串）、`TryPlace_ForeignWorkpiece_Throws`（同 ID 的另一实例抛 `ArgumentException`） | 锁住 |
| B19 录制含工件 ID、旧录制容错 | 序列化顺序用例、缺字段容错用例、往返用例、特殊字符往返用例、长度不一致用例 | 锁住 |
| B20 Core 不新增 UI 引用 | `ArchitectureTests.Core_ReferencesOnly_BaseClassLibrary`（正面白名单）、`Core_DoesNotReference_UiOrVendorAssemblies`（反向扫描） | 锁住 |

### Review Focus 5 条

| # | 问题 | 落点 | 结论 |
|---|---|---|---|
| 1 | `Create` 空串 / `null` | `Create_RejectsDuplicateAndBlankId` | 当场抛 `ArgumentException` |
| 2 | 回原时队列有未完成作业 | `HomeReset_ClearsQueue_AndNoCallbackFires` | 清空、不触发回调 |
| 3 | 同一工件对同一槽位 `TryPlace` 两次 | `TryPlace_SameWorkpieceAgain_ReturnsFalse` | 第二次返回 `false`，不覆盖成自己 |
| 4 | 相邻两拍 `"wp"` 与 `"steps"` 长度不一致 | `Replay_WpLengthDiffers_MismatchesWithoutThrowing` | 解析不抛，`Matches` 判不匹配 |
| 5 | `TryTransfer` 目标被同 tick 另一上游先填满 | `Pipeline_DownstreamOccupied_UpstreamNeverReleases`（与 B14 同源） | 先到成功；后到 `false` 且上游不动 |

### 计划回填

`2026-12-06-cross-station-pipeline.md` 的 45 处执行 checkbox 已全部回填为 `[x]`（此前只生成了 checkbox、未执行勾选）。

### 未覆盖与遗留

- **B17 无变异**：见上，它是「不做某事」，只能等后续有人误加清表代码才会变红。
- **15 个工站迁移**（spec 风险 P5）：工站迁移时若忘记 `TryTransfer`，工件会停在上游，CT 不降反升，只能靠卡步检测（`StuckThresholdTicks`）发现；迁移时须逐站验收。
- **真实工站工艺接口**未开始，仍在本仓库范围之外。


### 2026-12-06 整分支评审修复

评审由 code-reviewer 于 `daa68cc..75664c5` 完成，结论「With fixes」；8 个 Important 全部落地，测试数 228 → 239。

| 项 | 问题 | 修复 | 提交 | 变异验证 |
|---|---|---|---|---|
| I1 | 旧录制缺 `"wp"` 解析成全空数组，新录制是 N 个空串，同一场景旧/新录制 `Matches` 必 false | 按 `steps.Length` 补空串；`AppendString` 对控制字符写 `\uXXXX`；`ParseString` 支持 `\u` 转义 | 1b4aff2 | 3 组，红 2 / 1 / 1 |
| I2 | `_jobs.Clear()` 在 `OnHomeReset` 之前，「钩子可统计在检件数」落空 | 清空移到钩子之后 | a4c0044 | 1 组，红 1 |
| I3 | `Home()` 不清 Homing 期间新登记的作业，Ready 后队列残留、迟到回调写已作废工件 | 回原结束逐站 `DiscardPendingJobs()` | a4c0044 | 1 组，红 1 |
| I4 | `Scrap(reason)` 丢原因 | 加 `ScrapReason` 字段 | 5c7315d | 1 组，红 1 |
| I5 | `TryPlace` 对外部实例静默 `false`；`new Workpiece(null,0)` 在 Dictionary 处抛空引用 | 构造器校验空 ID；外实例抛 `ArgumentException`；`Tests` 只读包装 | 5c7315d | 2 组，红 1 / 1 |
| I6 | `TryTransfer` 回滚分支不可达、返回值未查 | 改 fail-fast 抛 `InvalidOperationException` | 5c7315d | 不可变异（分支不可达），评审同判 |
| I7 | `Home()` 第一次 `Clear()` 无用例锁 | `Home_ClearsBeforeFirstHomingTick` | a4c0044 | 1 组，红 1 |
| I8 | B12 迟到结果未走 `TrackJob → Drain → Judge` 链路 | `Pipeline_UpstreamBlockedByDownstream_JobStillSettlesVerdict` | 9c4ff1c | 1 组，红 1 |

文档同步：spec 回填 6 处实现偏差（Create 签名、外实例拒绝、清空顺序、两次清表、缺 wp 规则、B16/B19 验收）；plan 回填文件结构与 Task 7 用例数；AGENTS §4.1 文件数；`SchedulerWorkpieceTests.cs` 更名 `SchedulerWorkpieceWiringTests.cs`；`Recorder_Flattens*` 两例迁入 `ReplayTests`。

未做（记录）：`TickRecorder.cs` 453 行，按 §4.1 是拆分信号，留待录制格式再变动时拆分；其余 Minor 不修。
