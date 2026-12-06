# 详细设计文档（UML 版）

本目录是 MotionSimulator 的详细设计说明书，以 UML 静态结构（类图）与动态行为（时序图、状态机）为骨架，
逐一给出接口契约。所有签名、约束与不变式均取自仓库当前源码。

## 产物

| 文件 | 说明 |
|---|---|
| `MotionSimulator-详细设计-UML版.html` | 自包含单文件（内联 SVG，无外部依赖），可直接用浏览器打开、Ctrl+P 打印 |
| `MotionSimulator-详细设计-UML版.pdf` | A4 成品，77 页，其中 7 页横版用于宽图 |

## 结构

正文共 8 章：

1. 设计总览与分层架构（工程分层、依赖方向、包结构、六条硬约束）
2. 静态结构：类图（核心全景、工站层、工件与流水、硬件抽象、整机与报警）
3. 接口说明（`IStation`、`StationContext`、`StepStationBase`、硬件五接口、工件与追踪、整机与报警）
4. 动态行为：时序图（单 tick、回原、启动/暂停/恢复、报警停机、急停、安全门、跨站移交、录制回放）
5. 状态机（整机相位、转换表与拒绝语义、流道步骤生命周期、轴运动状态）
6. 行为契约与设计决策（B1–B20 契约矩阵、关键决策与理由、设计稿与实现的偏差）
7. 已知缺口与演进路线
8. 附录（公开类型索引、测试与契约映射）

## 修改与重建

文档源码是 `src/` 下的 HTML 片段，图表用 mermaid 内嵌在
`<script type="text/plain" class="mmd-src" id="dX-Y">` 中，正文通过
`<div class="mmd-host" data-src="dX-Y">` 挂载。

**注意**：mermaid 源码必须放在 `script[type="text/plain"]` 里。直接写在 HTML 的 `<div>` 中，
`<<interface>>` 这类尖括号会被 HTML 解析器吃掉，导致渲染报 `Syntax error in text`。

改完后重建：

```bash
python docs/uml/tools/build.py          # 生成 HTML + PDF
python docs/uml/tools/build.py --html   # 只生成 HTML（快）
```

脚本会：拼装 `src/*.html` → 用无头 Chrome 跑 mermaid 渲染成内联 SVG → 剥离运行时得到自包含 HTML
→ 再打印 PDF。首次运行会下载 `mermaid@10.9.1`（3.3 MB，已被 `.gitignore` 忽略）。

依赖仅 Chrome 或 Edge（脚本自动探测常见安装路径）。

## 排版约定

- 竖版页可用区约 724×940 px，横版约 1032×560 px（已扣除图注与内边距）。
- 构建脚本按「缩放比择优」给每张图加 `land` 类：横版缩放更优时整页转横版。
  判定不合身时会退回「图注独占一页」或「图前空白页」，改动图的尺寸后应重新核对 PDF 是否有空白页：

```bash
python -X utf8 -c "from pypdf import PdfReader; r=PdfReader('docs/uml/MotionSimulator-详细设计-UML版.pdf'); print(len(r.pages), [i+1 for i,p in enumerate(r.pages) if len((p.extract_text() or '').strip())<30])"
```

输出应无空白页。

- 图中文字 14px 基准；单图在 PDF 里的最小缩放不宜低于 0.38，低于该值时考虑精简参与者、
  Note 或改用 `flowchart TB` 分组布局（时序图可用 `sequence.wrap=true` 自动折行）。
