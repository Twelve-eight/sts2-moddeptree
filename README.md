# ModDepTree / Mod 依赖树（Slay the Spire 2）

《杀戮尖塔 2》（Slay the Spire 2）独立游戏内 **Mod 依赖树可视化查看器（默认思维导图画布 + 树形列表双视图）与主菜单右下角 `gameplay=1` 统计及增强悬浮名单** 模组。零外部 Mod 依赖（无需 BaseLib、无需 `.pck`），纯展示诊断向（`affects_gameplay: false`），不修改任何游戏玩法、卡池或存档。

> **English**: Zero-dependency, read-only (`affects_gameplay: false`) Mod Dependency Tree visualizer and main-menu `gameplay=1` summary overlay for Slay the Spire 2. Features an interactive pan/zoom mind-map dependency canvas with upstream/downstream chain spotlighting, static PE `AssemblyRefs` implicit-dependency scanning, full Tarjan cycle/conflict diagnostics across all discovered mods (including disabled, duplicate, and failed ones), and clean version-prefix deduplication.

- **Current Version**: `1.1.0`（适配 Slay the Spire 2 **`v0.115.0`**；`min_game_version: 0.115.0`）
- **Runtime Dependencies**: 无（`dependencies: []`，PE `AssemblyRefs` 仅含 `0Harmony` / `GodotSharp` / `sts2` / `.NET 9` BCL）
- **Gameplay Impact**: `affects_gameplay: false`（纯 UI 诊断辅助，零存档改动）

---

## 核心功能 / Features

### 1. 默认思维导图式可视化依赖树画布（`v1.1.0`）
- **分层贝塞尔导图与零重叠布局**：打开面板默认进入 **「导图树 (Mind Map)」** 视图，自动将存在依赖关联的 Mod 按拓扑层级从左至右排布为原生风格节点卡片，采用抗锯齿三阶贝塞尔曲线与返边拱形弧线连接；内置重心法交叉最小化、父子节点垂直居中平衡与保序间距求解器，**严格保证全画布卡片零重叠**，扇出/扇入关系胶囊标签自动错位防遮挡。
- **平移、光标中心缩放与一键适配**：支持鼠标**拖拽空白处（或中键拖拽）平移画布**、**以鼠标光标为中心的滚轮缩放**（`28% ~ 185%`），以及工具栏 **`−` / `适配全树 (Fit Tree)` / `+`** 快捷控制。
- **单击聚光高亮上下游链 & 双击居中**：
  - **单击任意卡片**：立即聚光点亮该 Mod 的**完整上游前置链与下游被依赖链**，关联卡片右上角自动标注 **`前置库 (DEP)`** / **`依赖者 (USER)`** 角色微徽章，无关节点与连线自动柔化降暗；点击画布空白处即可恢复全树高亮。
  - **双击任意卡片**：自动平滑调整至可读缩放比例并将该节点居中。
- **流向切换、独立项开关与列表双视图**：
  - **方向切换**：一键切换 **`基座 → 上层 (Lib → Mods)`**（默认，从基础前置库向右展开上层 Mod）与 **`Mod → 前置 (Mod → Deps)`**（从 Mod 向右展开其所需依赖）。
  - **含独立项开关**：一键切换 **`含独立项 ✓ (Standalone ✓)`**（在依赖树下方以整洁网格归组无任何依赖关系的独立 Mod）与 **`仅依赖树 (Trees Only)`**（隐藏独立 Mod，专注排查复杂依赖链）。
  - **列表视图与详情栏折叠**：右上角随时切换 **`导图树` / `列表`**（经典 `├─` / `└─` 多级可展开树形列表，支持 `全部展开` / `全部折叠`）以及 **`收起详情` / `展开详情`**。
- **`vv` 版本号前缀去重修复**：统一规范化清单中的 `1.4.5`、`v1.4.5`、`V0.3.2`、`vv3.4.10` 等版本号写法，彻底消除卡片徽章、连线标签与列表中的 `vv` 重复前缀。

### 2. 全量 Mod 发现、静态 PE 隐式依赖扫描与图谱诊断
- **覆盖全部已发现 Mod（含未启用 / 重复禁用 / 加载失败 / 仅磁盘发现）**：汇总引擎 `ModManager.Mods` 全状态记录（`Loaded` / `Disabled` / `DisabledDuplicate` / `Failed` / `AddedAtRuntime` / `None`），并辅以本地 `mods/` 目录兜底扫描恢复 JSON 语法损坏或漏写 `id` 的异常清单（自动忽略本地化 JSON 与 `package.json`）。
- **Manifest 声明 + 静态 PE `AssemblyRefs` 双轨核验**：
  - 解析 `dependencies`（兼容标准对象、旧式字符串及 `optional_dependencies`），严格对齐宿主 `ModManager` 的**大小写敏感（`Ordinal`）** ID 匹配规则。
  - 基于 `System.Reflection.Metadata.PEReader` 静态读取 `.dll` 与 `extra_dlls` 的 `AssemblyReferences`（**全程绝不加载未启用或损坏的 DLL**），静/动态双层过滤游戏随附程序集（`sts2` / `GodotSharp` / `0Harmony` / `Steamworks.NET` / `SmartFormat` / `Sentry` / `Vortice` / `SharpGen` 等）并在平铺共享目录中隔离各自 DLL，精准标出「DLL 实际引用但未写入 manifest `dependencies`」的隐式依赖隐患。
- **全维度故障定位与一键导出**：支持 Tarjan 强连通分量（SCC）循环依赖检测（覆盖重叠多环与自环）、缺失前置占位节点提示（可选未装依赖独立柔和标记，不误报红警）、前置未启用/失败、`min_version` 版本过低、ID 大小写不符、传递链风险与反向依赖（「被谁依赖」）。
- **四组筛选与上下文保留搜索**：提供 **全部 / 影响游戏 / 未启用与异常 / 缺失与冲突** 筛选标签与实时搜索（按名称、ID、作者、依赖项或 DLL 引用检索时，导图自动保留命中节点的上下游关联链路）；右侧详情栏提供上下游快捷跳转按钮，并支持一键 **`复制当前诊断`** 或 **`复制完整报告`** 到剪贴板。

### 3. 主菜单右下角 `gameplay=1` 统计与增强悬浮名单
- 在主菜单右下角原生“已加载 N 个模组”提示下方自动追加：**`其中 M 个影响游戏内容 (gameplay=1)`**（`affects_gameplay` 未声明时按引擎默认规则计为 `true`）。
- 采用 `\u200B` 零宽空格幂等标记并声明 `[HarmonyPriority(Priority.Last)]` + `[HarmonyAfter("BaseLib", "MpConfigSync")]`，与 `BaseLib` 的 `HASH` 行或 `MpConfigSync` 共存时绝不重复追加。
- 鼠标悬停时分区展示 **影响游戏内容 (`gameplay=1`) 名单**、**纯辅助 / 不改玩法 (`gameplay=0`) 名单**、原版 `Mod.errors` 报错摘要（安全转义保留前 4 条）、未加载/失败计数与隐式 DLL 引用提示，并按右下角多行文本高度动态上移悬浮层以消除遮挡闪烁。

### 4. 打开方式与快捷键 / Controls
- **左键点击**主菜单右下角的 Mod 统计提示文本；
- 在游戏 **Mod 管理界面** 上方点击 **「查看依赖树 (F7)」** 按钮；
- 在主菜单或 Mod 管理界面按 **`F7`** 开关面板，按 **`Esc`** 退出搜索框编辑或关闭面板（面板开启期间自动注册阻塞屏拦截底层误触，关闭时自动释放焦点并吞吐成对按键抬起事件，避免热键冲突）。

---

## 安装说明 / Installation

- **Steam 创意工坊**：订阅后启动游戏即可自动加载，无需任何前置 Mod。
- **手动安装**：
  1. 在 Steam 库中右键 **Slay the Spire 2** → **管理 → 浏览本地文件**，打开游戏安装根目录。
  2. 进入 `mods` 文件夹（若不存在则新建），创建 `ModDepTree` 子文件夹。
  3. 将 `ModDepTree.dll` 与 `ModDepTree.json` 放入该目录（Windows 默认路径示例：`C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\mods\ModDepTree\`）。

---

## 从源码构建与测试 / Building & Testing

前置要求：**.NET 9 SDK** 与已安装的《杀戮尖塔 2》（`v0.115.0`）。若游戏安装在其他盘符，请将下方示例中的 `Sts2Path` 替换为实际游戏根目录（构建脚本仅只读引用游戏 DLL，不会向游戏目录写入文件）：

```powershell
# 1. 编译 Mod（Release 模式）
dotnet build mod/ModDepTree.csproj -c Release -p:Sts2Path="C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2"

# 2. 运行核心单元与回归测试套件（含 SemVer、Tarjan SCC、PE 扫描与思维导图布局校验）
dotnet run --project tests/ModDepTree.Tests/ModDepTree.Tests.csproj -c Release
```

架构设计与变更记录详见 [DEVELOP.md](DEVELOP.md) 与 [DEVLOG.md](DEVLOG.md)。
