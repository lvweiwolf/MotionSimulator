# 跨工站流水与工件追踪 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** 在 `MotionSimulator.Core` 里补上工件对象与站间交接机制，使上游工站能在检测结论产出前把工件移交给下游，从而让多站检测在时间上重叠而不是串行等待。

**Architecture:** `Workpiece` 是跨站共享的引用对象，检测数据写在它身上；`WorkpieceTracker` 维护「(站, 流道) → 工件」的位置表，是位置的唯一事实源；`StationContext` 增加五个工件方法给工站调用；`StepStationBase` 增加在检作业队列原语，把「发起的作业 ↔ 所属工件」绑住。`TickScheduler` 持有 tracker 并透传给每拍的 `StationContext`。全部改动对既有签名只做尾部可选参数加法。

**Tech Stack:** C# 7.3 / .NET Framework 4.8（net48）/ xUnit 2.9.2

**Spec:** `docs/superpowers/specs/2026-12-06-cross-station-pipeline-design.md`

## Global Constraints

- 目标框架 **net48**，`LangVersion` **7.3**，`Nullable` **disable**，`ImplicitUsings` **disable**。
- `MotionSimulator.Core` 的引用只允许：`mscorlib`、`System`、`System.Core`。不得引用 `System.Windows.Forms`、`System.Drawing`、`Cognex.*`、`yu.Infrastructure`、`MotionSimulator.Simulation`。
- `DateTime` / `Stopwatch` **只允许**出现在 `src/MotionSimulator.Core/Clock/SystemClock.cs`。新代码一律只用 `long tickCount`，不记录墙钟。
- 禁止 `Random`；`Dictionary` 只做查找，枚举顺序**不得**影响行为（`Active` 必须显式排序）。
- 单线程 tick：不引入 `lock`、`Task`、`async/await`、`Thread`。
- `Io/INPUT.cs`、`Io/OUTPUT.cs`、`Motion/AXIS.cs`、`Alarms/LegacyEnums.cs` 由 `tools/extract-io-points.ps1` 生成，**不得手改**。
- 新类型放在哪个文件，一律按本计划「文件结构」表给出的确切路径，不要另建文件（Task 9 会把这条约定写进 `AGENTS.md`）。
- 每个任务先写失败测试、跑红、再实现、跑绿；实现后做一次变异验证（改坏实现，测试必须变红）。
- 构建与测试命令：`dotnet build MotionSimulator.sln`、`dotnet test MotionSimulator.sln --no-build`。
  `dotnet test -t:Rebuild` 不合法（MSB1008），需要重建时先 `dotnet build -t:Rebuild`。
- 基线：**165 个测试全部通过**。本计划结束时 **228** 个（+63）。

## Review Focus

spec 写了机制，但下列五类输入它没有明说行为。每条都在拥有该代码的任务里配了测试。

1. **工件 ID 为空串或 `null`** —— 合理预期：`Create` 当场抛 `ArgumentException`，而不是让一个空 ID 进位置表、之后 `Find("")` 静默命中。（Task 2）
2. **回原时队列里还有未完成的在检作业** —— 合理预期：清空不抛异常、不触发任何回调，旧作业的完成回调永远不会再被调用。（Task 4）
3. **同一工件对同一槽位 `TryPlace` 两次** —— 合理预期：第二次返回 `false`，槽位内容不变（不是"覆盖成自己"然后返回 true）。（Task 2）
4. **相邻两拍录制里 `"wp"` 与 `"steps"` 数组长度不一致** —— 合理预期：`FromJsonLines` 照常解析不抛异常，`ReplayPlayer.Matches` 判为不匹配，而不是索引越界。（Task 6）
5. **`TryTransfer` 的目标流道被同一 tick 的另一个上游先填满** —— 合理预期：先到的成功，后到的返回 `false` 且上游槽位保持原样。（Task 7）

---

## 文件结构

**新建**

| 文件 | 责任 |
|---|---|
| `src/MotionSimulator.Core/Workpieces/Workpiece.cs` | `Workpiece` + `WorkpieceState` + `TestRecord`：工件身份、条码、检测记录、累积判定 |
| `src/MotionSimulator.Core/Workpieces/WorkpieceTracker.cs` | 位置表：谁在哪、放进/移出/移交、站与流道校验 |
| `tests/MotionSimulator.Core.Tests/WorkpieceTests.cs` | 工件判定、位置表、在检队列、调度器接线（`WorkpieceTests` / `WorkpieceTrackerTests` / `StepStationJobQueueTests` / `SchedulerWorkpieceWiringTests` 四类同文件） |
| `tests/MotionSimulator.Core.Tests/StationWorkpieceTests.cs` | `StationContext` 的工件方法、站间移交与「未接 tracker」行为 |
| `tests/MotionSimulator.Core.Tests/PipelineTests.cs` | 跨站流水端到端与双站样本工站（`PipelineUpstream` / `PipelineDownstream` / `HomingJobStation` 等） |
| `tests/MotionSimulator.Core.Tests/SchedulerWorkpieceWiringTests.cs` | 调度器把 tracker 透传给 `StationContext`；实现时从 `WorkpieceTests.cs` 拆出独立文件 |
| `docs/superpowers/plans/2026-12-06-cross-station-pipeline.md` | 本文件 |

**修改**

| 文件 | 改动 |
|---|---|
| `src/MotionSimulator.Core/Stations/StationContext.cs` | 构造函数尾部加 `WorkpieceTracker workpieces = null`；加 5 个工件方法 |
| `src/MotionSimulator.Core/Stations/StepStationBase.cs` | 加 `TrackJob` / `DrainCompletedJobs` 与内部队列；`HomeReset` 清空队列 |
| `src/MotionSimulator.Core/Scheduling/TickScheduler.cs` | 构造函数尾部加 `workpieces = null`；构造时注册各站；暴露 `Workpieces`；构造每拍 ctx 时透传 |
| `src/MotionSimulator.Simulation/TickRecorder.cs` | `TickRecord` 加 `Workpieces`；JSON 加 `"wp"`；`FromJsonLines` 容错缺字段 |
| `src/MotionSimulator.Simulation/ReplayPlayer.cs` | `Matches` 比较 `Workpieces` |
| `src/MotionSimulator.Simulation/ScenarioRunner.cs` | 暴露 `Workpieces` |
| `tests/MotionSimulator.Core.Tests/ReplayTests.cs` | 加 7 例录制用例（wp 字段、转义、旧录制回放、长度不一致） |
| `tests/MotionSimulator.Core.Tests/EndToEndTests.cs` | 加 `Step_AdvancesExactlyOneTick`（一次 `Step()` 只推进一拍） |
| `AGENTS.md` | §4 目录树加 `Workpieces/`；§4.1 文件数；§5.2 测试数改成 228 |
| `docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md` | §4.3 补注工件由 tracker 承载，`LaneState` 仍无工件字段 |

**任务依赖**：Task 1 → 2 → 3 → 4 → 5 → 6 → 7 严格串行（后者都要用前者的类型）；Task 8 只改文档，可与代码任务并行，但排在最后以便写准数字。

---

### Task 1: `Workpiece` 判定与检测记录

**Files:**
- Create: `src/MotionSimulator.Core/Workpieces/Workpiece.cs`
- Create: `tests/MotionSimulator.Core.Tests/WorkpieceTests.cs`

**Interfaces:**
- Consumes: 无
- Produces:
  - `enum WorkpieceState { Pending, Pass, Ng, Scrapped }`
  - `readonly struct TestRecord { string Station; string Item; bool Pass; string Detail; long AtTick; }`（字段均为只读，构造函数为 5 参数全参）
  - `sealed class Workpiece`：构造 `Workpiece(string id, long createdTick)`；属性 `string Id`、`string Code`、`string ProCode`、`WorkpieceState State`、`string NgReason`、`long CreatedTick`、`IReadOnlyList<TestRecord> Tests`；方法 `void SetCode(string code)`、`void SetProCode(string proCode)`、`void RecordTest(string station, string item, bool pass, string detail, long atTick)`、`void Judge(bool pass, string reason)`、`void Scrap(string reason)`

- [x] **Step 1: 写失败测试**

全部放在新文件 `WorkpieceTests.cs`，类名 `WorkpieceTests`，命名空间留空（与现有测试文件一致）。

```csharp
[Fact]
public void Judge_True_MovesPendingToPass()
{
    var wp = new Workpiece("WP-1", 0);
    wp.Judge(true, null);
    Assert.Equal(WorkpieceState.Pass, wp.State);
}

[Fact]
public void Judge_False_RecordsFirstReasonOnly()
{
    var wp = new Workpiece("WP-1", 0);
    wp.Judge(false, "LCD 不亮");
    wp.Judge(false, "第二项也失败");
    Assert.Equal(WorkpieceState.Ng, wp.State);
    Assert.Equal("LCD 不亮", wp.NgReason);
}

[Fact]
public void Judge_False_AfterPass_StillRecordsReason()
{
    var wp = new Workpiece("WP-1", 0);
    wp.Judge(true, null);                        // 第一站通过
    wp.Judge(false, "第二站 LCD 不亮");           // 后站才发现问题
    Assert.Equal(WorkpieceState.Ng, wp.State);
    Assert.Equal("第二站 LCD 不亮", wp.NgReason);  // 早先没写过原因，这里必须写
}

[Fact]
public void Judge_True_DoesNotRevertNgToPass()
{
    var wp = new Workpiece("WP-1", 0);
    wp.Judge(false, "LCD 不亮");
    wp.Judge(true, null);
    Assert.Equal(WorkpieceState.Ng, wp.State);
}

[Fact]
public void Scrap_OverridesAnyState()
{
    var wp = new Workpiece("WP-1", 0);
    wp.Judge(true, null);
    wp.Scrap("外观不良");
    Assert.Equal(WorkpieceState.Scrapped, wp.State);

    // 作废是终态：之后再判通过或失败都不改变状态，也不写入 NgReason
    wp.Judge(false, "作废后又报失败");
    Assert.Equal(WorkpieceState.Scrapped, wp.State);
    Assert.Null(wp.NgReason);
    wp.Judge(true, null);
    Assert.Equal(WorkpieceState.Scrapped, wp.State);

    // 从 Ng 报废同样成立
    var wp2 = new Workpiece("WP-2", 0);
    wp2.Judge(false, "LCD 不亮");
    wp2.Scrap("报废");
    Assert.Equal(WorkpieceState.Scrapped, wp2.State);
}

[Fact]
public void RecordTest_AppendsWithoutChangingState()
{
    var wp = new Workpiece("WP-1", 0);
    wp.RecordTest("LCD测试1", "LCD测试", true, "OK", 42);
    wp.RecordTest("LCD测试1", "亮点", false, "有亮点", 43);
    Assert.Equal(2, wp.Tests.Count);
    Assert.Equal(WorkpieceState.Pending, wp.State);
    Assert.Equal("LCD测试1", wp.Tests[0].Station);
    Assert.Equal("LCD测试", wp.Tests[0].Item);
    Assert.True(wp.Tests[0].Pass);
    Assert.Equal("OK", wp.Tests[0].Detail);
    Assert.Equal(42, wp.Tests[0].AtTick);
    Assert.False(wp.Tests[1].Pass);
    Assert.Equal(43, wp.Tests[1].AtTick);          // 追加顺序
}

[Fact]
public void SetCodeAndProCode_AreReadBack()
{
    var wp = new Workpiece("WP-1", 7);
    wp.SetCode("SN-123");
    wp.SetProCode("PRO-9");
    Assert.Equal("SN-123", wp.Code);
    Assert.Equal("PRO-9", wp.ProCode);
    Assert.Equal(7, wp.CreatedTick);
}
```

- [x] **Step 2: 跑测试确认变红**

Run: `dotnet build MotionSimulator.sln`
Expected: FAIL — `Workpiece`、`WorkpieceState`、`TestRecord` 均不存在（CS0246）。

- [x] **Step 3: 实现 `Workpiece.cs`**

```csharp
namespace MotionSimulator.Core.Workpieces
{
    public enum WorkpieceState { Pending, Pass, Ng, Scrapped }

    public readonly struct TestRecord
    {
        public TestRecord(string station, string item, bool pass, string detail, long atTick)
        { Station = station; Item = item; Pass = pass; Detail = detail; AtTick = atTick; }

        public readonly string Station;
        public readonly string Item;
        public readonly bool Pass;
        public readonly string Detail;
        public readonly long AtTick;
    }

    public sealed class Workpiece
    {
        readonly System.Collections.Generic.List<TestRecord> _tests = new System.Collections.Generic.List<TestRecord>();
        public Workpiece(string id, long createdTick) { ... }
        // 判定规则照 spec §5.1.1：
        //   Judge(true):  Pending → Pass，其余不变
        //   Judge(false): 非 Scrapped 一律 → Ng；NgReason 为空时才写入（只记首次原因，
        //                 「先通过、后站才发现问题」时同样要记上原因）
        //   Scrap:        任意 → Scrapped，此后 Judge 一律无效果
        // RecordTest 只 _tests.Add(...)，不碰 State
    }
}
```

判定用 `switch (State)` 或 if 链均可，但要保证 `Ng` 不会被 `Judge(true)` 改回 `Pass`。

- [x] **Step 4: 跑测试确认全绿**

Run: `dotnet test MotionSimulator.sln --no-build`
Expected: PASS — 172 个（原 165 + 7）。

- [x] **Step 5: 变异验证**

把 `Judge(true)` 的分支临时改成「任意状态都置 `Pass`」，重跑 Task 1 的用例。
Expected: `Judge_True_DoesNotRevertNgToPass` 变红。改回。

- [x] **Step 6: 提交**

```bash
git add src/MotionSimulator.Core/Workpieces/Workpiece.cs tests/MotionSimulator.Core.Tests/WorkpieceTests.cs
git commit -m "feat: 新增 Workpiece 工件对象与累积判定语义"
```

---

### Task 2: `WorkpieceTracker` 位置表

**Files:**
- Create: `src/MotionSimulator.Core/Workpieces/WorkpieceTracker.cs`
- Modify: `tests/MotionSimulator.Core.Tests/WorkpieceTests.cs`（追加 `WorkpieceTrackerTests` 类，同文件）

**Interfaces:**
- Consumes: Task 1 的 `Workpiece`
- Produces:
  - `sealed class WorkpieceTracker`，构造 `WorkpieceTracker()` 与 `WorkpieceTracker((StationId id, int laneCount)[] stations)`
  - `void RegisterStation(StationId id, int laneCount)`
  - `Workpiece Create(string id, long createdTick)`
  - `bool TryGet(StationId station, int lane, out Workpiece wp)`
  - `bool TryPlace(StationId station, int lane, Workpiece wp)`
  - `bool TryRemove(StationId station, int lane, out Workpiece wp)`
  - `bool TryLocate(string id, out StationId station, out int lane)`
  - `Workpiece Find(string id)`
  - `IReadOnlyList<Workpiece> Active { get; }`
  - `void Clear()`

- [x] **Step 1: 写失败测试**

在 `WorkpieceTests.cs` 追加 `public class WorkpieceTrackerTests`：

```csharp
static WorkpieceTracker NewTracker()
{
    return new WorkpieceTracker(new[] { (StationId.LcdBelt1, 2), (StationId.BlackBelt, 2) });
}

[Fact]
public void Create_MakesWorkpieceFindable()
{
    var t = NewTracker();
    var wp = t.Create("WP-1", 0);
    Assert.Same(wp, t.Find("WP-1"));
    Assert.Empty(t.Active);            // 创建不等于上机
}

[Fact]
public void Create_RejectsDuplicateAndBlankId()
{
    var t = NewTracker();
    t.Create("WP-1", 0);
    Assert.Throws<ArgumentException>(() => t.Create("WP-1", 5));
    Assert.Throws<ArgumentException>(() => t.Create(null, 0));
    Assert.Throws<ArgumentException>(() => t.Create("", 0));
}

[Fact]
public void TryPlace_OccupiedSlot_ReturnsFalseAndKeepsFirst()
{
    var t = NewTracker();
    var a = t.Create("A", 0); var b = t.Create("B", 0);
    Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a));
    Assert.False(t.TryPlace(StationId.LcdBelt1, 0, b));
    Assert.True(t.TryGet(StationId.LcdBelt1, 0, out var got));
    Assert.Same(a, got);               // 槽位内容未被覆盖
    Assert.Same(b, t.Find("B"));       // B 仍在 _byId，只是没上机
}

[Fact]
public void TryPlace_SameWorkpieceAgain_ReturnsFalse()
{
    var t = NewTracker();
    var a = t.Create("A", 0);
    Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a));
    Assert.False(t.TryPlace(StationId.LcdBelt1, 0, a));        // 同名槽位
    Assert.False(t.TryPlace(StationId.LcdBelt1, 1, a));        // 换槽位也不行
    Assert.Single(t.Active);
}

[Fact]
public void TryPlace_UnknownStation_Throws()
{
    var t = NewTracker();
    var a = t.Create("A", 0);
    Assert.Throws<ArgumentException>(() => t.TryPlace(StationId.CamBelt, 0, a));
}

[Fact]
public void TryPlace_LaneOutOfRange_Throws()
{
    var t = NewTracker();
    var a = t.Create("A", 0);
    Assert.Throws<ArgumentOutOfRangeException>(() => t.TryPlace(StationId.LcdBelt1, 2, a));
    Assert.Throws<ArgumentOutOfRangeException>(() => t.TryPlace(StationId.LcdBelt1, -1, a));
}

[Fact]
public void TryGet_EmptySlot_ReturnsFalse()
{
    var t = NewTracker();
    Assert.False(t.TryGet(StationId.LcdBelt1, 0, out var wp));
    Assert.Null(wp);
}

[Fact]
public void TryRemove_ClearsSlotButKeepsFindable()
{
    var t = NewTracker();
    var a = t.Create("A", 0);
    t.TryPlace(StationId.LcdBelt1, 0, a);
    Assert.True(t.TryRemove(StationId.LcdBelt1, 0, out var got));
    Assert.Same(a, got);
    Assert.False(t.TryLocate("A", out _, out _));
    Assert.Same(a, t.Find("A"));       // _byId 只增不减
    Assert.Empty(t.Active);
}

[Fact]
public void Active_IsOrderedByStationThenLane()
{
    var t = NewTracker();
    var a = t.Create("A", 0); var b = t.Create("B", 0); var c = t.Create("C", 0);
    t.TryPlace(StationId.BlackBelt, 1, c);
    t.TryPlace(StationId.LcdBelt1, 0, a);
    t.TryPlace(StationId.LcdBelt1, 1, b);
    Assert.Equal(new[] { "A", "B", "C" }, t.Active.Select(x => x.Id).ToArray());
}

[Fact]
public void Clear_EmptiesSlotsAndIndex()
{
    var t = NewTracker();
    var a = t.Create("A", 0);
    t.TryPlace(StationId.LcdBelt1, 0, a);
    t.Clear();
    Assert.Empty(t.Active);
    Assert.Null(t.Find("A"));
}

[Fact]
public void TryLocate_Placed_ReturnsStationAndLane()
{
    var t = NewTracker();
    var a = t.Create("A", 0);
    t.TryPlace(StationId.BlackBelt, 1, a);
    Assert.True(t.TryLocate("A", out var station, out var lane));
    Assert.Equal(StationId.BlackBelt, station);
    Assert.Equal(1, lane);
}

[Fact]
public void TryGetAndTryRemove_ValidateStationAndLane()
{
    var t = NewTracker();
    Assert.Throws<ArgumentException>(() => t.TryGet(StationId.CamBelt, 0, out _));
    Assert.Throws<ArgumentOutOfRangeException>(() => t.TryGet(StationId.LcdBelt1, 5, out _));
    Assert.Throws<ArgumentException>(() => t.TryRemove(StationId.CamBelt, 0, out _));
    Assert.Throws<ArgumentOutOfRangeException>(() => t.TryRemove(StationId.LcdBelt1, 5, out _));
}

[Fact]
public void TryRemove_EmptySlot_ReturnsFalse()
{
    var t = NewTracker();
    Assert.False(t.TryRemove(StationId.LcdBelt1, 0, out var got));
    Assert.Null(got);
}

[Fact]
public void Clear_KeepsStationRegistration()
{
    var t = NewTracker();
    t.Clear();
    Assert.Throws<ArgumentException>(
        () => t.TryPlace(StationId.CamBelt, 0, t.Create("X", 0)));   // 回原不清注册表
    Assert.Throws<ArgumentOutOfRangeException>(
        () => t.TryPlace(StationId.LcdBelt1, 5, t.Create("Y", 0)));
}

[Fact]
public void Clear_DropsReverseIndex()
{
    var t = NewTracker();
    var a = t.Create("A", 0);
    t.TryPlace(StationId.LcdBelt1, 0, a);
    t.Clear();
    // Clear 后旧工件作废（_byId 已清），重新 Create 一个同 ID 的新工件必须能上机，
    // 说明 _placement 没有把旧引用扣住。
    var a2 = t.Create("A", 0);
    Assert.True(t.TryPlace(StationId.LcdBelt1, 0, a2));
}

[Fact]
public void Active_OrdersByLaneWithinSameStation()
{
    var t = NewTracker();
    var low = t.Create("LOW", 0); var high = t.Create("HIGH", 0);
    t.TryPlace(StationId.LcdBelt1, 1, high);      // 先放高流道
    t.TryPlace(StationId.LcdBelt1, 0, low);       // 后放低流道
    Assert.Equal(new[] { "LOW", "HIGH" }, t.Active.Select(x => x.Id).ToArray());
}

[Fact]
public void TryPlace_Failed_DoesNotRecordPlacement()
{
    var t = NewTracker();
    var a = t.Create("A", 0); var b = t.Create("B", 0);
    t.TryPlace(StationId.LcdBelt1, 0, a);
    Assert.False(t.TryPlace(StationId.LcdBelt1, 0, b));      // 目标被占
    Assert.False(t.TryLocate("B", out _, out _));            // 失败不得留下反向索引
    Assert.Single(t.Active);
}

[Fact]
public void TryPlace_AlreadyPlacedToOccupiedSlot_KeepsOriginalPlacement()
{
    var t = NewTracker();
    var a = t.Create("A", 0); var b = t.Create("B", 0);
    t.TryPlace(StationId.LcdBelt1, 0, a);
    t.TryPlace(StationId.BlackBelt, 0, b);
    Assert.False(t.TryPlace(StationId.BlackBelt, 0, a));     // a 想挪过去，目标被占
    Assert.True(t.TryGet(StationId.LcdBelt1, 0, out var still));
    Assert.Same(a, still);                                   // 原槽位不变
    Assert.True(t.TryLocate("A", out var st, out var ln));
    Assert.Equal(StationId.LcdBelt1, st);                    // 反向索引仍指原处
    Assert.Equal(0, ln);
}

[Fact]
public void TryPlace_ForeignWorkpiece_Throws()
{
    var t = NewTracker();
    var foreign = new Workpiece("X", 0);                     // 不是本 tracker 造的
    Assert.Throws<ArgumentException>(() => t.TryPlace(StationId.LcdBelt1, 0, foreign));
    Assert.Empty(t.Active);

    // 同一个 ID 也不能用另一个实例顶替，否则 ID 唯一性会被绕过
    var real = t.Create("Y", 0);
    Assert.True(t.TryPlace(StationId.LcdBelt1, 0, real));
    t.TryRemove(StationId.LcdBelt1, 0, out _);
    Assert.False(t.TryPlace(StationId.LcdBelt1, 0, new Workpiece("Y", 0)));
}

[Fact]
public void RegisterStation_RejectsDuplicateAndNonPositiveLaneCount()
{
    var t = NewTracker();
    Assert.Throws<ArgumentException>(() => t.RegisterStation(StationId.LcdBelt1, 2));
    Assert.Throws<ArgumentOutOfRangeException>(() => t.RegisterStation(StationId.Pick, 0));
    Assert.Throws<ArgumentOutOfRangeException>(() => t.RegisterStation(StationId.Pick, -1));
}
```

> `Active` 断言用 `System.Linq`；`WorkpieceTests.cs` 文件头加 `using System.Linq;`。

- [x] **Step 2: 跑测试确认变红**

Run: `dotnet build MotionSimulator.sln`
Expected: FAIL — `WorkpieceTracker` 不存在（CS0246）。

- [x] **Step 3: 实现 `WorkpieceTracker.cs`**

四个容器（照 spec §5.2）：`_slots`、`_placement`、`_byId`、`_laneCounts`。要点：

- `Create(string id, long createdTick)`：`id` 为 `null` 或空 → `ArgumentException`；`_byId` 已有同键 → `ArgumentException`；否则 `new Workpiece(id, createdTick)` 并登记进 `_byId`。上层 `StationContext.CreateWorkpiece` 传 `ctx.TickCount`。

- 校验：`_laneCounts.Count > 0` 时，`TryGet` / `TryPlace` / `TryRemove` 校验站在册且 `lane ∈ [0, laneCount)`；不在册抛 `ArgumentException`，越界抛 `ArgumentOutOfRangeException`。不校验时（无参构造）直接放行。
- `TryPlace`：槽位占用 → `false`；`_placement.ContainsKey(wp)` → `false`；**`wp` 不是本 tracker 造的（`_byId[wp.Id]` 不是同一个实例）→ `false`**（否则外部实例可绕过 ID 唯一性，位置表就不再是唯一事实源）；否则两边索引同时写入，**失败路径一律不得写 `_placement`**。
- `TryRemove`：槽位为空 → `false`；否则清 `_slots` 与 `_placement` 对应项。
- `TryLocate`：`_placement` 命中则 `true`。
- `Active`：取 `_slots` 的全部值，按 `(StationId, lane)` 升序排好返回**新的** `List<Workpiece>`（不能直接返回 `_slots.Values`，Dictionary 顺序不保证）。
- `Clear`：清 `_slots`、`_placement`、`_byId`；`_laneCounts` **保留**（注册信息与回原无关）。

- [x] **Step 4: 跑测试确认全绿**

Run: `dotnet test MotionSimulator.sln --no-build`
Expected: PASS — 192 个（172 + 20）。

- [x] **Step 5: 变异验证**

① 把 `TryPlace` 的 `_placement.ContainsKey` 判断删掉 → `TryPlace_SameWorkpieceAgain_ReturnsFalse` 变红。
② 把 `Active` 改成 `return _slots.Values.ToList()` → `Active_IsOrderedByStationThenLane` 变红（多跑几次）。
改回。

- [x] **Step 6: 提交**

```bash
git add src/MotionSimulator.Core/Workpieces/WorkpieceTracker.cs tests/MotionSimulator.Core.Tests/WorkpieceTests.cs
git commit -m "feat: 新增 WorkpieceTracker 位置表与站/流道校验"
```

---

### Task 3: `StationContext` 工件 API

**Files:**
- Modify: `src/MotionSimulator.Core/Stations/StationContext.cs`
- Create: `tests/MotionSimulator.Core.Tests/StationWorkpieceTests.cs`

**Interfaces:**
- Consumes: Task 2 的 `WorkpieceTracker`
- Produces: `StationContext` 上五个方法 —— `Workpiece(int lane)`、`TryPlace(int lane, Workpiece wp)`、`TryTransfer(int lane, StationId to, int toLane)`、`TryLeave(int lane, out Workpiece wp)`、`CreateWorkpiece(string id)`；构造函数第 11 个参数 `WorkpieceTracker workpieces = null`

- [x] **Step 1: 写失败测试**

新文件 `StationWorkpieceTests.cs`，`public class StationWorkpieceTests`。辅助方法与 `StationContractTests` 同款：

```csharp
static (StationContext ctx, WorkpieceTracker t, VirtualClock c) New(StationId id, int laneCount)
{
    var c = new VirtualClock();
    var bus = new SimulatedIoBus(new WiringMap());
    var t = new WorkpieceTracker(new[] { (StationId.LcdBelt1, 2), (StationId.LcdBelt2, 2) });
    var ctx = new StationContext(id, 0, c.Now, 20, bus, null, null, null,
        new AlarmCenter(), null, t);
    return (ctx, t, c);
}
```

用例：

```csharp
[Fact]
public void Workpiece_ReturnsNull_OnEmptySlot()
{
    var (ctx, _, _) = New(StationId.LcdBelt1, 2);
    Assert.Null(ctx.Workpiece(0));
}

[Fact]
public void CreateWorkpiece_RecordsCurrentTick()
{
    var (ctx, t, _) = New(StationId.LcdBelt1, 2);
    var wp = ctx.CreateWorkpiece("WP-1");
    Assert.Equal("WP-1", wp.Id);
    Assert.Equal(0, wp.CreatedTick);
    Assert.Same(wp, t.Find("WP-1"));
}

[Fact]
public void TryPlace_ThenWorkpiece_ReadsItBack()
{
    var (ctx, _, _) = New(StationId.LcdBelt1, 2);
    var wp = ctx.CreateWorkpiece("WP-1");
    Assert.True(ctx.TryPlace(1, wp));
    Assert.Same(wp, ctx.Workpiece(1));
    Assert.Null(ctx.Workpiece(0));
}

[Fact]
public void TryTransfer_MovesSameInstanceToDownstream()
{
    var (ctx, t, _) = New(StationId.LcdBelt1, 2);
    var wp = ctx.CreateWorkpiece("WP-1");
    ctx.TryPlace(0, wp);
    Assert.True(ctx.TryTransfer(0, StationId.LcdBelt2, 1));
    Assert.Null(ctx.Workpiece(0));
    Assert.True(t.TryGet(StationId.LcdBelt2, 1, out var down));
    Assert.Same(wp, down);                       // B11：同一引用
}

[Fact]
public void TryTransfer_ToSelf_Throws()
{
    var (ctx, _, _) = New(StationId.LcdBelt1, 2);
    var wp = ctx.CreateWorkpiece("WP-1");
    ctx.TryPlace(0, wp);
    Assert.Throws<ArgumentException>(() => ctx.TryTransfer(0, StationId.LcdBelt1, 1));
}

[Fact]
public void TryTransfer_FromEmptySlot_ReturnsFalse()
{
    var (ctx, _, _) = New(StationId.LcdBelt1, 2);
    Assert.False(ctx.TryTransfer(0, StationId.LcdBelt2, 0));
}

[Fact]
public void TryTransfer_WhenDownstreamOccupied_ReturnsFalseAndKeepsUpstream()
{
    var (ctx, t, _) = New(StationId.LcdBelt1, 2);
    var a = ctx.CreateWorkpiece("A");
    var b = t.Create("B", 0);
    t.TryPlace(StationId.LcdBelt2, 0, b);
    ctx.TryPlace(0, a);
    Assert.False(ctx.TryTransfer(0, StationId.LcdBelt2, 0));   // B14
    Assert.Same(a, ctx.Workpiece(0));                          // 上游不动
    Assert.True(t.TryGet(StationId.LcdBelt2, 0, out var still));
    Assert.Same(b, still);                                     // 下游不动
}

[Fact]
public void TryLeave_RemovesFromSlot()
{
    var (ctx, t, _) = New(StationId.LcdBelt1, 2);
    var wp = ctx.CreateWorkpiece("WP-1");
    ctx.TryPlace(0, wp);
    Assert.True(ctx.TryLeave(0, out var gone));
    Assert.Same(wp, gone);
    Assert.Null(ctx.Workpiece(0));
    Assert.Same(wp, t.Find("WP-1"));
}

[Fact]
public void NoTracker_AnyWorkpieceCall_ThrowsInvalidOperation()
{
    var c = new VirtualClock();
    var ctx = new StationContext(StationId.LcdBelt1, 0, c.Now, 20,
        new SimulatedIoBus(new WiringMap()), null, null, null, new AlarmCenter(), null);
    Assert.Throws<InvalidOperationException>(() => ctx.Workpiece(0));
    Assert.Throws<InvalidOperationException>(() => ctx.CreateWorkpiece("X"));
    Assert.Throws<InvalidOperationException>(() => ctx.TryPlace(0, null));
}

[Fact]
public void TryTransfer_IllegalTarget_ThrowsBeforeTouchingSource()
{
    var (ctx, _, _) = New(StationId.LcdBelt1, 2);
    var wp = ctx.CreateWorkpiece("WP-1");
    ctx.TryPlace(0, wp);

    // 目标站未注册 / 目标流道越界：必须在动源槽位之前就抛出来，否则工件凭空消失
    Assert.Throws<ArgumentException>(() => ctx.TryTransfer(0, StationId.CamBelt, 0));
    Assert.Throws<ArgumentOutOfRangeException>(() => ctx.TryTransfer(0, StationId.LcdBelt2, 9));

    Assert.Same(wp, ctx.Workpiece(0));                          // 仍在原位
}
```

- [x] **Step 2: 跑测试确认变红**

Run: `dotnet build MotionSimulator.sln`
Expected: FAIL — `StationContext` 没有这些成员，且构造函数不接受第 11 个参数（CS1501/CS1739）。

- [x] **Step 3: 实现 `StationContext.cs` 改动**

- 字段 `readonly WorkpieceTracker _workpieces;`，构造函数尾部 `WorkpieceTracker workpieces = null`。
- 私有辅助 `WorkpieceTracker Tracker()`：为 `null` 时抛 `InvalidOperationException("未接入工件追踪器：StationContext 构造时没有传入 WorkpieceTracker。")`，否则返回它。
- `Workpiece(lane)`：`Tracker().TryGet(_id, lane, out var wp)`，返回 `wp`（空槽 `TryGet` 给 `null`）。
- `TryPlace(lane, wp)`：`Tracker().TryPlace(_id, lane, wp)`。
- `TryTransfer(lane, to, toLane)`：**先校验目标**，再动源槽位，顺序不能反：
  1. `to == _id` → 抛 `ArgumentException`。
  2. `Tracker().TryGet(to, toLane, out _)` —— 这一句同时完成「目标站已注册」「目标流道在范围内」的校验（非法会抛），**并且**在 `TryGet` 返回 `true`（目标占用）时直接 `return false`。此时源槽位一个字节都没动。
  3. `TryRemove(_id, lane, out var wp)`，`false` 直接返回 `false`。
  4. `TryPlace(to, toLane, wp)`；**若失败必须把 `wp` 放回原位**（`TryPlace(_id, lane, wp)`）再返回 `false`——否则工件凭空消失。正常路径上第 2 步已确认目标空槽，这一步只剩理论可能，但不能省。
- `TryLeave(lane, out wp)`：`Tracker().TryRemove(_id, lane, out wp)`。
- `CreateWorkpiece(id)`：`Tracker().Create(id, _tickCount)`。

- [x] **Step 4: 跑测试确认全绿**

Run: `dotnet test MotionSimulator.sln --no-build`
Expected: PASS — 202 个（192 + 10）。既有 165 个测试无一改动、全部仍通过。

- [x] **Step 5: 变异验证**

三条，每条改回后确认恢复 202 绿：

1. 把第 2 步（`TryGet` 目标校验 + 占用提前返回）与第 3 步（`TryRemove` 源槽位）**顺序颠倒** → `TryTransfer_IllegalTarget_ThrowsBeforeTouchingSource` 与 `TryTransfer_WhenDownstreamOccupied_ReturnsFalseAndKeepsUpstream` 必须变红。
2. 把 `TryTransfer` 的 `Tracker()` 换成直接用 `_workpieces` → `NoTracker_AnyWorkpieceCall_ThrowsInvalidOperation` 必须变红（`NullReferenceException` 而非 `InvalidOperationException`）。
3. **组合变异**：同时删掉第 2 步的「目标占用提前返回」和第 4 步的回滚行 → `TryTransfer_WhenDownstreamOccupied_ReturnsFalseAndKeepsUpstream` 必须变红（工件丢失，`Assert.Same` 拿到 null）。

> 单独删第 4 步的回滚行**不会**变红，这是如实记录而非缺陷：第 2 步已确认目标空槽、第 3 步只摘源槽位、单线程无重入，回滚行在当前实现下不可达。保留它是为了让「未来改动第 2/3 步」时不至于静默丢件，所以只做组合变异，不做代码接缝（不为此改 Core 公开 API 形状）。


- [x] **Step 6: 提交**

```bash
git add src/MotionSimulator.Core/Stations/StationContext.cs tests/MotionSimulator.Core.Tests/StationWorkpieceTests.cs
git commit -m "feat: StationContext 增加工件访问与站间移交方法"
```

---

### Task 4: `StepStationBase` 在检作业队列

**Files:**
- Modify: `src/MotionSimulator.Core/Stations/StepStationBase.cs`
- Modify: `tests/MotionSimulator.Core.Tests/WorkpieceTests.cs`（追加 `StepStationJobQueueTests` 类）

**Interfaces:**
- Consumes: Task 1 的 `Workpiece`
- Produces:
  - `protected void TrackJob(int lane, Workpiece workpiece, Func<bool> isCompleted, Action<StationContext, Workpiece> onCompleted)`
  - `protected int DrainCompletedJobs(StationContext ctx, int lane)`
  - `HomeReset` 清空队列，`OnFault` 不清空

- [x] **Step 1: 写失败测试**

```csharp
sealed class JobStation : StepStationBase
{
    public JobStation() : base(StationId.NgBelt, 2) { }
    public List<bool> Done = new List<bool>();
    public List<string> Fired = new List<string>();
    public void Track(int lane, Workpiece wp, Func<bool> done, Action<StationContext, Workpiece> cb)
        => TrackJob(lane, wp, done, cb);
    public int Drain(StationContext ctx, int lane) => DrainCompletedJobs(ctx, lane);
    protected override void OnTick(StationContext ctx) { }
}

static (JobStation s, StationContext ctx, WorkpieceTracker t) NewJobStation()
{
    var c = new VirtualClock();
    var t = new WorkpieceTracker();
    var ctx = new StationContext(StationId.NgBelt, 0, c.Now, 20,
        new SimulatedIoBus(new WiringMap()), null, null, null, new AlarmCenter(), null, t);
    var s = new JobStation();
    s.Init(ctx);
    return (s, ctx, t);
}
```

```csharp
[Fact]
public void Drain_ReturnsZero_WhileNotCompleted()
{
    var (s, ctx, t) = NewJobStation();
    var done = false;
    s.Track(0, t.Create("A", 0), () => done, (c, w) => { });
    Assert.Equal(0, s.Drain(ctx, 0));
}

[Fact]
public void Drain_FiresCallbackWithSameWorkpiece()
{
    var (s, ctx, t) = NewJobStation();
    var wp = t.Create("A", 0);
    var done = false; var seen = (Workpiece)null;
    s.Track(0, wp, () => done, (c, w) => seen = w);
    done = true;
    Assert.Equal(1, s.Drain(ctx, 0));
    Assert.Same(wp, seen);
}

[Fact]
public void Drain_FiresInStartOrder_WhenCompletingOutOfOrder()
{
    var (s, ctx, t) = NewJobStation();
    var done = new[] { false, false, false };
    s.Track(0, t.Create("A", 0), () => done[0], (c, w) => s.Fired.Add("A"));
    s.Track(0, t.Create("B", 0), () => done[1], (c, w) => s.Fired.Add("B"));
    s.Track(0, t.Create("C", 0), () => done[2], (c, w) => s.Fired.Add("C"));

    done[2] = true;                        // C 先完成（后发先至）
    Assert.Equal(0, s.Drain(ctx, 0));      // A 未完，C 不得越过
    Assert.Empty(s.Fired);

    done[0] = true;
    Assert.Equal(1, s.Drain(ctx, 0));
    Assert.Equal(new[] { "A" }, s.Fired.ToArray());

    done[1] = true;
    Assert.Equal(2, s.Drain(ctx, 0));      // B、C 一起放出，仍按发起序
    Assert.Equal(new[] { "A", "B", "C" }, s.Fired.ToArray());
}

[Fact]
public void Drain_IsLaneScoped()
{
    var (s, ctx, t) = NewJobStation();
    var done = true;
    s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
    Assert.Equal(0, s.Drain(ctx, 1));
    Assert.Empty(s.Fired);
}

[Fact]
public void HomeReset_ClearsQueue_AndNoCallbackFires()
{
    var (s, ctx, t) = NewJobStation();
    var done = false;
    s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
    s.HomeReset(ctx);
    done = true;
    Assert.Equal(0, s.Drain(ctx, 0));
    Assert.Empty(s.Fired);
}

[Fact]
public void OnFault_KeepsQueue()
{
    var (s, ctx, t) = NewJobStation();
    var done = false;
    s.Track(0, t.Create("A", 0), () => done, (c, w) => s.Fired.Add("A"));
    s.OnFault(ctx);
    done = true;
    Assert.Equal(1, s.Drain(ctx, 0));
    Assert.Equal(new[] { "A" }, s.Fired.ToArray());
}
```

- [x] **Step 2: 跑测试确认变红**

Run: `dotnet build MotionSimulator.sln`
Expected: FAIL — `TrackJob` / `DrainCompletedJobs` 不存在（CS0103/CS1061）。

- [x] **Step 3: 实现**

在 `StepStationBase` 内加一个私有行结构与队列：

```csharp
sealed class PendingJob
{
    public Workpiece Workpiece;
    public Func<bool> IsCompleted;
    public Action<StationContext, Workpiece> OnCompleted;
}
readonly Dictionary<int, List<PendingJob>> _jobs = new Dictionary<int, List<PendingJob>>();
```

- `TrackJob`：`lane` 越界走现有 `CheckLane(lane)`；`_jobs[lane]` 不存在则建，然后 `Add`。参数 `null` 检查按仓库既有风格（`ArgumentException`）。
- `DrainCompletedJobs`：取 `_jobs[lane]`；**while 头部元素 `IsCompleted()` 为真**才 `RemoveAt(0)` 并调回调，遇到第一个假的立即 `return count`。
- `HomeReset`（第 71 行那个 public 方法）在调用 `OnHomeReset(ctx)` 之前清空 `_jobs`。

- [x] **Step 4: 跑测试确认全绿**

Run: `dotnet test MotionSimulator.sln --no-build`
Expected: PASS — 208 个（202 + 6）。

- [x] **Step 5: 变异验证**

把 `DrainCompletedJobs` 的 `while` 改成 `for` 遍历全部已完成项 → `Drain_FiresInStartOrder_WhenCompletingOutOfOrder` 变红（第一拍会放出 3 个）。改回。

- [x] **Step 6: 提交**

```bash
git add src/MotionSimulator.Core/Stations/StepStationBase.cs tests/MotionSimulator.Core.Tests/WorkpieceTests.cs
git commit -m "feat: StepStationBase 增加在检作业队列与按序完成原语"
```

---

### Task 5: `TickScheduler` 接线

**Files:**
- Modify: `src/MotionSimulator.Core/Scheduling/TickScheduler.cs`
- Modify: `tests/MotionSimulator.Core.Tests/WorkpieceTests.cs`（追加 `SchedulerWorkpieceWiringTests` 类）

**Interfaces:**
- Consumes: Task 2 的 `WorkpieceTracker`、Task 3 的 ctx 参数
- Produces:
  - 构造函数**最末尾**（第 12 参，`safety` 之后）`WorkpieceTracker workpieces = null`
  - `public WorkpieceTracker Workpieces { get; }`
  - 构造时对每个工站调用 `workpieces.RegisterStation(s.Id, s.LaneCount)`
  - 每拍构造 `StationContext` 时把 `_workpieces` 传进去（第 11 参）

- [x] **Step 1: 写失败测试**

```csharp
[Fact]
public void Scheduler_RegistersStationsWithTracker()
{
    var t = new WorkpieceTracker();
    var sched = NewScheduler(t);
    Assert.Throws<ArgumentException>(
        () => t.TryPlace(StationId.CamBelt, 0, t.Create("X", 0)));   // 未注册站
    Assert.Throws<ArgumentOutOfRangeException>(
        () => t.TryPlace(StationId.NgBelt, 1, t.Create("Y", 0)));    // NgBelt 只有 1 道
}

[Fact]
public void Scheduler_Workpieces_IsSameInstance()
{
    var t = new WorkpieceTracker();
    Assert.Same(t, NewScheduler(t).Workpieces);
}

[Fact]
public void Scheduler_NullTracker_WorkpiecesIsNull()
{
    Assert.Null(NewScheduler(null).Workpieces);
}

[Fact]
public void Scheduler_PassesTrackerToStationContext()
{
    // 属性相等测不到「每拍 ctx 有没有带上 tracker」——NewContext 忘了补第 11 参时，前三个用例全绿。
    // 用「工站里能建出工件」来观测：ctx 的 Workpieces 为 null 时 CreateWorkpiece 会抛 InvalidOperationException。
    var t = new WorkpieceTracker();
    var probe = new TrackerProbeStation(StationId.NgBelt, 1);
    var sch = NewScheduler(t, probe);
    sch.Tick();
    Assert.NotNull(probe.CreatedWorkpiece);
    Assert.Same(probe.CreatedWorkpiece, t.Find("P1"));
}
```

`NewScheduler(WorkpieceTracker t, TrackerProbeStation probe = null)` 复用 `SchedulerTests.cs` 的构造形态（`VirtualClock` + `SimulatedIoBus` + `SimulatedMotionSystem`/`ScriptedVision`/`ScriptedDeviceChannel` + `MachinePhaseMachine` + `AlarmCenter`，`tickMs` 取 20），只放一个 1 流道的 `NgBelt` 站。

**参数位置（2026-12-06 实现前修正）**：`TickScheduler` 真实构造是 **11 参**——`(stations, io, motion, vision, device, clock, machine, alarms, tickMs, ILogSink log = null, ISafetyEvaluator safety = null)`。现有调用点（`src/MotionSimulator.Simulation/ScenarioRunner.cs:107`、`tests/MotionSimulator.Core.Tests/SafetyTests.cs:172`、`:204`）用**位置参数**把 `log` / `safety` 传在第 10、11 位，所以 `workpieces` 只能追加在 `safety` 之后（第 12 参）；若插在 `tickMs` 之后，上述三处会把 `_log` 塞进 `WorkpieceTracker` 形参、直接编译失败（CS1503）。测试里用命名参数 `workpieces: t` 跳过两个可选项。

```csharp
sealed class TrackerProbeStation : IStation
{
    public TrackerProbeStation(StationId id, int lanes)
    {
        Id = id;
        LaneCount = lanes;
        Lanes = new LaneState[lanes];
        for (int i = 0; i < lanes; i++) Lanes[i] = new LaneState();
    }
    public StationId Id { get; }
    public int LaneCount { get; }
    public string DisplayName { get { return Id.ToString(); } }
    public LaneState[] Lanes { get; }
    public bool IsHomeDone { get { return true; } }
    /// <summary>工站在 Tick 里造出的工件，供用例观测 ctx 是否真的拿到了 tracker。</summary>
    public Workpiece CreatedWorkpiece;
    public void Init(StationContext ctx) { }
    public void HomeReset(StationContext ctx) { }
    public void Tick(StationContext ctx) { CreatedWorkpiece = ctx.CreateWorkpiece("P1"); }
    public void OnFault(StationContext ctx) { }
    public void OnResume(StationContext ctx) { }
}

static TickScheduler NewScheduler(WorkpieceTracker t, TrackerProbeStation probe = null)
{
    var c = new VirtualClock();
    var m = new MachinePhaseMachine();
    m.TryTransition(MachineState.Homing, out _);   // 只有 Homing/Running 才跑工站
    return new TickScheduler(new IStation[] { probe ?? new TrackerProbeStation(StationId.NgBelt, 1) },
        new SimulatedIoBus(new WiringMap()), new SimulatedMotionSystem(c),
        new ScriptedVision(c), new ScriptedDeviceChannel(c), c, m, new AlarmCenter(), 20,
        workpieces: t);
}
```

现有 `TickScheduler` 构造是 11 参（9 个必填 + `log`、`safety` 两个可选），新参数追加在 `safety` 之后。只放一个站，`CamBelt` 才不会被注册，`NgBelt` 只有 0 号流道。

- [x] **Step 2: 跑测试确认变红**

Run: `dotnet build MotionSimulator.sln`
Expected: FAIL — `TickScheduler` 无 `Workpieces` 属性（CS1061）、无 `workpieces:` 命名参数（CS1739）。

- [x] **Step 3: 实现**

- 字段 `readonly WorkpieceTracker _workpieces;`；构造函数参数列表最末尾（`ISafetyEvaluator safety = null` 之后）加 `WorkpieceTracker workpieces = null`。
- 构造体内：`_workpieces = workpieces; if (workpieces != null) foreach (var s in _stations) workpieces.RegisterStation(s.Id, s.LaneCount);`
- 属性 `public WorkpieceTracker Workpieces { get { return _workpieces; } }`。
- `TickScheduler.NewContext(...)`（约 `:203`）的 `new StationContext(...)` 末尾补 `_workpieces`。
- `src/MotionSimulator.Simulation/ScenarioRunner.cs:107` **不改**：它按位置传 `_log, Safety`，`workpieces` 走默认 null 即可，Task 7 再接。

- [x] **Step 4: 跑测试确认全绿**

Run: `dotnet test MotionSimulator.sln --no-build`
Expected: PASS — 212 个（208 + 4）。

- [x] **Step 5: 提交**

```bash
git add src/MotionSimulator.Core/Scheduling/TickScheduler.cs tests/MotionSimulator.Core.Tests/WorkpieceTests.cs
git commit -m "feat: TickScheduler 持有工件追踪器并透传给每拍上下文"
```

---

### Task 6: 录制与回放

**Files:**
- Modify: `src/MotionSimulator.Simulation/TickRecorder.cs`
- Modify: `src/MotionSimulator.Simulation/ReplayPlayer.cs`
- Modify: `tests/MotionSimulator.Core.Tests/ReplayTests.cs`

**Interfaces:**
- Consumes: Task 5 的 `TickScheduler.Workpieces`
- Produces:
  - `TickRecord` 构造尾部 `string[] workpieces = null`，属性 `public string[] Workpieces { get; }`
  - `TickRecorder.Capture(long, TimeSpan, string, int[], bool[], bool[], string[], string[] workpieces = null)`
  - `TickRecorder.Capture(TickResult, int[], bool[], bool[], string[], string[] workpieces = null)`
  - `TickRecorder.Capture(TickScheduler, IIoBus, AlarmCenter, int)` 内部自行取快照，签名不变
  - `ReplayPlayer.Matches` 比较 `Workpieces`

- [x] **Step 1: 写失败测试**

在 `ReplayTests.cs` 追加：

```csharp
[Fact]
public void TickRecord_SerializesWorkpieces_BetweenStepsAndInputs()
{
    var r = new TickRecorder();
    r.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
        new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "", "WP-1" });
    var line = r.ToJsonLines();
    int atSteps = line.IndexOf("\"steps\"", StringComparison.Ordinal);
    int atWp = line.IndexOf("\"wp\"", StringComparison.Ordinal);
    int atInputs = line.IndexOf("\"inputs\"", StringComparison.Ordinal);
    Assert.True(atSteps >= 0 && atSteps < atWp && atWp < atInputs);
    Assert.Contains("[\"\",\"WP-1\"]", line);
}

[Fact]
public void FromJsonLines_ToleratesMissingWpField()
{
    var line = "{\"tick\":1,\"now\":20,\"state\":\"Running\",\"steps\":[1],\"inputs\":[true],\"outputs\":[false],\"alarms\":[]}\n";
    var rec = TickRecorder.FromJsonLines(line);
    Assert.Single(rec.Records);
    Assert.Empty(rec.Records[0].Workpieces);
}

[Fact]
public void Replay_WorkpiecesDiffer_Mismatches()
{
    var a = new TickRecorder();
    a.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
        new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-1" });
    var b = new TickRecorder();
    b.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
        new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-2" });
    Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
}

[Fact]
public void Replay_WpLengthDiffers_MismatchesWithoutThrowing()
{
    var a = new TickRecorder();
    a.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
        new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-1", "" });
    var b = new TickRecorder();
    b.Capture(1, TimeSpan.FromMilliseconds(20), "Running",
        new[] { 1 }, new[] { true }, new[] { false }, new string[0], new[] { "WP-1" });
    Assert.False(new ReplayPlayer(a.Records).Matches(new ReplayPlayer(b.Records)));
}
```

- [x] **Step 2: 跑测试确认变红**

Run: `dotnet build MotionSimulator.sln`
Expected: FAIL — `TickRecord` 不接受第 8 个参数、`Workpieces` 不存在。

- [x] **Step 3: 实现**

- `TickRecord`：加字段与属性；构造 `workpieces == null ? new string[0] : (string[])workpieces.Clone()`。
- `TickRecorder`：两个 `Capture` 重载各加尾部可选参数并透传（`Capture(TickScheduler, IIoBus, AlarmCenter, int)` 内部调用时把取到的数组传下去）。
- `ToJsonLines`：在 `"steps"` 之后、`"inputs"` 之前追加 `sb.Append(",\"wp\":"); AppendStrings(sb, r.Workpieces);`。
- `FromJsonLines`：按 `"wp"` 键解析字符串数组；整行没有该键时留空数组。解析用与现有 `"alarms"` 相同的 `AppendStrings`/扫描风格，不引入 JSON 库。
- `ReplayPlayer.Matches`：把 `SameStrings(a.Workpieces, b.Workpieces)` 并入现有 `if (!SameInts(...) || ...)` 条件。
- `TickRecorder.Capture(TickScheduler, IIoBus, AlarmCenter, int)`：在既有 `stationSteps` 循环之后，用同样的 `for s / for lane` 顺序从 `scheduler.Workpieces` 取 `TryGet` 结果拼 `string[]`，空槽写 `""`；`scheduler.Workpieces == null` 时传 `null`。

- [x] **Step 4: 跑测试确认全绿**

Run: `dotnet test MotionSimulator.sln --no-build`
Expected: PASS — 216 个（212 + 4）。

- [x] **Step 5: 变异验证**

把 `ReplayPlayer.Matches` 里的 `Workpieces` 比较删掉 → `Replay_WorkpiecesDiffer_Mismatches` 变红。改回。

- [x] **Step 6: 提交**

```bash
git add src/MotionSimulator.Simulation/TickRecorder.cs src/MotionSimulator.Simulation/ReplayPlayer.cs tests/MotionSimulator.Core.Tests/ReplayTests.cs
git commit -m "feat: 录制与回放增加工件展平字段，旧录制缺字段容错"
```

---

### Task 7: `ScenarioRunner` 与跨站端到端

**Files:**
- Modify: `src/MotionSimulator.Simulation/ScenarioRunner.cs`
- Modify: `tests/MotionSimulator.Core.Tests/EndToEndTests.cs`

**Interfaces:**
- Consumes: Task 5 的 `TickScheduler.Workpieces`、Task 6 的 `TickRecord.Workpieces`
- Produces: `ScenarioRunner.Workpieces`（类型 `WorkpieceTracker`，`Build()` 后可用）；`Home()` 在全部工站 `HomeReset` 之后清空位置表

- [x] **Step 1: 写失败测试**

在 `EndToEndTests.cs` 追加两个工站类、一个辅助方法与五个用例：

```csharp
sealed class PipelineUpstream : StepStationBase
{
    public PipelineUpstream() : base(StationId.LcdBelt1, 1) { }
    public Workpiece Handed;
    protected override void OnHomeReset(StationContext ctx) { SetHomeDone(true); }
    protected override void OnTick(StationContext ctx)
    {
        switch (Lanes[0].Step)
        {
            case 0:
                if (ctx.Workpiece(0) != null) Goto(0, 10);
                break;
            case 10:
                var wp = ctx.Workpiece(0);
                if (wp != null && ctx.TryTransfer(0, StationId.LcdBelt2, 0))
                {
                    Handed = wp;
                    Goto(0, 0);
                }
                break;
        }
    }
}

sealed class PipelineDownstream : StepStationBase
{
    public PipelineDownstream() : base(StationId.LcdBelt2, 1) { }
    public Workpiece Seen;
    protected override void OnHomeReset(StationContext ctx) { SetHomeDone(true); }
    protected override void OnTick(StationContext ctx) { Seen = ctx.Workpiece(0); }
}

static ScenarioRunner NewPipeline(out PipelineUpstream up, out PipelineDownstream down)
{
    up = new PipelineUpstream();
    down = new PipelineDownstream();
    var r = new ScenarioRunner();
    r.AddStation(up);
    r.AddStation(down);
    r.Build();
    r.Home();      // Idle → Homing → Ready，同时清空位置表
    return r;
}
```

```csharp
[Fact]
public void Pipeline_UpstreamReleasesBeforeVerdict_DownstreamSeesLateNg()
{
    var r = NewPipeline(out var up, out var down);
    r.Start();
    var wp = r.Workpieces.Create("WP-1", 0);
    r.Workpieces.TryPlace(StationId.LcdBelt1, 0, wp);

    int guard = 0;
    while (up.Handed == null && guard++ < 20) r.Step();

    Assert.Same(wp, up.Handed);                     // 已移交
    Assert.Same(wp, down.Seen);                     // 下游拿到同一实例（B11）
    Assert.Equal(WorkpieceState.Pending, down.Seen.State);

    wp.Judge(false, "LCD 不亮");                     // 结论此刻才回来（B12）
    r.Step();
    Assert.Equal(WorkpieceState.Ng, down.Seen.State);
}

[Fact]
public void Pipeline_DownstreamOccupied_UpstreamNeverReleases()
{
    var r = NewPipeline(out var up, out _);
    r.Start();
    r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("BLOCK", 0));
    var wp = r.Workpieces.Create("WP-1", 0);
    r.Workpieces.TryPlace(StationId.LcdBelt1, 0, wp);

    for (int i = 0; i < 20; i++) r.Step();

    Assert.Null(up.Handed);
    Assert.True(r.Workpieces.TryGet(StationId.LcdBelt1, 0, out var still));
    Assert.Same(wp, still);                         // B14：上游槽位不变
}

[Fact]
public void Alarm_DoesNotClearWorkpieceTable()
{
    var r = NewPipeline(out _, out _);
    var wp = r.Workpieces.Create("WP-1", 0);
    r.Workpieces.TryPlace(StationId.LcdBelt1, 0, wp);

    r.Alarms.Raise(TestAlarm(StationId.LcdBelt1, 0, 0));   // 复用本文件既有辅助

    Assert.Single(r.Workpieces.Active);             // B17
    Assert.Same(wp, r.Workpieces.Active[0]);
}

[Fact]
public void Home_ClearsWorkpieceTable()
{
    var r = NewPipeline(out _, out _);
    r.Workpieces.TryPlace(StationId.LcdBelt1, 0, r.Workpieces.Create("WP-1", 0));
    Assert.Single(r.Workpieces.Active);

    r.Home();                                       // Ready → Homing → Ready
    Assert.Empty(r.Workpieces.Active);              // B16
    Assert.Null(r.Workpieces.Find("WP-1"));
}

[Fact]
public void Recorder_FlattensWorkpiecesInStationOrder()
{
    var r = NewPipeline(out _, out _);
    r.Workpieces.TryPlace(StationId.LcdBelt2, 0, r.Workpieces.Create("A", 0));
    r.Step();

    var last = r.Recorder.Records[r.Recorder.Records.Count - 1];
    Assert.Equal(2, last.Workpieces.Length);        // 两站 × 各 1 道
    Assert.Equal("", last.Workpieces[0]);           // 上游空
    Assert.Equal("A", last.Workpieces[1]);          // 下游有
}
```

- [x] **Step 2: 跑测试确认变红**

Run: `dotnet build MotionSimulator.sln`
Expected: FAIL — `ScenarioRunner` 没有 `Workpieces`（CS1061）。

- [x] **Step 3: 实现**

- `Build()`：在 `new TickScheduler(...)` **之前**加 `Workpieces = new WorkpieceTracker();`，并把 `Workpieces` 作为第 12 个实参传下去（`_tickMs, _log, Safety, Workpieces`）。
- **`NewContext(IStation)`（约 `:218-221`）的 `new StationContext(...)` 末参补 `Workpieces`** —— 这是本任务最容易漏的一条。`NewContext` 同时给 `Init`（`Build` 里）、`HomeReset`（`Home` 里）、`OnResume`（`ResumeAll` 里）供 ctx；只改 `TickScheduler.NewContext` 的话，tick 的 ctx 有 tracker 而三条生命周期钩子的 ctx 没有，工站在钩子里调工件 API 会抛 `InvalidOperationException`。顺序必须是：先建 `Workpieces`、再建 `TickScheduler`、最后 `Init`。
- `Home()`：在 `for (int i = 0; i < _stations.Count; i++) _stations[i].HomeReset(NewContext(_stations[i]));` 循环**之后**、`for (int i = 0; i < maxTicks && ...) Step();` 循环**之前**加 `Workpieces.Clear();`。
- 属性 `public WorkpieceTracker Workpieces { get; private set; }`；`ScenarioRunner.cs` 顶部补 `using MotionSimulator.Core.Workpieces;`。

- [x] **Step 4: 跑测试确认全绿**

Run: `dotnet test MotionSimulator.sln --no-build`
Expected: PASS — 228 个。

- [x] **Step 5: 提交**

```bash
git add src/MotionSimulator.Simulation/ScenarioRunner.cs tests/MotionSimulator.Core.Tests/EndToEndTests.cs
git commit -m "feat: 场景运行器暴露工件追踪器，回原清空位置表，补跨站流水端到端用例"
```

---

### Task 8: 本设计的文档同步

**Files:**
- Modify: `AGENTS.md`
- Modify: `docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md`

- [x] **Step 1: 改 `AGENTS.md`**

- §4 目录树：`Stations/` 之后加一行 `│   │   ├── Workpieces/  Workpiece, WorkpieceTracker`。
- §5.2 基线：`165 个测试` → **228**（按 Task 7 完成后的真实数字写，跑一次 `dotnet test` 确认后再填）。
- §6 设计文档表：加一行 `docs/superpowers/specs/2026-12-06-cross-station-pipeline-design.md | 跨工站流水与工件追踪：Workpiece、位置表、在检队列、B11–B20`。

- [x] **Step 2: 改基线 spec §4.3**

在该节的「不塞进 `LaneState`」段落后补一段：

> **2026-12-06 补注**：工件本身由 `Core/Workpieces/WorkpieceTracker` 承载，`LaneState` 仍不含工件字段，
> 本条结论不变。跨工站流水的设计与契约见 `2026-12-06-cross-station-pipeline-design.md`。

- [x] **Step 3: 验证**

Run: `dotnet build MotionSimulator.sln && dotnet test MotionSimulator.sln --no-build`
Expected: 0 warning / 0 error，全部测试通过。

- [x] **Step 4: 提交**

```bash
git add AGENTS.md docs/superpowers/specs/2026-11-30-runtime-mechanism-design.md
git commit -m "docs: 同步工件追踪的目录与测试基线"
```

---

## 完成标准

- `dotnet build MotionSimulator.sln` → 0 warning / 0 error。
- `dotnet test MotionSimulator.sln --no-build` → 228 个全部通过（原 165 + 63）。
- `ArchitectureTests` 全绿（Core 引用白名单未被破坏）。
- 8 个任务各自有独立的提交，历史可逐任务回退。

---

## 附：已在计划阶段完成的前置项（不属于执行范围）

「文件数多于职责数」的成因与处理方案已固化为 `AGENTS.md` §4.1「文件组织原则」，并在 §7 工作约定加了
「新增文件前先读 §4.1」的交叉引用。执行者按 §4.1 判断新文件的粒度即可，无需再回头读这段历史。
