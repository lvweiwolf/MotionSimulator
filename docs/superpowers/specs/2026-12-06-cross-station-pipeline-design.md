# 跨工站流水与工件追踪设计

- **状态**：待评审
- **日期**：2026-12-06
- **前置文档**：`docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md`（下称「基线 spec」）
- **范围**：机制层（`MotionSimulator.Core`），不含各工站工艺逻辑

---

## 1. 背景

基线 spec 确立了单线程确定性 tick 调度、工站契约、报警中心与硬件抽象。但它把**工件**留在了工站内部：

> 遗留每站自造的 per-lane 字段（`ProCode` / `Astatus` / `TestResult` / `CurrentTestNum` ...）
> 迁到各工站自己的子类里，不塞进 `LaneState`
> —— 基线 spec §4.3

这条决定在「每个工站独立工作」时成立，在**跨工站**场景下不成立。本设计补齐工件模型与站间交接语义。

---

## 2. 问题：遗留的 per-lane 码拷贝协议

### 2.1 事实

遗留工程的工件身份由每个工站各持一份 `string[]`，按流道索引，靠**数组拷贝**沿产线传递：

| 站点 | 移交语句 | 代码位置 |
|---|---|---|
| 进料皮带 | `Action[i].Coding(smname.Code1 + i, 3000, true, 3, out CodeResult[i], out Code[i], i)` | `03InBelt.cs:254`（全机唯一扫码点） |
| 扫码皮带 | `Code[i] = InBelt.Code[i];` | `04CodeBelt.cs:138` |
| LCD 测试1 | `Code[i] = CodeBelt.Code[i];` | `05LCDBelt1.cs:211` |
| LCD 测试2 | `Code[i] = LCDBelt1.Code[i];` | `06LCDBelt2.cs:213` |
| 黑卡测试 | `Action[i].InCode = LCDBelt2.Code[i];` | `07BlackBelt.cs:131` |
| 黑卡缓存 | `Action[i].InCode = BlackBelt.Code[i];` | `08BlackBeltBuf.cs:144` |
| Cam 测试 | `Action[i].InCode = BlackBeltBuf.Code[i];` | `10CamBelt.cs:131` |
| 出料皮带 → 取料 | `PickProCode = OutBelt.Code[PickBeltNum];` + `OutBelt.Code[PickBeltNum] = null;` | `01Pick.cs:251-252` |

### 2.2 交接条件

`07BlackBelt.cs:127-132`：

```csharp
if ((LCDBelt2.Astatus[i] == LCDBelt2.Status.Done || LCDBelt2.Astatus[i] == LCDBelt2.Status.NG)
    && LCDBelt2.Action[i].RunStep == 100
    && (Astatus[i] == Status.Wait || Action[i].BeltLeaved))
{
    // 交接快照：先锁定 LCDBelt2 上这颗产品的码，再放行上游
    // （上游出料完成后会马上用下一颗覆盖 LCDBelt2.Code[i]）
    Action[i].InCode = LCDBelt2.Code[i];
    Action[i].InProCode = LCDBelt2.ProCode[i];
}
```

交接的三条约束：

1. **上游必须 `Done` 或 `NG`** —— 即检测结论已经产出；
2. **交接是「快照拷贝」** —— 下游拷走字符串，工件本身没有身份；
3. **上游随后被下一颗覆盖** —— 槽位对应的是位置，不是工件。

### 2.3 后果

**数组槽位 = 位置，不是工件。** 工件一旦不等结论先流走，槽位立刻被下一个工件占用，迟到的结果就没有归属。

因此遗留系统里「检测慢」必然等于「工件等」，CT 被串行化：

```
站A检测(3s) ──────────► 站B检测(3s) ──────────► 站C检测(3s)    总 CT ≈ 9s
站A检测 ─┐
        └► 站B检测 ─┐            （目标：重叠，总 CT ≈ 3s + 站间传送）
                     └► 站C检测
```

### 2.4 这不是工艺问题

判断依据：**15 个工站会各自实现一遍工件追踪**。基线 spec 的 R12 已经记录过同型教训——
轴定位重试「留给工站」，结果是「14 个工站各写一遍重试会产生 14 套 bug」。
工件追踪的重复度更高（每站都要存、拷、清），错误模式更隐蔽（丢码、串码、重码都不报错）。
因此归入机制层。

---

## 3. 目标与非目标

### 3.1 目标

- **G1** 工件是显式对象，跨站共享同一引用，检测结果后写可被下游读到。
- **G2** 工件位置有唯一事实源，可查询「工件 X 现在在哪」。
- **G3** 站间交接与「检测是否完成」解耦——上游可在结论产出前放行。
- **G4** 同一流道可同时存在多个在检工件，完成顺序与发起顺序一致。
- **G5** 保持确定性：不引入线程、`Random`、墙钟；枚举顺序不影响行为。
- **G6** 回放记录能定位到「那一拍，哪条流道上是哪个工件」。

### 3.2 非目标

- 不建模皮带传送时间与料在皮带上的连续位置（由工站用传感器与 `StepElapsed` 表达）。
- 不做工件分叉路由（属工艺，各站上游关系不同）。
- 不做 MES 上报、工件合并/拆分、批次管理。
- 不改 `IStation` 接口形状，不引入 `async/await`。

---

## 4. 核心模型

| 关注点 | 承载者 | 位置 |
|---|---|---|
| 工件身份与检测数据 | `Workpiece` | `Core/Workpieces/Workpiece.cs` |
| 工件在哪（唯一事实源） | `WorkpieceTracker` | `Core/Workpieces/WorkpieceTracker.cs` |
| 工站如何访问与移交 | `StationContext` 扩展方法 | `Core/Stations/StationContext.cs` |
| 在检作业与工件的绑定 | `StepStationBase` 原语 | `Core/Stations/StepStationBase.cs` |

**关键决定：`Workpiece` 是共享引用。** 站间移交只移动引用，不复制内容。
站 A 持有的 `wp` 与站 B 持有的 `wp` 是同一实例，因此迟到的检测结果写进 `wp` 后，所有持有者立即可见。
这是「上游先放行、结论后补」能够成立的前提。

---

## 5. 详细设计

### 5.1 `Workpiece`

```csharp
public enum WorkpieceState
{
    Pending,    // 未出结论
    Pass,       // 全部检测项通过
    Ng,         // 至少一项未通过
    Scrapped    // 已剔除或报废
}

public readonly struct TestRecord
{
    public readonly string Station;   // 工站显示名，用于追溯
    public readonly string Item;      // 检测项名（如 "LCD测试"）
    public readonly bool Pass;
    public readonly string Detail;    // 结果串或失败原因
    public readonly long AtTick;      // 工站自己的 tick 序号
}

public sealed class Workpiece
{
    public string Id { get; }                    // 唯一标识，创建时给定，不可变
    public string Code { get; private set; }     // 条码，扫码后填入
    public string ProCode { get; private set; }  // 产品码
    public WorkpieceState State { get; }         // 累积判定
    public string NgReason { get; }              // 首次判 Ng 的原因，便于现场定位
    public long CreatedTick { get; }
    public IReadOnlyList<TestRecord> Tests { get; }

    public void SetCode(string code);
    public void SetProCode(string proCode);
    public void RecordTest(string station, string item, bool pass, string detail, long atTick);
    public void Judge(bool pass, string reason);  // 见 5.1.1
    public void Scrap(string reason);
}
```

#### 5.1.1 判定语义

- `Judge(true, ...)`：若当前状态为 `Pending` 则转为 `Pass`；已是 `Ng` 或 `Scrapped` 时**不变**。
- `Judge(false, reason)`：只要当前不是 `Scrapped`，一律转为 `Ng`，并记录 `NgReason`（**只记首次**）。
- `Scrap(reason)`：转为 `Scrapped`，无论此前状态。
- **判定不可逆**：`Ng` 不会因为后续 `Judge(true)` 回到 `Pass`。现场语义是「一项不过即整件不过」。

`RecordTest` 只追加记录，不改变 `State`。判定与记录分离，使测试可以分别断言。

#### 5.1.2 为什么用 `TestRecord` 而不是任意字典

`RecordTest` 的参数是固定五项而非 `Dictionary<string, object>`：

- 确定性：字典枚举顺序不影响行为，但记录本身要能逐字回放比对；
- 可断言：测试能直接断言「第 3 条记录的 Item 是 'LCD测试'」；
- 可追溯：对应遗留 `TestResultCenter.Report(...)` 与 `ProductTestLog.Qualify(...)` 的信息粒度。

### 5.2 `WorkpieceTracker`

```csharp
public sealed class WorkpieceTracker
{
    readonly Dictionary<(StationId, int), Workpiece> _slots;      // 位置 → 工件
    readonly Dictionary<Workpiece, (StationId, int)> _placement;  // 工件 → 位置（引用相等）
    readonly Dictionary<string, Workpiece> _byId;
    readonly Dictionary<StationId, int> _laneCounts;    // 已注册工站；为空时不校验站与流道

    public WorkpieceTracker();                                              // 不校验，供独立单元测试使用
    public WorkpieceTracker((StationId id, int laneCount)[] stations);      // 构造即注册
    public void RegisterStation(StationId id, int laneCount);

    public Workpiece Create(string id, long createdTick);   // createdTick 是建料时刻，供 RecordTest 打时间戳
    public bool TryGet(StationId station, int lane, out Workpiece wp);
    public bool TryPlace(StationId station, int lane, Workpiece wp);
    public bool TryRemove(StationId station, int lane, out Workpiece wp);
    public bool TryLocate(string id, out StationId station, out int lane);
    public Workpiece Find(string id);          // 未找到返回 null
    public IReadOnlyList<Workpiece> Active { get; }
    public void Clear();
}
```

#### 5.2.1 位置表是唯一事实源

- `TryPlace` 在槽位已占用时返回 `false`，**不覆盖**。覆盖会静默丢件（遗留 `01Pick.cs:252` 靠手工 `= null` 避免，漏写就是丢码）。
- `TryPlace` 在该工件已占别处槽位时返回 `false`，**不重复放置**。`_placement` 反向索引让判断是 O(1)，
  且 `Active`、`TryLocate`、`TryGet` 三者因此不可能互相矛盾。
- `TryPlace` / `TryGet` / `TryTransfer` 在「已注册工站集合非空」时校验两件事：
  站在册、`lane` 落在 `[0, laneCount)`。不满足抛 `ArgumentException` / `ArgumentOutOfRangeException`。
  拼错站名不会编译报错（枚举值合法），工件会掉进没有任何工站读取的孤儿槽位，
  只能靠卡步超时事后发现——这类静默失败值得在放置点就拒绝。
- `TryPlace` 对不是本 tracker 创建的实例（`_byId` 无此引用）抛 `ArgumentException`：
  外部实例意味着绕过 `Create`，静默 `false` 会让 15 站迁移时的漏改表现为「CT 不降」，难以定位。
- `TryRemove` 清空槽位，工件仍留在 `_byId`，供事后追溯。
- `Active` 按 `(StationId, lane)` 升序输出，**不依赖 `Dictionary` 的枚举顺序**（硬约束：枚举顺序不得影响行为）。
- `Clear()` 清空位置表与 `_byId`，用于回原。调用方负责在清空前处理未完成工件。

#### 5.2.2 ID 唯一性

`Create` 遇到空 ID 或重号抛 `ArgumentException`。理由是重号会让 `TryLocate` 静默返回错误结果，
而工件在整个生命周期内 ID 必须唯一（条码天然满足；无条码时用产线序号）。

`_byId` 只增不减。工件下线后仍可追溯，`TryLocate` 返回 `false`（不在位置表中）。

### 5.3 `StationContext` 扩展

```csharp
public Workpiece Workpiece(int lane);                            // 本站流道上的工件，空槽返回 null
public bool TryPlace(int lane, Workpiece wp);                    // 放工件到本站流道
public bool TryTransfer(int lane, StationId to, int toLane);     // 本站流道 → 下游站流道
public bool TryLeave(int lane, out Workpiece wp);                // 工件离开（出料/剔除）
public Workpiece CreateWorkpiece(string id);                     // 上料站创建
```

#### 5.3.1 构造函数兼容

`StationContext` 是一个 10 参数 `sealed class`，已有 11 个测试文件与 `ScenarioRunner` 直接构造。
新增参数必须是**尾部可选**：

```csharp
public StationContext(StationId id, long tickCount, TimeSpan now, int tickMs,
    IIoBus io, IMotionSystem motion, IVisionSystem vision, IDeviceChannel device,
    AlarmCenter alarms, ILogSink log, WorkpieceTracker workpieces = null)
```

`workpieces == null` 时，五个工件 API 抛 `InvalidOperationException`（消息说明「未接入工件追踪器」）。
不返回 `null` 或静默失败——那会把「忘了接线」变成运行期静默丢件。

#### 5.3.2 `TryTransfer` 的语义

```
前置：本站流道 lane 上有工件，目标站 to 不是本站
动作：从 (Id, lane) 移除，放入 (to, toLane)
返回：成功 true；本站流道为空 或 目标槽位已占用 → false
```

- **只移动引用，不修改工件内容**（`State`、`Tests`、`Code` 原样带过去）。
- 目标站不在已注册集合 → 抛 `ArgumentException`。
- `to == Id` → 抛 `ArgumentException`。
- `toLane` 越界 → 抛 `ArgumentOutOfRangeException`。两侧流道数都由 `WorkpieceTracker`
  注册时记下的 `laneCount` 提供，`StationContext` 手上没有本站的流道数，
  也不该为了这一个校验多接一个构造参数。

#### 5.3.3 `TryTransfer` 是「放行」不是「到达」

`TryTransfer` 立即生效，不建模传送时间。物理传送由工站表达：

- 上游判断「可以走了」→ `TryTransfer`；
- 下游判断「料真的到了」→ 读 `INPUT.*入料感应` 或 `StepElapsed`。

这条分工保持基线 spec 的定位：Core 不建模物理过程。

#### 5.3.4 流量控制

`TryTransfer` 返回 `false`（下游占用）时，上游**停在当前步骤等下一拍**，不重试、不报警。
这就是天然的背压：下游不接，上游不放。

### 5.4 在检作业队列

同一流道可同时有多个工件在检（发起到完成跨越多拍）。工站需要记住「这个 job 属于哪个工件」。

#### 5.4.1 基类原语

```csharp
// StepStationBase
protected void TrackJob(int lane, Workpiece workpiece, Func<bool> isCompleted,
                        Action<StationContext, Workpiece> onCompleted);
protected int DrainCompletedJobs(StationContext ctx, int lane);   // 返回本次完成的数量
```

- `TrackJob` 在发起作业时登记一行：所属工件、完成判据（闭包捕获 job）、完成回调。
- `DrainCompletedJobs` **按登记顺序**从头取出已完成的，逐个调用回调，返回完成数。
  **遇到第一个未完成的就停止**——保证完成顺序与发起顺序一致（G4）。
- `workpiece` 是显式参数而不是全靠闭包捕获：作业归属因此可查（`HomeReset` 时可统计丢了几件在检），
  回调也直接拿到工件，省掉一层闭包。
- **闭包不得捕获 `ctx`**：`StationContext` 每 tick 新建，`IsCompleted` 有可能在几十拍之后才被求值，
  捕获发起时的 `ctx` 会读到过期的时间与 IO 镜像。判据只应读 `job` 这类长寿命对象；
  需要时间或 IO 的操作一律放进 `onCompleted(ctx, wp)`，那里拿到的是**当前** tick 的 `ctx`。
- `HomeReset` 在 `OnHomeReset` **之后**清空全部登记：钩子能看到仍在队列里的在检作业（spec §5.4.1），
  清空是回原本身要做的清理，不应抢在钩子之前。`OnFault` **不清空**（作业可能仍在硬件上执行，复位后还要取结果）。

#### 5.4.2 为什么放在基类

基线 spec 的 R12 记录了同型教训：把通用机制「留给工站」，结果是每个工站写一遍、bug 各不相同。
在检队列的三种错误模式（丢件、串件、乱序）都不会当场报错，只在追溯时暴露，因此必须一份实现。

#### 5.4.3 使用形态

工位同一时刻只放一颗料，但**算法在后台跑，料不用等**。
因此「发起检测」与「移交工件」拆成两步，中间不等待：

```csharp
case (int)Steps.StartTest:
{
    var wp = ctx.Workpiece(i);
    if (wp == null) break;                       // 工位空着，什么也不做

    var job = ctx.StartVision("LCD测试", "R01"); // 相机已触发，算法在后台
    TrackJob(i, wp, () => job.IsCompleted, (c, w) =>
    {
        w.RecordTest(DisplayName, "LCD测试", job.Success, job.Result, c.TickCount);
        w.Judge(job.Success, job.TryGetFailure(out var why) ? why : null);
    });
    Goto(i, (int)Steps.TryRelease);              // 不等算法，直接进入放行步
    break;
}

case (int)Steps.TryRelease:
{
    DrainCompletedJobs(ctx, i);                  // 结果随时回来，每拍顺手收拾
    var wp = ctx.Workpiece(i);
    if (wp != null && !ctx.TryTransfer(i, StationId.LcdBelt2, i))
        break;                                   // 下游占用：料留工位，下一拍再试
    Goto(i, (int)Steps.StartTest);               // 工位腾空（或本就没有料）
    break;
}
```

要点：

- **发起即进入放行步**，`StartVision` 与 `TryTransfer` 之间没有等待。这是 CT 收益的来源。
- **下游堵塞时料不出站**，检测结果照常收拾，工件状态在下一站到达前就补全。
- **不会被重复发起**：`StartTest` 只在「工位有料」时进入一次，发起后立刻 `Goto` 离开；
  堵塞期间停在 `TryRelease`，那里不发起任何作业。
- 响应慢的算法会让 `TryRelease` 里的 `DrainCompletedJobs` 连续几拍取不到结果，
  但**不阻塞放行**——料已经走了。

### 5.5 录制与回放

`TickRecord` 增加一个字段：

```csharp
public string[] Workpieces { get; }   // 按「工站添加顺序 × 流道」展平，空槽为 ""
```

- `TickRecorder.Capture(...)` 从 `WorkpieceTracker` 取快照，展平规则与 `Steps` 完全一致。
- JSON 增加 `"wp":["","WP-0001",...]`，写在 `"steps"` 之后、`"inputs"` 之前（字段顺序固定，便于 diff）。
- `FromJsonLines` **容错缺字段**：旧录制文件没有 `"wp"` 时按 `steps.Length` 个空串解析
  （与当前录制器对空槽的表示一致），保证历史文件与新录制可互相回放。
- `ReplayPlayer.Matches` 比较 `Workpieces`（与 `Steps` 同级）。工件不同 = 轨迹不同。

记录工件 ID 而非完整工件内容：完整内容（`Tests` 列表）体积大且随拍变化少，
需要细节时用 ID 反查 `WorkpieceTracker` 或工件档案。

### 5.6 接口变更清单

对既有类型只做**尾部可选参数**与**只读属性**的加法，不改任何现有签名语义。

| 类型 | 变更 | 兼容性 |
|---|---|---|
| `StationContext` | 构造函数尾部加 `WorkpieceTracker workpieces = null`；新增 5 个工件方法 | 现有 11 个测试文件与 `ScenarioRunner` 的调用不变 |
| `TickScheduler` | 构造函数尾部加 `WorkpieceTracker workpieces = null`；新增只读属性 `Workpieces` | 同上 |
| `TickRecord` | 构造函数尾部加 `string[] workpieces = null`；新增只读属性 `Workpieces` | 旧调用不传即空数组 |
| `TickRecorder.Capture`（两个重载） | 各加尾部可选 `string[] workpieces = null` | 同上 |
| `TickRecorder.Capture(TickScheduler, IIoBus, AlarmCenter, int)` | 不变，内部改从 `scheduler.Workpieces` 取快照 | 调用方无需改动 |
| `ReplayPlayer.Matches` | 比较新增的 `Workpieces` 字段 | 两边都为空数组时行为与现在完全一致 |
| `ScenarioRunner` | 新增只读属性 `Workpieces` | 纯加法 |

`TickScheduler` 持有 tracker 的原因：它在 `Tick()` 里构造 `StationContext`，
是唯一知道「这一拍该把哪个 tracker 递给哪个工站」的地方。构造时它还会对每个工站调用
`tracker.RegisterStation(station.Id, station.LaneCount)`，把「哪些站、各几道」记进位置表，
后续的站名与流道校验才有依据。
把 tracker 挂到调度器上之后，`TickRecorder` 不必再新增构造参数，
录制器与调度器本来就已经耦合（`Capture` 内部直接调用 `scheduler.Tick()`）。

---

## 6. 与现有机制的交互

### 6.1 回原（`HomeReset`）

- 各工站 `StepStationBase.HomeReset` 清空本站在检队列。
- 各工站 `StepStationBase.HomeReset` 清空本站在检队列；回原周期内工站仍被 tick，
  回原结束时再逐站 `DiscardPendingJobs()` 清掉 Homing 期间登记的作业（回原后旧回调不得再触发）。
- 位置表在 `ScenarioRunner.Home()` 里清两次：回原 tick 开始前清一次（`HomeReset` 钩子里放料的上件意图
  先落表再被清，保证回原后表为空），全部工站回原结束后再清一次（清掉 Homing 期间写入的脏数据）。
- **注意**：Core 里没有运行期回原流程——`HomeReset` 只由 `ScenarioRunner.Home()` 驱动，
  调度器本身不发起回原（`AGENTS.md` §8 已把「运行期回原」列为缺口）。
  将来 Core 侧接上运行期回原时，位置表清理必须落在同一个入口，不要在各工站里分别写。
- **依据**：回原是「全部工站回原点」，物理上机器内不应再有料；残留工件说明来料异常，
  应在回原前置条件里检查，而不是让位置表带着脏数据进入下一轮。

### 6.2 报警（`OnFault`）

- **位置表保留**：工件物理上还在机器里，操作员复位后要能查「哪条流道上是哪颗料」。
- **在检队列保留**：视觉/设备作业可能仍在硬件上执行，放弃结果会丢检测数据。
- 报警记录里已含 `InputSnapshot` 与 `AxisPositions`；工件信息可通过 `TryLocate` 补充。

### 6.3 暂停（`Paused`）

位置表与在检队列都不动。暂停期间工站不 tick，作业不推进（`Poll` 也不调用），
与基线 spec「暂停后从当前步继续」一致。

### 6.4 确定性

| 约束 | 落实方式 |
|---|---|
| 不用 `Random` | 工件 ID 由工站给定，框架不生成 |
| 不读墙钟 | 只记录 `TickCount`，不记录 `DateTime` |
| `Dictionary` 只做查找 | `Active` 按 `(StationId, lane)` 排序输出；`_byId` 仅按 ID 查 |
| 无并发 | 单线程 tick 内访问，不加锁 |
| 引用共享不引入不确定性 | 同一 tick 内工站按固定顺序执行，谁先写谁先生效，顺序可见 |

**注**：第 5 条是本节最微妙的一点。两个工站若在同一 tick 内先后对同一工件 `RecordTest`，
记录顺序由工站执行顺序决定——而执行顺序是构造时传入的数组顺序，是确定的、可见的。
这与基线 spec「执行顺序即数组顺序」的约定一致。

---

## 7. 行为契约

| # | 契约 | 验证方式 |
|---|---|---|
| B11 | 站间移交移动的是同一引用：上游 `TryTransfer` 后，下游读到的 `wp` 与上游持有的是同一实例 | 断言 `ReferenceEquals` |
| B12 | 迟到结果可见：`TryTransfer` 后向 `wp` 写 `RecordTest`/`Judge`，下游读到更新后的 `State` | 跨站场景测试 |
| B13 | 位置表唯一事实源：任一时刻每个 `(站, 流道)` 至多一个工件；同一工件至多占一个槽位 | 遍历 `Active` 断言无重复 |
| B14 | 下游占用时 `TryTransfer` 返回 `false`，上游槽位不变、目标槽位不变 | 双站填充场景 |
| B15 | 同一流道多工件在检：完成回调按发起顺序触发 | 三个 job 乱序完成（后发先至）时断言顺序 |
| B16 | 回原清空位置表与在检队列 | `HomeReset` 后断言 `Active` 为空；回原周期内上件、回原结束清队列 |
| B17 | 报警不清位置表 | 触发报警后断言 `Active` 不变 |
| B18 | 工件 ID 全生命周期唯一，重号抛 `ArgumentException` | 重复 `Create` |
| B19 | 录制含工件 ID，旧录制缺字段按 `steps.Length` 个空串解析 | 手写无 `"wp"` 的 JSON 行解析 |
| B20 | `Core` 不因本设计新增对 `System.Windows.Forms` / `System.Drawing` 的引用 | `ArchitectureTests` 重跑 |

B11–B20 与基线 spec 的 B1–B10 并列，不替代后者。

---

## 8. 验收标准

### 8.1 测试

新建 `tests/MotionSimulator.Core.Tests/WorkpieceTests.cs`，覆盖：

**位置表**（10 例）
- `Create` 后 `Find` 能取到，`Active` 含它
- `TryPlace` 成功 / 槽位占用返回 `false` 且不覆盖
- 同一工件重复 `TryPlace` 返回 `false`（`_placement` 去重，B13）
- 已注册站集合非空时，未注册站 `TryPlace` 抛 `ArgumentException`
- 已注册站集合非空时，`lane` 越界抛 `ArgumentOutOfRangeException`
- `TryGet` 空槽返回 `false`
- `TryRemove` 后 `TryLocate` 返回 `false`，`Find` 仍能取到
- `Create` 重号抛 `ArgumentException`；空 ID 抛 `ArgumentException`
- `Active` 按 `(StationId, lane)` 升序
- `Clear` 清空位置表与 ID 索引

**工件判定**（6 例）
- `Judge(true)` 从 `Pending` → `Pass`
- `Judge(false)` 从任意非 `Scrapped` → `Ng`，`NgReason` 只记首次
- `Judge(true)` 在 `Ng` 之后不回到 `Pass`
- `Scrap` 从任意状态 → `Scrapped`
- `RecordTest` 追加记录且不改变 `State`
- `SetCode` / `SetProCode` 可读回

**站间移交与上下文方法**（9 例）
- `TryTransfer` 成功后上游空、下游有，且 `ReferenceEquals`（B11）
- 下游占用返回 `false`，两侧都不变（B14）
- 目标站为自身抛 `ArgumentException`
- 空槽 `TryTransfer` 返回 `false`
- `CreateWorkpiece` 记录当前 `TickCount`
- `TryPlace` 后 `Workpiece(lane)` 读回同一实例
- `TryLeave` 移出槽位、工件仍可 `Find`
- `Workpiece` 空槽返回 `null`
- 未接 tracker 时五个方法抛 `InvalidOperationException`

**在检作业队列**（6 例）
- 未完成时 `Drain` 返回 0
- 完成后回调拿到同一工件实例
- 三个 job 乱序完成，回调按发起顺序（B15）
- `Drain` 按流道隔离
- `HomeReset` 清空队列且旧回调不再触发
- `OnFault` 保留队列

**录制**（5 例）
- 录制含 `"wp"` 字段且展平顺序与 `Steps` 一致
- `"wp"` 位于 `"steps"` 与 `"inputs"` 之间
- 无 `"wp"` 的旧 JSON 解析为全空数组（B19）
- 工件不同 → 不匹配
- 两数组长度不同 → 不匹配且不抛异常

**调度器接线**（3 例）
- 构造时为每个工站注册 `(Id, LaneCount)`
- `Workpieces` 属性返回传入的同一实例
- 不传 tracker 时 `Workpieces` 为 `null`

**端到端**（4 例）
- 上游不等结果放行，下游读到迟到结论（B12）
- 下游长期占用，上游始终不移交
- 中途报警后 `Active` 内容不变（B17）
- `ScenarioRunner.Home()` 后 `Active` 为空（B16）

**合计 63 例**，测试总数从 165 增至 **228**。

### 8.2 变异验证

每个用例按仓库既有约定做变异验证（改坏实现后测试必须变红）：

| 变异 | 应变红 |
|---|---|
| `TryTransfer` 复制工件而非移动引用 | B11 用例 |
| `TryPlace` 覆盖已占用槽位 | 槽位占用用例 |
| `TryPlace` 不查 `_placement` 就放行 | 工件重复放置用例 |
| `TryPlace` 不校验已注册站 | 未注册站用例 |
| `TryPlace` 不校验 `lane` 上界 | 流道越界用例 |
| `DrainCompletedJobs` 跳过未完成的继续 drain | 乱序完成用例 |
| `Judge(true)` 允许 `Ng` 回退 | 判定不可逆用例 |
| `HomeReset` 不清在检队列 | B16 用例 |
| `Active` 直接返回 `Dictionary.Keys` | 升序用例（多跑几次） |

### 8.3 文档同步

- `AGENTS.md` §4 目录结构增加 `Workpieces/`；测试数 165 → 228。
- 基线 spec §4.3 的「不塞进 `LaneState`」决定需要补注：**工件本身由 `WorkpieceTracker` 承载，
  `LaneState` 仍不含工件字段**，两者不冲突。

---

## 9. 风险与未决问题

| # | 问题 | 影响 | 处理 |
|---|---|---|---|
| P1 | 站间拓扑仍写在各工站代码里（`TryTransfer` 时硬编码目标站） | 改动接线要改多站代码 | 与遗留同等可见度，但可断言。是否引入拓扑配置单独立项，本设计不做 |
| P2 | `TryTransfer` 不建模传送时间 | 仿真的「料在皮带上的位置」不精确 | 由工站用传感器表达；仿真层若要精确建模，需另建「皮带段」模型 |
| P3 | 同一工件被两站同时持有（理论上可能） | 两个站都写 `RecordTest`，顺序决定结果 | B13 断言「至多占一个槽位」；`TryTransfer` 移动引用天然保证 |
| P4 | `TickRecord` 增字段改变录制格式 | 历史录制文件 diff 会显示新字段 | `FromJsonLines` 容错缺字段；格式变更是**追加**不是替换 |
| P5 | 15 个工站迁移时可能忘记 `TryTransfer` | 工件永远停在上游，CT 不降反升 | 卡步检测（`StuckThresholdTicks`）能发现；工站迁移时逐站验收 |
| P6 | 无条码产线的 ID 生成 | 需要产线序号策略 | 由工站实现：单线程 tick 下用一个 `long` 计数器即可，不需要 `Interlocked` |

---

## 10. YAGNI

| 不做 | 理由 |
|---|---|
| 皮带传送时间建模 | Core 不建模物理过程；工站用传感器与 `StepElapsed` 表达 |
| 工件分叉路由（一站到多站） | 属工艺，各站上游关系不同；`TryTransfer` 指定单个目标已够 |
| 工件合并 / 拆分 / 批次 | 当前 15 站无此需求 |
| MES / SCADA 上报 | 属 UI 与外部接口层，不在本仓库范围 |
| 工件内容快照进录制 | 体积大、变化少；记 ID 已够定位 |
| 泛型化的跨站管道 / 消息总线 | 15 站是固定拓扑，`TryTransfer` 直连比总线更可读 |

---

## 11. 与后续工作的接口

- **工站迁移**：每站需明确三件事——① 什么条件下创建工件（仅上料站）；② 什么条件下 `TryTransfer`；
  ③ 在检作业的完成回调写什么进 `Workpiece`。这三件事纳入各站的独立评审。
- **仿真**：`ScenarioRunner.Workpieces` 暴露位置表，场景脚本可在末尾断言
  「所有工件状态符合预期、位置表为空」。
- **UI**：工件位置表与 `Active` 列表是现成的数据源，可支撑「当前在机工件」看板。
- **与基线 spec 的关系**：本设计只新增，不修改 B1–B10 任一契约；`IStation`、`MachinePhaseMachine`、
  `AlarmCenter`、`TickScheduler` 的既有行为不变。
