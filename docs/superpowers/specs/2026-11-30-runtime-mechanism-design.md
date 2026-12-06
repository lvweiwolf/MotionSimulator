# 运控软件运行机制设计（重写基线）

> **命名变更（2026-12-05）**：本仓库已由 `PCMotionCore` 更名为 `MotionSimulator`，
> 三个工程同步更名为 `MotionSimulator.*`。本文是更名前的历史记录，正文保留原样：
> 文中的 `PCMotion.sln`、`PCMotion.Core`、`PCMotion.Simulation`、`PCMotion.Core.Tests`
> 分别对应现名 `MotionSimulator.sln`、`MotionSimulator.Core`、`MotionSimulator.Simulation`、
> `MotionSimulator.Core.Tests`；单独出现的 `PCMotion` 及 `PCMotion\...` 路径仍指遗留工程。

- 日期：2026-11-30
- 状态：待评审
- 范围：**只覆盖"整体运行机制"** —— 调度、状态推进、硬件抽象、时钟、报警停机、仿真。
  各工站的具体工艺内容（做什么检测、判据、节拍）**不在本设计范围内**，后续逐站迁移时另行设计。
- 遗留代码基线：`E:\Git\LCD20261109\PCMotion`（net48 / WinForms / 8.3 万行）

---

## 1. 目的

遗留软件把"运行机制"和"15 个工站的业务逻辑"揉在同一层里：调度靠一个 `while(true)` 线程，工站靠
`switch (RunStep)` 推进，工站之间靠物理 IO 位握手，注册靠反射扫方法名。三者互相纠缠，导致：

- 机制层面的问题（阻塞、无超时、顺序隐式）无法单独修复，一改就牵动 15 个工站；
- 工站逻辑无法单独测试，因为没有可替换的时钟、IO、轴、视觉。

本设计先把机制抽出来独立成型，**让工站变成"只需要写业务步骤"的纯逻辑**。机制定型后，15 个工站
可以按任意顺序、任意节奏迁移，且每一个都能在仿真下被验证。

**成功判据**：在没有实机的条件下，能用一个仿真配置文件驱动整机机制跑通
"上电 → 回原 → 启动 → 运行 → 报警 → 复位 → 继续"，并且能回放、能断言、能定位到具体工站的具体步骤。

---

## 2. 遗留机制解剖

以下结论均来自源码实测，行号为当前工作区状态。

### 2.1 调度：单线程轮询，无预算、无看门狗

`PCMotion\自动AutoPro\AutoRun.cs:850` `ProGramRun()`：

```
while (true)
{
    if (MainForm.EMGNum == 0 || Consts.G_Debug)
    {
        if (SafeSenser())
        {
            if (AutoHome)                       AxHomeMove();   // 所有轴的回原状态机
            if (AutoHome || AutoStart || TestMode1 || TestMode2) AxMove();  // 所有轴的运动状态机
            HomePro();                                           // 整机回原汇总
            AutoPro();                                           // 所有工站的 Run()
            Thread.Sleep(20);
        }
        else { AutoHome = false; AutoStart = false; Thread.Sleep(20); }
    }
    else { AutoHome = false; AutoStart = false; Thread.Sleep(20); }
    if (Consts.G_Debug) Thread.Sleep(50);
}
```

线程在 `PCMotion\Frm\MainForm.cs:136` 启动：`AutoR = new Thread(AutoRun.ProGramRun);`。

机制特征：

| 特征 | 现状 | 后果 |
|---|---|---|
| 并发模型 | 单线程顺序轮询全部工站 | 任一工站阻塞（`Thread.Sleep`、同步等 Task、同步网络调用）= **整线停摆** |
| 扫描周期 | `Thread.Sleep(20)` → 上限 50Hz，实际含执行时间更低 | 节拍受限，且周期抖动不可控 |
| 工站顺序 | 由反射枚举顺序决定（见 2.4） | **执行顺序不可见、不可控、可能随编译变化** |
| 时间预算 | 无 | 无法发现"某工站开始变慢" |
| 看门狗 | 无 | 卡在某一步只能靠人发现 |

### 2.2 工站推进：手写 `switch (RunStep)` + 硬编码数字

基类 `PCMotion\Action\ActionFunction.cs:11-41` 全部内容是：

```csharp
public partial class ActionFunction
{
    public int Step = 0;
    private MyTime Time1, Time2;
    public int RunStep = 0;
    public string ModuleDec;
    public void Init()      { ... }
    public void HomeReset() { ... }
    public void Now()       { Time1.Now(); }
    public bool Wait(int ms){ return Time1.Wait(ms); }
}
```

基类**没有任何状态语义**：没有"当前步骤是什么"、没有"进入这一步多久了"、没有"这一步允许停留多久"、
没有"这一步失败了怎么办"。每个工站自行发明约定：

- 回原步骤用 0~10，运行步骤用 100 以上 —— 这是**纯约定**，靠 `AutoRun.cs:816` `AllHomed()` 里
  `if (ActionList[i].RunStep < 100) return false;` 来依赖。任何一个工站把运行步骤编到 99 以下，
  整机就永远认为"没回原完"。
- 步骤号是裸整数，`05LCDBelt1.cs` 用了 0~300 共 21 个跳转点，`14OutBelt.cs` 用 0~310 共 22 个。
  新增一个步骤要人工挑一个不冲突的数字。

### 2.3 等待：直接读系统墙钟

`PCMotion\Classes\MyTime.cs:36-39`：

```csharp
public bool Wait(int msCount)
{
    return DateTime.Now.Subtract(DT).TotalMilliseconds < msCount;
}
```

`DateTime.Now` 硬编码，不可注入。后果：**任何依赖 `Wait()` 的工站逻辑都无法在测试中快进**，
一个 2000ms 的皮带传送等待在测试里就是真的 2000ms。15 个工站串起来跑一轮分钟级，
测试反馈循环慢到没人会跑。

### 2.4 注册：反射扫方法名，隐式契约

`PCMotion\自动AutoPro\AutoRun.cs:49-211` `Init()`：

```csharp
string NameSpace = "PCMotion.Auto";
MethodInfo[] _mtInfo = assembly.GetTypes()
    .Where(t => t.Namespace == NameSpace && t.IsClass)
    .SelectMany(t => t.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public))
    .ToArray();
// 按方法名挂载： "Init"→InitMethods, "HomeReset"→HomeInitMethods,
//              "Home"→HomeMethods, "Run"→RunMethods, "RunFst"→RunFstMethods
```

再扫字段：`_info[i].FieldType == typeof(Int32) || Int32[]` 且 `Name.Contains("Step")` → 收进 `StepList`；
字段类型为 `ActionFunction` / `ActionFunction[]` → 建实例并收进 `ActionList`，用 `[Description]` 生成
`ModuleDec`（`AutoRun.cs:107-142`、`174-209`）。

隐式契约清单：

1. 命名空间必须是 `PCMotion.Auto`；
2. 方法名必须是 `Init`/`HomeReset`/`Home`/`Run`/`RunFst` 之一，且是 **static**；
3. 方法签名必须无参无返回（`Invoke(null, null)`）；
4. 类必须是 `class`（不能是 struct/record）；
5. 想被 UI 显示进度，字段名必须**包含** `Step`；
6. 想被 UI 显示模块名，`ActionFunction` 字段必须带 `[Description]`。

**改任何一个名字，编译通过、运行静默失效。** 这是重写时最容易踩的坑。

另外 `RunFstMethods`（`AutoRun.cs:78-81`）被填充但**从未被调用** —— 死代码，但说明设计意图里曾有一个
"先执行"阶段。

### 2.5 工站间协调：两类握手混在同一个 IO 命名空间里

`PCMotion\UseDefine\Motion\INPUT.cs:42-59` 与 `OUTPUT.cs:42-59` 成对出现：

| 方向 | 输出点（本机写） | 输入点（本机读） | 对端 |
|---|---|---|---|
| 向上游要料 | `给上游流道1要料请求` | `上游流道1下料请求` | **外部上游设备** |
| 向下游出料 | `给下游流道1出料请求` | `下游流道1要料请求` | **外部下游设备** |
| NG 皮带 | `给下游NG出料请求` | `下游NG皮带要料请求` | 待确认（见下） |

即：`OUTPUT.给上游流道1要料请求` 是本机**告诉上游设备**"我要料"，
`INPUT.上游流道1下料请求` 是上游设备**告诉本机**"我要下料"。两者是同一段跨设备协议的两端。

**关键区分（P0 必须厘清）**：

- **跨设备握手**（上表）：本机与上下游设备之间，走 IO 位，协议内容在电气图纸里。
- **机内工站协调**：本机内部 15 个工站之间，靠传送带运行、气缸动作、料位传感器这类
  **物理过程**自然耦合 —— 上游把料放到皮带，下游读料位传感器。**没有显式握手信号。**

`02NGBelt.cs` 读 `上游NG皮带下料请求`、写 `给下游NG出料请求`，从命名看像跨设备，
但 NG 皮带的上游是本机的 `01Pick` 取料移栽。**这两点到底是机内还是跨设备，源码无法判定**，
必须对照电气图纸或实机点表。

后果：

- 若 `上游NG皮带下料请求` 是**机内**信号（01Pick 写、02NGBelt 读），则仿真必须建
  `OUTPUT→INPUT` 的内部接线映射，否则 01Pick 与 02NGBelt 永远握不上手；
- 若是**跨设备**信号，则仿真需要外部设备模拟器，且机内工站之间的协调完全依赖料位传感器与皮带时序，
  仿真必须准确建模"料在皮带上走多久"。

两种情况下仿真层的工作量差别很大，所以这是 P0 的第一优先级问题。

### 2.6 报警与停机：全局布尔汤

`AutoRun.cs:292-365` `ErrorShow(object errorObj, bool on = true)`：

```csharp
BuzzerStatus = true;
AutoHome = false;
AutoStart = false;
MainForm.Stop = true;
MainForm.StopTime.Now();
// 按 errorObj 的运行时类型分派报警码：
//   INPUT   → 1000 + 2*(int)Input + (on?0:1)
//   smname  → 2000 + (int)name      "扫码失败"
//   TCPName → 5000 + (int)name      "获取结果超时"
//   ErrCode → 3000 + (int)name
//   CCDItems→ 4000 + (int)name      "拍照失败"
//   string  → 0000
//   int     → 100+轴=回零启动失败 / 150+轴=回零超时 / 200+轴=原点无信号
//             / 250+轴=定位失败 / 300+轴=定位接触限位 / 10000+轴=轴报警
PauseStop();
```

问题：

1. **报警码由枚举序号算出**。`1000 + 2*(int)Input` 意味着往 `INPUT` 中间插一个枚举项，
   后面所有报警码全部平移，历史报警记录、MES 对照表、维修手册全部失效。
2. **停机状态散落在 7 个布尔量里**：`AutoHome`、`AutoStart`、`AutoHomeOK`、`TestMode1`、
   `TestMode2`、`MainForm.Stop`、`BtPause`，外加 `MainForm.EMGNum`。没有单一权威状态。
3. **从工站内部直接改全局状态**。`ErrorShow` 在扫描中途把 `AutoStart` 置 false，
   同一 tick 里排在后面的工站看到的已经是新状态 —— 行为依赖执行顺序。
4. `PauseStop()`（`AutoRun.cs:375-384`）遍历 `outputName`，把 `PauseStop` 标志为真的输出关掉。
   **这个"安全输出集"概念是好的**，但标志藏在参数表里，没有集中清单。

### 2.7 复位后从哪继续：隐式语义

`AutoRun.cs:239-252`：

```csharp
public static void Start()
{
    AutoStart = true;
    for (int i = 0; i < ActionList.Count; i++) ActionList[i].Now();  // 只重置计时基准
}
public static void Stop()
{
    AutoStart = false;
    AxiStepNumInit();   // 只清 MoveNum 重试计数
    PauseStop();
}
```

**`RunStep` 不被重置** —— 报警/暂停后重新启动，工站从**当前步骤**继续，只把 `Wait()` 的计时基准
重设。这是一条关键的运行语义，重写时必须显式保留并写进测试，否则会变成"每次启动都从头开始"，
在实机上表现为重复动作或撞机。

`HomeInit()`（`AutoRun.cs:254-272`）是另一条路径：`AutoHomeOK=false; AutoStart=false; AxiStepInit()`
（轴状态机 Step 归零）→ 每站 `Init()` + `HomeReset()` → 执行 `HomeInitMethods` → `ProductTestLog.FlushAll()`。

`HomePro()`（`AutoRun.cs:785-806`）：`AutoHome` 时调 `Home()`（所有 `Home` 方法），`AllHomed()` 通过则
`AutoHome=false; AutoHomeOK=true; MainForm.HomeOK=true`。

### 2.8 轴运动：又是两个手写状态机

- `PCMotion\Motion\AxMoveClass.cs`：`Move()` 的 `switch (Step)`，5 使能 → 15 下发绝对定位 →
  20 等状态 → 30 原点校验 → 40 `AxMoveDone` 判定，完成置 **88**，重试超 1 次置 250+轴报警。
  回原走 50~70，完成 **98** / 失败 **99**。
- `PCMotion\Motion\Axhome.cs`：`HomeMove()`，5 使能 → 7 关软限位 → 10 `AxHome` → 20 等完成
  （超 `DelayT` 置 **92**）→ 30 设编码器/指令位置 + 恢复软限位 → **98**。失败 **91**。

每根轴两个状态机实例（`DicAximove` / `DicAxihome`），在 `AutoRun.cs:225-238` 每个 tick 全量轮询。
轴级状态机和工站级状态机是两套互不相关的数字约定（88/98/99 vs 100+）。

### 2.9 硬件接口：定义了但没人用

`PCMotion\Motion\CardInterface.cs:9-73` 有完整的 `CardInterface` 接口（`AxMove`/`AxHome`/`InputSignal`/
`OutPut`/`AxMoveDone` 等 30+ 成员），但业务层几乎不通过它调用，而是直接
**`MotionMain.Motion.*` 静态调用 725 处**（`OutPut` 325、`InputSignal` 262、`OutPutSignal` 27、
`AxStop` 21、`AxGetPos` 20、`AxStatus` 19、`AxIO_Status` 11……）。

静态单例 + 具体类型，导致**没有任何替换点**：想让 IO 变成内存态，无处下手。

---

## 3. 机制缺陷汇总

| # | 缺陷 | 证据 | 重写必须解决 |
|---|---|---|---|
| M1 | 单线程无预算，一阻塞全停 | `AutoRun.cs:850-901` | 是 |
| M2 | 执行顺序由反射决定，不可见 | `AutoRun.cs:56-59` | 是 |
| M3 | 基类无状态语义，每站自造约定 | `ActionFunction.cs:11-41` | 是 |
| M4 | 墙钟硬编码，测试无法快进 | `MyTime.cs:36-39` | 是 |
| M5 | 反射注册，改名静默失效 | `AutoRun.cs:49-211` | 是 |
| M6 | 握手协议隐式在 IO 位名里 | `INPUT.cs:42-59` | 是 |
| M7 | 报警码由枚举序号算出 | `AutoRun.cs:299-363` | 是 |
| M8 | 停机状态散落 7 个布尔量 | 全文 | 是 |
| M9 | 工站内改全局状态，行为依赖顺序 | `AutoRun.cs:292-365` | 是 |
| M10 | 无步骤超时、无卡步检测 | 全文 | 是 |
| M11 | 硬件无替换点（静态单例） | 725 处 `MotionMain.Motion.*` | 是 |
| M12 | 复位语义隐式（从当前步继续） | `AutoRun.cs:239-252` | 保留但显式化 |
| M13 | 安全输出集散落在参数表 | `AutoRun.cs:375-384` | 是 |

---

## 4. 新机制设计

### 4.1 分层与依赖方向

```
PCMotion.UI (WinForms, net48)
      │  只调用 Core 的公开 API，不直接碰硬件
      ▼
PCMotion.Core (net48, 无 UI 依赖, 无硬件依赖)
      │  调度器 / 整机状态机 / 工站契约 / 报警中心 / 时钟 / 日志
      ▼
抽象接口层  IClock  IIoBus  IMotionSystem  IVisionSystem  IDeviceChannel
      ▲                                    ▲
      │                                    │
PCMotion.Simulation            PCMotion.Hardware.LS_EMC
(内存 IO + 接线表 + 虚拟时钟      (LTDMC / LS_EMC 适配)
 + 轴运动模型 + 脚本化视觉)
```

硬性约束（来自遗留依赖，不可动）：

- **必须 net48**：Cognex VisionPro v59.2 的 `Cognex.VisionPro.dll` 引用 `System.Windows.Forms` /
  `System.Design`，只支持 .NET Framework，没有升 .NET 8 的选项。
- **`yu.Infrastructure.dll` 无源码**：`Configini`/`SettingsBase`/`UIHeaderAsideMainFooterFrame`
  是黑盒。Core 层**不引用**它；UI 层是否继续用，另行决定。
- **`#if USE_MMI` 双协议**：新工程只保留一条路径（建议保留非 MMI 的 `MaterialDevice.CreateApkLcdClient`），
  具体取舍在迁移该工站时确认。

依赖方向铁律：**Core 不引用 Simulation，也不引用 Hardware，只引用抽象接口。** 由工程引用关系强制。

### 4.2 整机状态机

用单一权威状态取代 7 个布尔量：

```
  PowerOn ──► Idle ──► Homing ──► Ready ──► Running ◄──► Paused
                ▲        │          │         │
                │        │          │         │
                │        ▼          ▼         ▼
                └──── Faulted ◄─────┴─────────┘
                         │
                         ▼
                     EStopped  （急停，仅物理释放可离开，且须重新 Homing）
```

| 状态 | 进入条件 | 允许的转换 |
|---|---|---|
| `Idle` | 上电完成、硬件初始化成功 | → `Homing` |
| `Homing` | 操作员按"回原" | → `Ready`（全部工站回原完成）/ → `Idle`（安全门中断）/ → `Faulted` |
| `Ready` | 回原完成 | → `Running` / → `Homing` |
| `Running` | 操作员按"启动" | → `Paused` / → `Faulted` / → `EStopped` |
| `Paused` | 操作员按"暂停" | → `Running`（**从当前步继续**）/ → `Homing` / → `Faulted` |
| `Faulted` | 任一工站/轴/视觉报警 | → `Idle`（复位后需重新回原）/ → `EStopped` |
| `EStopped` | `INPUT.急停` 断开 | → 仅物理释放急停后可离开，且必须重新 `Homing` |

**与遗留的对应**：`AutoHome`→`Homing`，`AutoHomeOK`→`Ready`，`AutoStart`→`Running`，
`MainForm.Stop`/`BtPause`→`Paused`，`EMGNum`→`EStopped`，`ErrorShow` 的副作用→`Faulted`。

`TestMode1`/`TestMode2` 不进整机状态机 —— 它们是"调试单步"入口，作为 `Running` 的一个子模式标志
（`RunContext.TestMode`），避免污染主状态。

**安全门中断回原**：`Homing → Idle` 表达"回原被打断、退回未回原"。回原没有可续跑的中间态，
恢复只能是重头 `HomeReset`，所以不给 `Homing → Paused` —— `Paused` 的"恢复"语义是从当前步继续，
两者混在一起会让 `Resume` 对"回原被打断的站"做错事。

**四扇门都查，不是只查前门**。见风险 R11：遗留 `SafeSenser()` 的 `Consts.UseSafeDoor ||` 短路使
门检查从未生效，新系统恢复检查。

### 4.3 确定性 Tick 调度器

每个 tick 是**原子且可复现**的：

```
Tick N:
  1. clock.Sample()                     // 取本 tick 时间戳，全 tick 内恒定
  2. io.BeginSnapshot()                 // 锁存输入镜像
  3. safety.Evaluate()                  // 急停/安全门 → 可能直接转 EStopped
  4. phase.Evaluate()                   // 整机状态转换判定
  5. if (state == Homing || state == Running)
       foreach (station in Order)       // 固定声明顺序
         station.Tick(ctx)              // 必须快速返回，禁止阻塞
         recordElapsed(station)         // 超预算记警告
  6. axes.Poll()                        // 所有轴句柄推进
  7. io.Commit()                        // 提交输出镜像
  8. clock.Advance() / sleep 到下一 tick
```

**为什么快照 + 提交是对的**：遗留代码里上游写 OUTPUT、下游读 INPUT，读的是**卡上的输入寄存器**，
而输入寄存器要等卡的下一次 IO 刷新才反映输出 —— 也就是说遗留本来就有"一个扫描周期"的延迟。
快照+提交是**更忠实**的建模，不是行为变更。

**关键点**：

- **执行顺序显式**：`StationRegistry.All` 的声明顺序即执行顺序，一处可见。
- **禁止阻塞**：`StationContext` 只暴露非阻塞原语。工站拿不到 `Thread.Sleep`，拿不到 `Task.Wait()`，
  拿不到原始 `MotionMain`。**用 API 形状让阻塞写不出来**，而不是靠纪律。
- **预算监控**：每工站记录 `LastTickMs` / `MaxTickMs`（滑动窗口），超阈值记警告并上报 UI。
  这是发现"某工站开始变慢"的唯一手段。
- **执行门控**：只有 `Homing` 与 `Running` 推进工站，`Idle`/`Ready`/`Paused`/`Faulted` 一律停站。
  `Ready` 是"已回原、待启动"，`Paused` 是"人工暂停"，`Faulted` 是"等复位"——这几种状态下让工站
  继续跑，暂停和故障就只是界面上的装饰：门一开料照样流，屏幕却显示"已暂停"。
- **卡步检测**：若某工站 `Step` 连续 `N` 个 tick 未变化，且该步未声明"可无限等待"，
  记 `StationStuck` 警告（默认只告警不停机，阈值可配）。**计数只在"所有工站都真跑完"的 tick 累加**：
  急停、报警停机期间工站本就不跑、步骤号当然不变，若照样计数，任何一次十秒停机都会在下次启动
  瞬间喷出一批假的"卡在 step X"。去重按 `(站, 流道, step)`，不按带计数的消息文本。

### 4.4 工站契约

```csharp
public interface IStation
{
    StationId Id { get; }
    int Lane { get; }                     // 0 = 单实例站；1/2 = 双流道站
    string DisplayName { get; }           // 如 "1轨道LCD测试皮带1"

    void Init(StationContext ctx);        // 一次性初始化
    void HomeReset(StationContext ctx);   // 回原前复位到初始步
    void Tick(StationContext ctx);        // 每个 tick 调一次，必须快速返回
    void OnFault(StationContext ctx);     // 进入 Faulted 时调用：停轴、关输出
    void OnResume(StationContext ctx);    // 从 Paused 恢复时调用
}
```

**双流道如何建模**：遗留用 `ActionFunction[] Action = new ActionFunction[2]`，两条流道的步骤号
各自独立推进（`Action[0].RunStep` 与 `Action[1].RunStep` 可以差很多）。新设计**不为每条流道建独立
`IStation`**，而是让一个工站持有 `Lane` 数量的 `LaneState`（内含 `Step`、步骤计时、重试计数），
在 `Tick` 内**依次推进所有流道**：

```csharp
public sealed class LaneState
{
    public int Step;
    public long StepEnteredTick;
    public int RetryCount;
    // 遗留每站自造的 per-lane 字段（ProCode / Astatus / TestResult / CurrentTestNum ...）
    // 迁到各工站自己的子类里，不塞进 LaneState
}
```

理由：遗留的双流道逻辑本来就写在**同一个方法**里、共享同一批 IO 点（如
`MotionMain.Motion.OutPut(OUTPUT.LCD测试1_1光源开启 + 2 * i, false)` 用 `i` 偏移选流道），
拆成两个独立 `IStation` 会让"两条流道共享一个气缸"这类耦合无处安放。
保持"一个工站 = 一个文件 = 一个 `Tick`"与遗留 1:1 对应，迁移时最容易对照。

> **2026-12-06 补注**：工件本身由 `Core/Workpieces/WorkpieceTracker` 承载，`LaneState` 仍不含工件字段，
> 本条结论不变。跨工站流水的设计与契约见 `2026-12-06-cross-station-pipeline-design.md`。

`StationContext` 是工站**唯一**的能力入口：

```csharp
public sealed class StationContext
{
    public StationId Id { get; }
    public long TickCount { get; }
    public TimeSpan Now { get; }              // 来自 IClock，不是 DateTime.Now

    // IO（快照读 / 缓冲写）
    public bool In(INPUT point);
    public void Out(OUTPUT point, bool value);

    // 非阻塞等待（计时原语在 StepStationBase.StepElapsed，此处只提供条件等待）
    public bool WaitUntil(Func<bool> cond, int timeoutMs, out bool timedOut);

    // 轴（非阻塞）
    public void Move(AXIS axis, double pos, double rate = 1);
    public bool AxisDone(AXIS axis);
    public bool AxisFaulted(AXIS axis, out AxisFault fault);

    // 视觉 / 设备通道（异步发起 + 轮询完成，模式与遗留一致但类型化）
    public IVisionJob StartVision(CCDItems item, ...);
    public IDeviceJob StartDevice(string command, ...);

    // 报警（只登记，不直接改全局状态）
    public void RaiseAlarm(AlarmCode code, string message);

    // 日志
    public void Log(string message);
}
```

**步进机基类**（保留 `switch` 风格，但把约定显式化）：

```csharp
public abstract class StepStationBase : IStation
{
    protected LaneState[] Lanes;              // 长度 = 该站流道数
    private int[] _lastStep;

    void IStation.Tick(StationContext ctx)
    {
        for (int i = 0; i < Lanes.Length; i++)
        {
            if (Lanes[i].Step != _lastStep[i])
            {
                Lanes[i].StepEnteredTick = ctx.TickCount;
                _lastStep[i] = Lanes[i].Step;
            }
        }
        OnTick(ctx);
    }

    protected abstract void OnTick(StationContext ctx);

    protected bool StepElapsed(StationContext ctx, int lane, int ms)   // 本步停留时长（tick 换算）
        => ctx.TickCount - Lanes[lane].StepEnteredTick >= ctx.TicksFor(ms);

    protected void Goto(int lane, int step) => Lanes[lane].Step = step;
}
```

`TicksFor(ms)` 由调度器按 tick 周期换算（50Hz 下 2000ms = 100 tick），仿真倍速时自动缩短。
**步骤计时不再读墙钟**，这是 M4 的解法。

**为什么保留 `switch` 而不是上 DSL/async**：

1. 迁移是 1 人做 15 个工站。`switch` 与遗留 1:1 对应，可以逐 case 对照 diff，错漏可发现；
2. 真实工艺里有大量"遍历 2 条流道 × 检查若干条件"的嵌套分支，声明式 DSL 会变成逃生舱满地的伪抽象；
3. `async/await` 会引入真正的并发，破坏确定性，仿真和回放立刻失效。

**改进的是框架，不是写法**：每站把裸数字换成 `enum Steps : int`（机械、可审、可 diff），
基类补上步骤计时/超时/跳转追踪。

> 落地状态（2026-12-05）：已实现。`StepStationBase.RecentTransitions(lane)` 返回该流道最近
> `TransitionCapacity`（8）次跳转，每条含 `From`/`To`/`AtTick`/`ElapsedTicks`；`Goto` 与
> 子类直接写 `Lanes[i].Step` 两条路径都会记录，`HomeReset` 清空。`DummyStation` 的步骤号已改为
> `enum Steps : int`，并有重复值测试兜底。
> **不改为状态机**：工站步骤跳转是工艺表达（重试回跳、跨段跳转都合法），转换表会退化成随时要破例的约束；
> 整机层的 `MachinePhaseMachine` 才是需要"非法转换必须被拒绝"的地方，它已经是转换表状态机。

### 4.5 时钟与等待

```csharp
public interface IClock
{
    TimeSpan Now { get; }        // 单调递增，从进程启动起算，不受系统时间调整影响
    void Advance(TimeSpan delta); // 仅仿真实现会真正推进
}
```

- 真实实现：`Stopwatch` 驱动，`Advance` 为空操作。
- 仿真实现：虚拟时钟，支持 `SpeedFactor`（如 100×）与 `FastForwardToNextDeadline()`，
  让 2000ms 的皮带传送在测试里瞬间完成。
- **`DateTime.Now` 在 Core 层禁用**（用架构测试断言：Core 程序集内不得出现 `DateTime.Now`）。
  遗留的 `Action[i].Wait(2000)` 语义等价于 `StepElapsed(ctx, 2000)`。

### 4.6 IO 总线与接线映射

```csharp
public interface IIoBus
{
    void BeginSnapshot();                  // 锁存输入
    bool Read(INPUT point);
    void Write(OUTPUT point, bool value);
    void Commit();                         // 提交输出
    bool ReadRaw(ushort index);            // 兼容遗留 InputSignal(ushort,ushort)
}
```

仿真实现持有三张表：

1. **输入镜像**（180 点）、**输出镜像**（108 点）；
2. **接线映射** `WiringMap`：`OUTPUT.x → INPUT.y`，模拟电气柜里的实际接线（见 2.5 未决问题）；
3. **脚本场景**：按 tick 或按条件注入输入变化（模拟物料到位、传感器触发）。

`WiringMap` 是**独立配置文件**，不是代码。理由：它是电气事实，不是软件设计，必须能对照图纸核对和修改。

**握手登记表**（新增，解决 M6）：

```csharp
public enum PeerKind { InternalStation, ExternalUpstream, ExternalDownstream }

public static class Handshakes
{
    public static readonly Handshake[] All =
    {
        new("流道1要料", Request: OUTPUT.给上游流道1要料请求, Ack: INPUT.上游流道1下料请求,
            Peer: PeerKind.ExternalUpstream),
        new("流道1出料", Request: OUTPUT.给下游流道1出料请求, Ack: INPUT.下游流道1要料请求,
            Peer: PeerKind.ExternalDownstream),
        // NG 皮带两端：PeerKind 待 P0 对照图纸确认
    };
}
```

这张表让"谁等谁"变成可读的单一事实来源，也是仿真接线表的校验依据（表里出现的点必须在接线表里有对应）。
`PeerKind` 决定仿真时由谁驱动对端：`InternalStation` 由本机工站驱动，
`External*` 由外部设备模拟器驱动。

### 4.7 运动系统抽象

```csharp
public interface IMotionSystem
{
    void Enable(AXIS axis);
    bool IsEnabled(AXIS axis);
    void MoveAbsolute(AXIS axis, double pos, double rate = 1);
    bool IsMoveDone(AXIS axis);
    bool IsMoveFaulted(AXIS axis, out AxisFault fault);   // 含限位/报警区分
    void Stop(AXIS axis);
    void EmergencyStop();
    void StartHome(AXIS axis, int timeoutMs);
    bool IsHomeDone(AXIS axis);
    double GetPosition(AXIS axis);
    void SetSoftLimit(AXIS axis, bool enable);
    void ClearAlarm(AXIS axis);
}
```

`AxisFault` 是枚举（`None`/`HomeStartFailed`/`HomeTimeout`/`HomeSensorMissing`/`PositionFailed`/
`LimitHit`/`DriveAlarm`），取代 `100+轴`/`150+轴`/`250+轴` 这类算术编码。

轴回原序列（三段 `AxHome1(axis, 0/1/2)`）保留在**硬件适配层内部**，不再暴露给工站 ——
工站只说"回原这根轴，超时 30 秒"。这解决了 2.8 里"两套数字约定互不相关"的问题。

### 4.8 报警与停机

```csharp
public readonly struct AlarmCode
{
    public int Value { get; }             // 稳定编号，写死在表里
    public AlarmCategory Category { get; }
    public string Text { get; }
}

public static class AlarmCatalog          // 显式表，取代算术编码
{
    // 编号来源：P0 阶段用遗留算术规则跑一遍，把结果冻结成常量表。
    // 冻结后不再随枚举变化，这是与遗留历史记录/MES 对照的前提（B10）。
    // 分段沿用遗留：1000~1999 IO 感应   2000~2999 扫码   3000~3999 业务错误码
    //             4000~4999 视觉拍照   5000~5999 通讯超时
    // 轴类报警（遗留用 100+轴 / 150+轴 / 250+轴 / 300+轴 / 10000+轴）迁到 6000 段，
    // 按 AxisFault 枚举逐项登记，不再依赖轴序号算术。
    public static readonly AlarmCode PickSensorFail = new(1002, AlarmCategory.Io, "取料感应失败");
    public static readonly AlarmCode PickSensorStillOn = new(1003, AlarmCategory.Io, "取料感应仍存在");
    // ...
    public static readonly AlarmCode AxisHomeStartFailed = new(6001, AlarmCategory.Axis, "回零启动失败");
    public static readonly AlarmCode AxisHomeTimeout = new(6002, AlarmCategory.Axis, "回零超时");
    public static readonly AlarmCode AxisHomeSensorMissing = new(6003, AlarmCategory.Axis, "回零结束检测到原点感应器无信号");
    public static readonly AlarmCode AxisPositionFailed = new(6004, AlarmCategory.Axis, "定位失败");
    public static readonly AlarmCode AxisLimitHit = new(6005, AlarmCategory.Axis, "定位接触到限位传感器");
    public static readonly AlarmCode AxisDriveAlarm = new(6006, AlarmCategory.Axis, "轴驱动报警");
}
```

**轴类报警编号变更说明**：遗留用 `250 + (int)axis` 表示"定位失败"，轴号直接进报警码。
新版改为 `6004` + 轴号作为附加字段（`AlarmRecord.Axis`），报警码本身稳定。
这会**改变 MES/SCADA 上报的数值**，需要与产线负责人确认是否可接受；若不可接受，
则在 `AlarmRecord` 里同时保留 `LegacyCode` 字段供上报使用。这是 P0 需确认的事项之一。

报警生命周期：

```
工站 ctx.RaiseAlarm(code, msg)
      │
      ▼
AlarmCenter 记录（时间/工站/步骤/码/文本/上下文快照）
      │
      ▼
本 tick 结束 → 整机转 Faulted
      │
      ├─► 所有工站 OnFault()：停轴、关安全输出
      ├─► BuzzerOn、UI 弹窗、写报警日志、上报 SCADA
      └─► 记录故障现场：所有工站 Step、所有轴位置、全部输入镜像
```

**故障现场快照**是新增能力，也是最大的运维收益：现在出问题只能看日志里的一句话，
新版能看到"报警那一刻每个工站停在第几步、每根轴在哪、每个传感器什么状态"。

**安全输出集**集中声明（解决 M13）：

```csharp
public static class SafeOutputs
{
    public static readonly OUTPUT[] All = { OUTPUT.NG皮带启动, OUTPUT.LCD测试1_1光源开启, /* ... */ };
}
```

`PauseStop()` 等价物变成 `SafeOutputs.TurnOffAll(io)`，在进入 `Paused`/`Faulted`/`EStopped` 时调用。
集中一处，可审。

### 4.9 显式注册与执行顺序

```csharp
public static class StationRegistry
{
    // 声明顺序 = 执行顺序。与遗留反射枚举顺序必须一致。
    // lanes 来自遗留字段声明：01Pick / 02NGBelt 是单个 ActionFunction，
    // 其余 12 站是 new ActionFunction[Consts.BletNum]（BletNum = 2）。
    // 因此遗留 ActionList 实际有 2 + 12*2 = 26 个实例，AllHomed() 检查的是这 26 个。
    public static readonly StationDescriptor[] All =
    {
        new(StationId.Pick,      "取料移栽",         lanes: 1),
        new(StationId.NgBelt,    "NG皮带",           lanes: 1),
        new(StationId.InBelt,    "进料皮带",         lanes: 2),
        new(StationId.CodeBelt,  "扫码皮带",         lanes: 2),
        new(StationId.LcdBelt1,  "LCD测试皮带1",     lanes: 2),
        new(StationId.LcdBelt2,  "LCD测试皮带2",     lanes: 2),
        new(StationId.BlackBelt, "黑卡测试皮带",     lanes: 2),
        new(StationId.BlackBuf,  "黑卡测试皮带缓存", lanes: 2),
        new(StationId.CamBelt,   "Cam测试皮带",      lanes: 2),
        new(StationId.CamBuf,    "Cam测试皮带缓存",  lanes: 2),
        new(StationId.LightBelt, "白卡测试皮带",     lanes: 2),
        new(StationId.LightBuf,  "白卡测试皮带缓存", lanes: 2),
        new(StationId.OutBelt,   "出料皮带",         lanes: 2),
        new(StationId.AdbInit,   "ADB初始化",        lanes: 2),
    };
}
```

**流道数与模块名**（遗留 `AutoRun.cs:202-208` 对 public 数组字段生成 `$"{(j+1)}轨道{名称}"`）：
`1轨道进料皮带`、`2轨道进料皮带`、`1轨道LCD测试皮带1`、`2轨道LCD测试皮带1`……共 24 个双流道实例，
加上 `取料移栽`、`NG皮带` 两个单实例，合计 26 个 `ActionFunction`。

**P0 必须做的一件事**：在遗留程序里加一行诊断日志，把 `assembly.GetTypes()` 实际返回的
`PCMotion.Auto` 类型顺序、以及 `ActionList` 的实际索引顺序打印出来，作为新注册表的权威依据。
**不能靠阅读源码猜顺序** —— 反射枚举顺序是元数据顺序，与文件名排序无关。

### 4.10 仿真层

仿真层是**一等公民**，不是测试替身。它必须能表达：

| 仿真能力 | 用途 |
|---|---|
| 虚拟时钟 + 倍速 + 快进到下一 deadline | 让分钟级流程秒级跑完 |
| 内存 IO 镜像 + 接线表 | 让工站间握手自然成立 |
| 轴运动模型（匀速 + 加减速 + 到位判定） | 让 `AxisDone` 在合理 tick 后为真 |
| 视觉脚本（按调用序号返回预设结果/耗时/失败） | 让检测分支可测 |
| 设备通道脚本（ADB/MMI 返回预设屏幕、超时） | 让设备交互可测 |
| 故障注入（指定 tick 让某传感器变 false / 某轴报警） | 让故障路径可测 |
| 场景回放（记录每 tick 的输入镜像与工站步骤，可重跑） | 定位"那次异常到底怎么发生的" |

**回放格式**：每 tick 一行 JSON Lines，含 `tick`、`now`、`stationSteps[]`、`inputs[]`、
`outputs[]`、`alarms[]`。这个格式同时是调试工具和回归测试的黄金样本。

### 4.11 日志与可观测性

- 结构化日志，字段固定：`time`、`level`、`station`、`step`、`event`、`message`、`context`。
- 保留遗留的文本日志格式（`Runlog`/`Param`/`Alarm`/`MesRunlog` 分目录按日期），
  因为现场维修人员已经习惯 —— 但底层改为结构化写入 + 文本格式化输出。
- **步骤轨迹**：可选开启"每 tick 记录所有工站 Step"，用于事后分析节拍与卡步。默认关闭（量大）。

---

## 5. 必须保留的行为语义

这些是遗留软件的**运行语义**，重写时若改变会造成实机事故。每一条都要有对应测试。

| # | 语义 | 遗留证据 | 测试 |
|---|---|---|---|
| B1 | 暂停/报警后恢复，工站**从当前步继续**，不重头开始 | `AutoRun.cs:239-252`（`RunStep` 不重置） | 仿真：跑到某步→Faulted→复位→Running，断言 Step 未归零 |
| B2 | 恢复时 `Wait()` 计时基准重设 | `Start()` 里 `ActionList[i].Now()` | 断言等待重新计满 |
| B3 | 回原完成后才允许运行 | `AutoRun.cs:835-841`（`AutoPro` 判 `AutoHomeOK`） | 断言 `Ready` 前 `Tick` 不被调用 |
| B4 | 全部工站 `RunStep >= 100` 才算回原完成 | `AutoRun.cs:816-834` | 新设计改为显式 `HomeDone` 标志，但**判定时机必须一致** |
| B5 | 安全门打开 → 停机且**不弹报警框**，只记日志 | `MainForm.cs` `SafeSenser()` | 断言日志有、AlarmCenter 无 |
| B6 | 急停 → `EMG_Stop()` + 弹窗，且不可软件复位 | `MainForm.cs` `EMG()` | 断言 `EStopped` 只能由物理释放离开 |
| B7 | 报警时按 `PauseStop` 标志关闭安全输出 | `AutoRun.cs:375-384` | 断言 `SafeOutputs` 全部为 false |
| B8 | 轴定位失败重试 1 次后才报警 | `AxMoveClass.cs:142-156`（`MoveNum > 1`） | 断言第二次失败才 `RaiseAlarm` |
| B9 | 轴回原超时用参数表里的 `HomeTime` | `Axhome.cs:84`（`DelayT`） | 断言超时阈值来自配置 |
| B10 | 非轴类报警码数值与遗留一致（便于对照历史记录/MES）；轴类改用稳定码 + `LegacyCode` 字段 | `AutoRun.cs:299-363` | 断言码表与遗留算出的值逐项相等（轴类断言 `LegacyCode` 相等） |

B10 是**必须逐项核对**的：把遗留的算术规则跑一遍生成完整码表，作为新 `AlarmCatalog` 的验收基准。

---

## 6. 明确不做（YAGNI）

| 不做 | 理由 |
|---|---|
| 升级到 .NET 8 / 跨平台 | Cognex VisionPro v59.2 只支持 .NET Framework，无选项 |
| 引入 DI 容器（Autofac 等） | 1 人项目，构造器注入 + 一个组合根足够，容器只增加间接层 |
| `async/await` 贯穿工站 | 引入真并发，破坏确定性与回放 |
| 声明式流程 DSL | 真实工艺分支复杂，DSL 会变成逃生舱满地的伪抽象 |
| 工站内多线程 | 单线程确定性扫描已足够（15 站 × 50Hz），并发收益远小于调试成本 |
| 重写 UI 框架 | UI 与机制解耦后可延后；先冻结现有 UI 功能清单，机制稳定后再动 |
| 替换 `yu.Infrastructure.dll` | 无源码，替换成本远大于收益；Core 层不引用它即可 |
| 状态机代码生成器 | 15 个工站手写 enum + switch 的成本低于维护生成器 |

---

## 7. 风险与未决问题

| # | 问题 | 影响 | 处理 |
|---|---|---|---|
| R1 | **NG 皮带两端是机内还是跨设备未知**（见 2.5） | 决定仿真层要不要建内部接线映射，工作量差别大 | P0 对照电气图纸 / 实机点表确认；无图纸则列为切换前必验项 |
| R2 | **反射执行顺序未知** | 新注册表顺序错 → 行为改变 | P0 在遗留程序里打印实际顺序 |
| R3 | 遗留 `INPUT`/`OUTPUT` 枚举共 288 项，语义靠中文名 | 点表错一个位，报警或动作错位 | P0 生成完整点表，人工核对中文名与位号 |
| R4 | `#if USE_MMI` 双协议路径 | 选错路径导致设备交互全错 | 迁移 ADB/LCD 相关工站时确认实机走哪条 |
| R5 | 无实机，仿真通过 ≠ 实机通过 | 切换风险 | 计划里按"有残余风险"设计：并行干跑、分阶段切换、明确回退点 |
| R6 | `Status` 枚举在 14 个工站各定义一份 | 迁移时误以为语义相同 | 抽取器显式列出每站差异，逐个确认 |
| R7 | 遗留 `StepList`（字段名含 "Step"）供 UI 显示进度 | 新 UI 需要等价信息 | 新设计用 `StationRegistry` + `LaneState.Step` 显式提供，无需反射 |
| R8 | 轴参数表 `Dic_AxisParams[axis]` 含 `HomeTime`/`RunZeroCheckHomeSensor`/`CNName` | 配置缺失导致回原失败 | 参数表纳入 P0 抽取范围 |
| R9 | 轴类报警码从 `250+轴` 改为 `6004`+轴字段 | 可能影响 MES/SCADA 侧解析 | P0 与产线负责人确认；不可接受则在 `AlarmRecord.LegacyCode` 保留旧值 |
| R10 | **安全输出清单缺依据**。`OUTPUT` 共 108 项，其中气缸 128 处引用、流道/皮带转动电机 28 个、检测与照明光源 10 个；当前 `SafeOutputs.All` 只列 4 项。遗留 `PauseStop()`（`PCMotion\自动AutoPro\AutoRun.cs:375-384`）按 `OutputParamsList[i].PauseStop` 标志筛选，而该标志默认 `false`（`PCMotion\Motion\IOClass.cs:39`）、加载逻辑也不从文件反序列化它，所以**遗留现场实际是"急停只停轴、一路输出都不关"** | 急停/开门时气缸保持带电、皮带继续转，人工清理有夹伤风险；但"全关"未必对——单控电磁阀断电泄压复位、双控电磁阀断电保持原位，哪一种是安全态取决于机械设计 | P0 对照电气图纸逐点判定气缸阀型与安全态，把确认后的清单写进配置；在此之前清单只作"已知必须断电"的最小集，不宣称为完整安全集 |
| R11 | **安全门检查在遗留里从未生效**。`SafeSenser()` 写作 `return Consts.UseSafeDoor || (前 && 后 && 右 && 左)`，而 `PCMotion\UseDefine\Consts.cs` 的 `UseSafeDoor` 是 `public static readonly bool UseSafeDoor = true;`，短路后**整句恒为 true**，四扇门一扇都没查过 | 新系统恢复四扇门检查，等于现场行为变严：调试开盖观察会被停机。这不是回归，是修复，但必须让现场知道 | P0 与产线确认 `UseSafeDoor` 的原始意图（是"屏蔽门检查"还是命名写反），并在首次上机前告知操作员行为变化 |
| R12 | **轴定位失败"重试一次"未在框架层实现**。遗留 `AxMoveClass.cs` case 40 用 `MoveNum++`、`MoveNum > 1` 才报警，重试是轴级通用行为；新系统 `IMotionSystem` 只报故障，`LaneState.RetryCount` 留给工站 | 14 个工站各写一遍重试会产生 14 套 bug；重试前是否 `ClearAlarm`、间隔多少、失败后是否回原都依赖真机驱动 | 接真机时在驱动实现或运动层统一加，语义先定在 spec |
| R13 | **`WiringMap` 目前是代码内硬编码而非独立配置文件**。spec §4.6 要求接线表独立成配置（它是电气事实不是软件设计），实现成了 `Simulation` 里的代码结构，且当前场景用的是空表 | 接线表与电气图纸对不上时只能改代码重新编译；`Commit` 会覆盖被接线的输入点，脚本注入该点会被静默吞掉 | 接真机前把接线表外置成文件，并在 `ScenarioRunner.Build` 校验：目标点必须属外部设备输入、同一输入不得被多条 link 指向 |

---

## 8. 验收标准

机制阶段（不含工站业务）完成的判定：

1. **可构建**：`PCMotion.Core`、`PCMotion.Simulation`、`PCMotion.Core.Tests` 三个工程编译通过，
   且 `PCMotion.Core` 不引用 WinForms、不引用 Cognex、不引用 `yu.Infrastructure`、不出现 `DateTime.Now`。
2. **可测试**：**165 个单元测试**覆盖 tick 调度、状态机转换、报警生命周期、时钟快进、
   IO 快照/提交、轴运动模型、视觉与设备通道、工站契约、安全评估、回放录制与比对、端到端场景。
   每条测试都做过变异验证（改掉被测代码后该测试必须变红）。
3. **可跑通**：一个仿真场景驱动整机走完
   `Idle → Homing → Ready → Running → Faulted → Idle → Homing → Ready → Running → Paused → Running`，
   全程虚拟时钟 < 1 秒完成。
4. **可复现**：同一场景回放两次，逐 tick 的 `stationSteps`/`inputs`/`outputs` 完全一致。
5. **可定位**：故障注入后，报警记录含工站 ID、流道号、步骤号、全部轴位置、全部输入镜像。
6. **可对照**：`AlarmCatalog` 与遗留算术规则生成的码表逐项相等（B10）。
7. **可扩展**：新增一个假工站（只做 `In→Out→等待` 三步）只需新建一个文件 + 在
   `StationRegistry.All` 加一行，无需改调度器、无需改反射逻辑。

---

## 9. 与后续工作的接口

本设计只定义机制。机制定型后：

- 每个工站按 `IStation` 实现，工站内部设计（步骤划分、判据、节拍）单独评审；
- 工站迁移顺序由 `StationRegistry` 与跨模块引用数共同决定，不要求按本文件顺序；
- UI 重建在机制稳定后另行设计，届时以 `StationRegistry` + 结构化日志为数据源；
- **单站空转调试路径**（让某一站脱离上下游单独跑、上下游用假工站补位）机制阶段没做。
  验收阶段用 `DummyStation` 补位已能跑通整机，但逐站调试还要一个"只装这一站 + 假站占位"的组装入口，
  接第一个真实工站时一并做。

---

## 附：遗留关键文件索引

| 文件 | 行数 | 作用 |
|---|---|---|
| `PCMotion\自动AutoPro\AutoRun.cs` | 1387 | 调度循环、反射注册、报警、MES/SCADA |
| `PCMotion\Action\ActionFunction.cs` | 38 | 工站基类（几乎为空） |
| `PCMotion\Classes\MyTime.cs` | 41 | 墙钟等待 |
| `PCMotion\Motion\AxMoveClass.cs` | 227 | 轴定位状态机 |
| `PCMotion\Motion\Axhome.cs` | 108 | 轴回原状态机 |
| `PCMotion\Motion\CardInterface.cs` | 73 | 硬件接口（定义了但基本未用） |
| `PCMotion\UseDefine\Motion\INPUT.cs` | ~180 项 | 输入点表 + 握手请求位 |
| `PCMotion\UseDefine\Motion\OUTPUT.cs` | ~108 项 | 输出点表 |
| `PCMotion\Frm\MainForm.cs` | — | 线程启动、急停、安全门、硬件初始化 |
| `PCMotion\自动AutoPro\01Pick.cs` ~ `15ADBInit.cs` | 253~743 | 15 个工站 |
