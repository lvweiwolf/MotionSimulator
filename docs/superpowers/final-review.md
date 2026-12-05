# 整分支最终评审 — `runtime-mechanism-core`

> **命名变更（2026-12-05）**：本仓库已由 `PCMotionCore` 更名为 `MotionSimulator`，
> 三个工程同步更名为 `MotionSimulator.*`。本文是更名前的历史记录，正文保留原样：
> 文中的 `PCMotion.sln`、`PCMotion.Core`、`PCMotion.Simulation`、`PCMotion.Core.Tests`
> 分别对应现名 `MotionSimulator.sln`、`MotionSimulator.Core`、`MotionSimulator.Simulation`、
> `MotionSimulator.Core.Tests`；单独出现的 `PCMotion` 及 `PCMotion\...` 路径仍指遗留工程。

评审对象：`runtime-mechanism-core` @ `6c88094`（62 提交，含 15 个任务实现 + 15 次计划/规格同步修订）
评审方式：通读全部生产源码与测试断言 + 7 次变异 + 5 个探针 + 遗留代码对照。评审期间未修改任何被跟踪文件。

---

## 一句话结论

**不能直接交付，但只需修 2 处（C1 安全门/气压只接一路、C2 零工站空集恒真自动 Ready）就能作为"运行机制基线"合入**——这两处都是"代码没坏、接真实装置就会坏"的缺陷；另有 5 条 Important 建议在接第一个真实工站前处理完（空转调试台、B8 无原语、墙钟无守卫、安全门映射缺配置点、测试缺口 M5/M7）。除这些之外，我实测确认的架构边界、确定性、报警码继承、回原判据、暂停继续语义都是真成立的，不是"看起来对"。

---

## 六个问题的回答

### Q1 架构边界是否成立？——**成立（我物理验证过），但测试只拦一半**

- `PCMotion.Core.csproj` 只 `Reference Include="System"` + `System.Core`，`OutputType=Library`，net48。探针读取 `Assembly.Load("PCMotion.Core").GetReferencedAssemblies()` = `mscorlib, System.Core, System`。
- **物理不可越过**：我给 `Simulation` 加了一行 `System.Windows.Forms.Application.OpenForms.Count` → **编译失败 CS0234**（Simulation.csproj 没有 Forms 引用）。所以"Simulation 依赖 Core 方向单向 + Simulation 不能碰 UI"是编译器保证的，不是约定。
- **`Core → Simulation` 反向依赖拦不住**：`ArchitectureTests.cs` 的两条断言都是**负面清单**（"引用里不含 Forbidden"），没有任何断言说 Core 不能引用 Simulation。给 Core 加 `<ProjectReference Include="..\PCMotion.Simulation\...">` 后 Forbidden 列表依然全过。同理，`System.Threading`、`System.Diagnostics`（墙钟）、`Microsoft.Cci` 之类**根本不在黑名单里**，Core 里写 `Thread.Sleep` 或 `DateTime.UtcNow` 架构测试一条都不会红——只有去读 `SystemClock.cs` 才能发现。架构测试约束的是"用了哪个程序集"，不是"用了哪个 API"。
- Core 源码实扫：`DateTime` 只出现在注释；`Stopwatch` 只在 `SystemClock.cs:11` 与 `TickScheduler.cs:157`（后者纯观测，见 Q2）；无 `Random`/`Thread`/`Task.`/`GetHashCode`。
- 台账已记录的"Core 空程序集时架构测试是空真"我复核了：`ArchitectureTests.cs` 对空程序集确实恒真，但这不产生误判（它只在存在违规引用时才会红），真正的问题是上面的**方向缺失**。

### Q2 确定性是否成立？——**成立，且我用两条独立路径验证了"变红"**

- `TickScheduler.Tick()`（`src\PCMotion.Core\Scheduling\TickScheduler.cs:97-146`）：`now = _clock.Now` 只取一次 → `BeginSnapshot()` → `Evaluate()` → 推工站 → `Poll()` → `Commit()` → 推进时钟。工站内所有计时来自 `ctx.Now` 与 `ctx.Tick`，不看墙钟。
- **仿真时钟确实取代了真实等待**：`EndToEndTests` 全链路在 <1 虚拟秒内完成，`dotnet test --no-build` 全套 147 例约 0.08 s；探针里 105 拍状态机转换 + 报警停机在 `Stopwatch` 0 ms 内跑完。
- 字典/哈希/浮点检查：`foreach` 只遍历 `_map.Links`（`WiringMap.Links` 按数组顺序）和 `_axes`（数组）；`Dictionary` 只做 `TryGetValue/Add`，从不遍历；`Rewind` 用元组键同理。无 `double` 参与判定。
- **唯一的外来不确定性是我实际测出来的**：`TickScheduler.cs:157-163` 的 `Stopwatch.StartNew()` + `sw.Elapsed > prev` → 写入 `MaxTickDuration`。这个值"每台机器、每次运行都不同"，但它不出现在 `TickResult`、不进 `TickRecorder` 记录、不参与任何业务分支，属设计内的性能观测。**结论：逐 tick 记录一致（`ReplayPlayer.Matches` 不比耗时），确定性成立。**

### Q3 遗留语义是否被正确继承？——**B1/B4/B5/B10 实测成立，B2/B8 只做到"接口层"，工作站层没原语**（详见清单 C1/I3）

- **B10 报警码**：探针实测 `AlarmCatalog.ForInput(p, on)` 与 `LegacyAlarmCodes.Io(p, on)` 在 **180/180** 上取值完全相同；`ForInput(INPUT.急停,true)` = `1006 急停感应失败`，与遗留 `1000 + 2*(int)Input + (on?0:1)` 算术一致。
- **B5 安全门只记日志**：`SafetyEvaluator` 不持有 `AlarmCenter`（构造签名里根本没有，`src\PCMotion.Core\Machine\SafetyEvaluator.cs:22-36`），门开时只 `_log.Write(Warn)` 并把 Running → Paused；实测报警中心记录数为 0。
- **B1 暂停从当前步继续**：`StepStationBase._lastStep` 兜底同步 `StepEnteredTick`（`StepStationBase.cs` 的 `Tick` 首段），`Goto` 无条件重写计时，`OnResume` 默认空实现 → 恢复后不重入当前步、不重置计时。我变异成"门开打断 Homing"时 `PauseResume_ContinuesFromCurrentStep` 会红，说明这条链是被测试钉住的。
- **B4 回原完成判据**：`ScenarioRunner.AllHomeDone()` 遍历所有工站 `IsHomeDone`，替代遗留 `ActionList[i].RunStep < 100`；`Home_DoesNotBecomeReady_UntilEveryStationDone` 用 50 tick 慢站钉住了"未完成不得 Ready"。
- **B8 定位失败重试一次**：仿真层支持（`InjectedFault` 在 `PollAxis` 中**一次性消费**，第二次 `MoveAbsolute` 正常完成——`MotionTests.FaultThenRetry_SucceedsOnSecondAttempt`）。但**框架层没有"重试一次"的原语**，工站必须自己写 `RetryCount` 分支，`StepStationBase` 只提供 `Lanes[l].RetryCount` 字段，没有帮助方法，也没有任何测试演示正确写法（见 I3）。
- **B2 恢复重设 Wait 基准**：`WaitUntil` 的键是指望工站自己用不同的 step 区分，`OnResume` 默认什么都不做。`StepStationBase` 没有 `ResetWait` 之类的方法，写新工站的人很可能写出"暂停 30 分钟后 Timeout 立刻触发"的 bug。

### Q4 测试判别力——**147 个里大多数是真锁，但**有两类系统性的空真**

- 台账记录 15 个任务都做过变异验证，我复核了其中 2 处最强的（M1 门逻辑、M2 记录器读输入）——确实会红。说明"删代码 → 红"这条路是通的。
- **但变异盲区有两个方向**：
  1. **删→红 ≠ 改语义→红**。例如 `TickRecorder` 把 `Trigger` 字段写成 `Step`，记录前后两次运行**都错得一样**，`Matches` 永远绿（`TwoRuns_ProduceIdenticalRecords` 只比两次运行，不比期望值）——这条我在台账 Task 13 里看到你说过"记录内容正确性没有独立断言"，**我同意，并额外发现这个错误不会被回放比对捕获**，因为录制器和比对器共用同一个"内容错位"。
  2. **比较器自身被弱化→绿**。M5：把 `ReplayPlayer.SameBools` 改成只比 `a.Length == b.Length`，147 全绿，`Matches_DetectsInputDifference` 本该红却过——说明"检测输入差异"这条测试依赖比较器实现细节，不是端到端的黑盒。**这与"回放比对是最终防回归手段"的设计目标相悖**（见 I5）。
- 我实做的 7 个变异结果见文末"实测记录"，其中**5 个存活**（M3/M4/M5/M6/M7）。

### Q5 15 个任务的接缝——**《StepStationBase `_current` 暂存》我确认安全，但其他三处有真漏洞**

- **`StepStationBase._current` 是否会在回放/RaiseAlarm 时拿到错上下文？——安全。** `_current` 只在 `Init/HomeReset/Tick/OnFault/OnResume` 入口赋值，而 `RaiseAlarm` 只在这些方法内部（或调用链内）被调用。`StationContext` 无状态（只持 tick/now 值类型与总线引用），`FaultAll` 里对全部站调 `OnFault(NewContext(...))` 也会刷新 `_current`。我通读了 5 个入口，没有"异步留存的 ctx"路径。
- **`StationContext` 每 tick 新建 vs 工站跨 tick 状态**：边界清楚（上下文一次性、状态在工站字段里），但记录器**默认把"ctx 只活一拍"当成了"工站也只活一拍"**：`DummyStationTests` 全部从 `HomeReset` 起跑，所以 demo 里能看到 4 条全绿，看到 `StationFaulted_StopsTheTick` 里每一步都是 step 0（探针实测 `distinctSteps=0`）。
- **`TickScheduler` 12 步的"第 5 步改了状态、第 6 步却按旧状态判断"**：`Tick()` 里第 1 步 `BeginSnapshot`、第 2 步 `Evaluate`（**可能改 `_machine.Current` 为 Paused/EStopped**）、第 3 步才 `if (_machine.Current != EStopped)` 决定推不推工站——**顺序是对的**（门控看的已是安全评估后的状态）。但 `_io.BeginSnapshot()` 在安全评估之前，而 `Evaluate` **只读**总线、不写，所以快照不会脏。`Commit` 之后 `AccumulateStuck` 读的是 `Lanes[l].Step`（工站内部状态），不是 IO，也没有"用了旧 IO"的窗口。**这一处我确认没问题**。
- **但零工站窗口成立**（见 C2）：`scenario.Build()` 传入 `new IStation[0]` 时，`AllHomeDone()` 空集恒真，`ScenarioRunner.Step()` 第一拍之后 `Machine.Current=Ready`，即使没回原。

### Q6 能否接真实工站？——**机制齐了，"接线"缺三样，其中两样会在真机上出事**

写 `01PickStation` 需要的东西：（a）`StepStationBase` 提供 `Goto/WaitUntil/RaiseAlarm/ctx.AxisDone/AxisFaulted`，齐；（b）`StationDescriptor` 有 `DisplayName`（中文名），但 `StepStationBase.DisplayName => _id.ToString()` 只能是 `"Pick"`，报警记录里的工站名会变成英文枚举名（Minor）；（c）`WiringMap` **代码里硬编码 6 条**（`src\PCMotion.Simulation\WiringMap.cs`），spec 4.6 明说"是独立配置文件，不是代码"——接真机时电气图纸一变就要重编仿真（Minor，但有符号成本）；（d）**B8 重试一次、B2 Wait 重置这两个每次都要用的模式，框架没给原语**，14 个工站会各写一遍各错一遍（I3）；（e）**空转调试台**：没有一条"不推工站也能把状态机从头走到 Running、看输出映射"的路径，现场调试第一件事就是"先不接工站，看 IO 对不对"（C2/I1）。如果把 C2/I1/I3 修了，接真机的返工成本就基本没了。

---

## Critical

### C1 安全评估只接一路门 + 只承接 Running，右/左/后门打开、Homing 中开门、气压丢失都不会停机
- **位置**：`src\PCMotion.Core\Machine\SafetyEvaluator.cs`（`Evaluate()` 用 `_io.Read(INPUT.急停)` 与 `_io.Read(INPUT.前安全门)` 两处）；对照 `PCMotion\自动AutoPro\AutoRun.cs:983-989`。
- **症状**：实测探针（Probe4）：把右门打开（`INPUT.右安全门=false`）其他门均闭 → `EmergencyActive=False DoorOpen=False ShouldPause=False State=Running`。遗留 `SafeSenser()` 是 `前&&后&&右&&左`（`Consts.UseSafeDoor = true`，`PCMotion\UseDefine\Consts.cs:30`），且包住 `AxHomeMove/AxMove/HomePro/AutoPro`——**回原过程中开门遗留会停，新框架只从 Running 暂停**（`SafetyEvaluator` 里 `doorOpen` 分支有 `if (_machine.Current != MachineState.Running) return false;`，Homing 不在内）。同理，`INPUT.设备气压检测` 在整个 Core 里没有任何消费者（全仓 grep 仅枚举定义）。
- **为什么是问题**：安全输入被弱化成了"前门 Running 专用"，而且弱化方向是"少停"——这是真机事故的经典形态（人能走进右门区域，机器认为没有门）。而且它不是"遗留没做我们也不做"，是"遗留做了我们没做"，属于 B5 的重写走样。
- **建议改法**：把安全输入表做成数据（`SafetyInputs { Emergency, Door[] = {前,后,左,右}, AirPressure }`），在 `Simulation` 里落成配置；`Evaluate()` 按 B5 语义：门开/气压低 → **所有非 Idle 状态**（含 Homing/Running/Ready）都暂停或禁止推进，只记日志不报警。至少把四个门与气压全部接上，并加一条"右门打开 → 不进 Running"的测试。

### C2 零工站（或所有工站都没回原）时 `AllHomeDone()` 空集恒真，第一拍就自动 Ready
- **位置**：`src\PCMotion.Simulation\ScenarioRunner.cs`（`Step()` 中 `if (_machine.Current == Homing && AllHomeDone()) TryTransition(Ready)`；`AllHomeDone()` 对空集合返回 `true`）。
- **症状**：探针（Probe2）：`new ScenarioRunner()` 不传任何工站，`Home()` 后一拍 → `Machine.Current == Ready`。这条路径同时是**空转调试台**的唯一出口。
- **为什么是问题**：任何"先接一部分工站、其余留待后续"的真实途径（14 个工站不可能一次接完）、任何"Build 但工站列表因配置为空"的现场误配，都会让机器以"全部已回原"的假象进入待启动。接真机后按启动就是带着未回原的轴运动。
- **建议改法**：`AllHomeDone()` 加"至少一个工站且全部完成"；`ScenarioRunner` 构造时要求 `stations.Length > 0` 或显式接受"空台位"并在 Ready 判定里排除；顺带提供一条明确的"空转调试"通道（如 `null` safety + 不需要工站的直通状态机 API），把"零工站跑通"从漏洞改成特性。

---

## Important

### I1 没有"空转调试"路径：所有仿真场景都必须起工站
- **位置**：`src\PCMotion.Simulation\ScenarioRunner.cs` 的 `Run(Build(...))` / `Build(stations, ...)`。
- **症状**：要验证"输出点位映射对不对、状态机能不能从头走通"，必须先造一堆 `DummyStation`；而 `DummyStation` 依赖 `INPUT` 触发信号（Probe1 实测 106 拍 `distinctSteps=0`，因为它等的 `INPUT.启动` 从未被置位）。
- **为什么是问题**：接真机第一阶段必然是"不接工站、先看 IO"，现在是"要么带假工站、要么改代码"；改代码的代价是评审不能覆盖真实运行路径。
- **建议改法**：`ScenarioRunner` 接受 `IStation[]` 为空 + 一个显式 `EmptyDebug` 模式（不自动 Ready，只推进状态机与 IO），并补一条端到端测试。

### I2 `Core` 里没有任何"墙钟/线程"守卫，架构测试方向缺失
- **位置**：`tests\PCMotion.Core.Tests\ArchitectureTests.cs`（只有 Forbidden 负面清单）。
- **症状**：变异实测——给 Core 加 `ProjectReference` 到 `Simulation` 不红；grep 才知道 Core 里不能写 `DateTime.Now`/`Thread.Sleep`/`Task`，写了架构测试也绿。
- **为什么是问题**：这条测试是"确定性"承诺的唯一机制性保障，方向缺失意味着最容易被无意打破的约束（某人在 Core 里写一行 `DateTime.Now` 做日志时间）不受保护。
- **建议改法**：加**正面**断言：Core 的引用集合必须**恰好**是 `{mscorlib, System, System.Core}`（多一个就红），并加一条源码级扫描（读 `src\PCMotion.Core\**\*.cs`，禁止 `DateTime.`/`Thread.`/`Task.`/`Stopwatch` 出现在 `SystemClock.cs` 之外）。

### I3 B8（定位失败重试一次）与 B2（恢复重设等待基准）在框架层没有原语
- **位置**：`src\PCMotion.Core\Stations\StepStationBase.cs`（`Lanes[l].RetryCount` 字段只被 `HomeReset` 清零，没有任何读取/自增的辅助）；`MotionTests.FaultThenRetry_SucceedsOnSecondAttempt` 只测了仿真层。
- **症状**：仿真层"注入故障只消费一次"的支持是真的（`SimulatedMotionSystem` 的 `PendingFault` 一次性），但工站侧要写"`if (ctx.AxisFaulted(...)) { if (Lanes[l].RetryCount++ < 1) { retry } else { RaiseAlarm(...) } }`"这种每个工站都要自己写一遍的代码，没有模板、没有测试示例。B2 更糟：`WaitUntil` 的计时基准是"进入这个 step 的拍数"，`OnResume` 默认空，重启后等待立刻超时。
- **为什么是问题**：14 个工站各写一遍 = 14 个各不同的 bug 形态，而且这些都是"真机上调试半天才发现"的类型（重试计数跨流道串味、等待计时跨暂停被算进去）。**这不是"工站工艺细节"，是运行机制的通用原语，在本次范围内。**
- **建议改法**：`StepStationBase` 加 `MoveAxisOrRetryOnce(...)`/`StartHomeOrRetryOnce(...)` 之类封装（内部管理 `RetryCount` 与 `Goto` 重置），或至少提供 `TryEnterStep/OnResume` 的重设等待演示；补两条分别锁 B2/B8 的工站级测试。

### I4 `WiringMap` 是代码不是配置，且缺"未知输出目标"校验
- **位置**：`src\PCMotion.Simulation\WiringMap.cs`（6 条硬编码 `Link`）；spec `docs\superpowers\specs\2026-11-30-runtime-mechanism-design.md:520-523` 明说"是独立配置文件"。
- **症状**：接真机就是要对照图纸改接线，改接线要重编；同时 `SimulatedIoBus.Commit()` 遍历 `_map.Links` 时**静默覆盖**由 `SetInput` 注入的点（台账已裁定为"配置校验落点 Task 15，未实现"），现场如果有人把某个输入接进映射表又用脚本驱动，脚本的值会无声消失。
- **为什么是问题**：这是"仿真与现场电气事实的映射"——它错了，所有仿真结论都不代表现场；而现场改它要重编，等于没人改。
- **建议改法**：`WiringMap` 改为构造期从外部文件（或至少静态数据文件）加载；`SimulatedIoBus` 构造期校验：映射目标若在脚本场景里被 `SetInput`，构造即抛（或 `SetInput` 对已接线点抛）。**这条与我前面对台账裁定的态度一致：我不反对"暂不实现"，但反对"合入基线后再补"，因为它是接真机的前置条件。**

### I5 回放比对是"自洽检查"而不是"正确性检查"，且比较器自身被弱化时测试不红
- **位置**：`src\PCMotion.Simulation\ReplayPlayer.cs`（`Matches` + `SameBools/SameInts/SameStrings`）；`tests\PCMotion.Core.Tests\ReplayTests.cs`。
- **症状**：变异 M5——`SameBools` 改成只比长度，`Matches_DetectsInputDifference` 与 `TwoRuns_ProduceIdenticalRecords` **全部绿**。而同一套比较器也是"两次运行一致性"的唯一判据：录制器把字段写错（如 `Trigger` 写成 `Step`）时，两次运行错得相同，比对依然绿。
- **为什么是问题**：设计文档把回放比对当作"确定性的最终证明"，但两条独立的失效路径（内容错位、比较器弱化）都不会红——"147 绿"对回放的保证比宣称的弱。
- **建议改法**：`ReplayTests` 加断言：把录制器输出**反序列化后与手工期望值**比对一次（哪怕只比一条 tick 的完整 struct）；`SameBools` 补一条"长度相同但内容不同"的用例，并让 `Matches_DetectsInputDifference` 用真实录制器生产差异（而非构造两个手写对象）。

---

## Minor

1. `StepStationBase.DisplayName` 返回 `_id.ToString()`（实测 `"Pick"`），中文名只在 `StationRegistry` — 报警记录/操作员界面会出现英文枚举名。
2. `INPUT`/`OUTPUT` 的 `[Description]` 与成员名无一致性断言（变异 M4：改错 Description 147 全绿）；`EnumExtraction` 只比 `Enum.GetNames` 的黄金序列。
3. `OUTPUT` 枚举里没有三色灯/蜂鸣器输出（前 20 项都是指示灯/光源/请求）；接真机时报警声光无落点。
4. `ScenarioRunner` 在 `Step()` 之后才 `TryTransition(Ready)`，那一拍记录的 `State` 是 `Homing`（台账已记，我确认不影响比对，但录制推断回原完成点会差一拍）。
5. `Simulation` 不能引用 Forms 是编译器保证的——这条是好事，但缺注释说明"这是故意的物理约束"，容易被后来者当配置缺失"修好"。
6. `VirtualClock` 的溢出与负步长保护齐备（实测），但 `SetNow` 可直接回退时间，`Reporter`/记录器里按时间排序的逻辑若出现会出现乱序；建议 `SetNow` 只在测试用（加 `internal` 或 `#if DEBUG`）。
7. `AlarmCenter` 用 `List` 存记录且 `Records` 直接暴露（只读接口），`Clear()` 后 `_recordedAlarmCount` 靠"count 回退"检测；如果未来 `Clear` 后立刻又记录到同一数量，基准不会复位（潜在，当前 147 绿）。
8. `StationRegistry` 零消费者（已在台账），但 `StationId` 的整数值与遗留 `01Pick..15ADBInit` 的文件序号无编译期绑定（`11CamBeltBuf.cs` vs `CamBuf` 这种命名漂移已经发生过一次）。

---

## 我实际做过的实测

### 变异（每次改一行 → `dotnet build tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj -t:Rebuild` → `dotnet test ... --no-build` → 还原 → `-t:Rebuild` 复跑）

| # | 变异点 | 结果 | 判定 |
|---|---|---|---|
| M1 | `SafetyEvaluator` 门逻辑换成遗留四门 `!(前&&后&&左&&右)` | **3 红**（`DoorOpen_WhileRunning...`、`EmergencyStop_WhileRunning_TurnsOffOutputsInSameTick`、`PauseResume_ContinuesFromCurrentStep`） | 真锁 |
| M2 | `TickRecorder.Capture` 删掉 inputs 读取 | **1 红**（`Recorder_FromScheduler_RecordsEveryTickAndReplaysCleanly`） | 真锁 |
| M3 | `ScenarioRunner.Step()` 报警基准复位改为 `= Alarms.Records.Count` | **147 全绿** | 缺口 |
| M4 | `OUTPUT` 的 `LCD测试1_2光源开启` Description 改成 `LCD测试1_1...`（名实错配） | **147 全绿** | 缺口 |
| M5 | `ReplayPlayer.SameBools` 只比长度 | **147 全绿** | 缺口（I5） |
| M6 | `ScenarioRunner.Home()` 先在 EStopped 置 `EmergencyReleased=true` 并转 Idle；`Start()` 非 Ready 时强转 Ready | **147 全绿** | 缺口（C2 同族） |
| M7 | `SafetyEvaluator` 门开暂停放宽到 `Running \|\| Homing` | **147 全绿** | 缺口（C1 同族，**方向正相反**：真实缺陷是 Homing 不暂停，测试却允许改成暂停——说明这条边界两侧都没被钉） |

**还原后测试数：147 通过 / 0 失败。**（每次变异后均执行 `-t:Rebuild` 再 `--no-build`，已按台账教训避开 `Copy-Item` 时间戳陷阱。）

### 探针（`.review-probe`，评审后已删）
- Probe1：106 拍标准流程 → 报警只落新增那一拍、`distinctSteps=0`（`DummyStation` 因触发输入未设停在 step 0）。
- Probe2：文件名序 `01Pick…15ADBInit` 与 `StationRegistry` 14 项顺序一致；`DummyStation` 未 Homing 前 `IsHomeDone=False`；**零工站一拍后 `Machine.Current=Ready`**（C2 证据）。
- Probe3：Core 元数据类型枚举顺序 == `StationRegistry` 顺序（Windows x64 net48 上两者一致）。
- Probe4：`AlarmCatalog.ForInput` 与 `LegacyAlarmCodes.Io` **180/180 相同**；**右门打开 → `EmergencyActive=False DoorOpen=False ShouldPause=False State=Running`**（C1 证据）。
- Probe5：`StationId` 14 个成员**均无 `[Description]`**；`DummyStation.DisplayName = "Pick"`。

### 命令与输出摘要
- `dotnet test tests\PCMotion.Core.Tests\PCMotion.Core.Tests.csproj --no-build` → `通过: 147, 失败: 0`（约 80 ms）。
- `dotnet build ... -t:Rebuild` → 0 error；`dotnet test ... -t:Rebuild` → **MSB1008**（`-t` 不是 `dotnet test` 的参数），故一律拆成 build 再 test。
- 给 `Simulation` 加 Forms 使用 → `CS0234: 命名空间"System.Windows.Forms"中不存在类型或命名空间名`（架构边界物理成立）。

---

## 我验证过、确认没问题的项

1. **架构方向**：`Core` 只引用 `System/System.Core`；`Simulation` 无法引用 UI（编译期阻断）；`Core→Simulation` 的反向依赖没有在代码里出现（只是缺测试）。
2. **确定性**：工站与记录器不读墙钟；`Stopwatch` 只用于性能观测且不进记录；字典从不枚举；无 `Random`/线程/哈希顺序依赖。两次运行逐拍记录一致实测通过。
3. **仿真时钟取代真实等待**：整机全链路微秒级完成；`VirtualClock` 的溢出/负步长/独立性测试齐全（`ClockTests` 11 例全绿）。
4. **B10 报警码**：IO 类 180 点取值与遗留算术逐点一致；`急停` → `1006 急停感应失败` 文本正确。
5. **B5 安全门不报警**：`SafetyEvaluator` 与 `AlarmCenter` 无依赖，门开只写 Warn 日志，实测报警数 0。
6. **B1 暂停继续**：`PauseResume_ContinuesFromCurrentStep` 钉住了"熄灯 + 步号不倒退"，我变异门逻辑后它会红。
7. **B4 回原判据**：慢站测试钉住"全部完成才 Ready"，非空集路径正确。
8. **`StepStationBase._current` 暂存**：5 个入口全在同步调用链内，`StationContext` 无状态，`FaultAll` 会刷新，拿错上下文的风险不存在。
9. **`TickScheduler` 12 步顺序**：安全评估在工站推进之前、`BeginSnapshot` 在所有写之前、`Commit` 在末、卡步统计在 `Commit` 后读工站内部状态——没有"用旧状态判断"的窗口。
10. **急停链**：先清 `EmergencyReleased` 再 `ForceEmergencyStop`（`65e6c4d`+`b582997`），预置标志绕过急停的路径已被 `MachinePhaseMachineTests` 两条用例封死。
11. **台账"已知取舍"复核**：`WiringMap.Links` 每次分配（无性能影响，认可）、`StationRegistry` 零消费者（有 `Stations_FollowRegistryOrder` 钉用法，认可）、`SafeOutputs` 4 项（R10 已在 spec 里，认可为现场确认项）。
