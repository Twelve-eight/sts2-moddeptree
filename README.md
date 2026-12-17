# ModDepTree / Mod 依赖树（Slay the Spire 2）

《杀戮尖塔 2》（Slay the Spire 2）独立游戏内 **Mod 依赖树查看器 + 主菜单右下角 `gameplay=1` 计数与增强悬浮名单** 模组。零外部 Mod 依赖（无需 BaseLib），纯展示诊断向（`affects_gameplay: false`），不修改任何游戏玩法、卡池或存档。

> **English**: Zero-dependency, read-only (`affects_gameplay: false`) Mod Dependency Tree viewer and main-menu `gameplay=1` mod summary overlay for Slay the Spire 2. Displays **all mods discovered by the game** — including disabled, unapplied, duplicate, and failed mods — combining manifest declarations with static PE `AssemblyRefs` inspection.

- **Current Version**: `0.1.0`（built & statically audited against Slay the Spire 2 **`v0.115.0`**; `min_game_version: 0.115.0`）
- **Runtime Dependencies**: 无（`dependencies: []`，PE `AssemblyRefs` 仅含 `0Harmony` / `GodotSharp` / `sts2` / `.NET 9` BCL）
- **Live Playtest Status**: 离线编译、57/57 单元测试、PE 依赖审计与零锚定独立盲审全部通过 `[C]`；游戏内实际画面排版与交互待实机验证 `[U]`。

---

## 核心功能 / Features

### 1. 游戏内全量 Mod 依赖树面板
- **覆盖全部已发现 Mod（含未启用 / 未应用 / 加载失败）**：直接读取引擎 `ModManager.Mods`（`Loaded` / `Disabled` / `DisabledDuplicate` / `Failed` / `AddedAtRuntime` / `None`），并辅以磁盘兜底扫描暴露 JSON 语法损坏或缺失 `id` 的异常目录。
- **Manifest 依赖 + 静态 PE `AssemblyRefs` 双轨解析**：
  - 解析本地 manifest JSON 的 `dependencies`（兼容对象/旧式字符串与 `optional_dependencies`），严格按宿主 `ModManager` 大小写敏感规则校验 ID 匹配。
  - 基于 `System.Reflection.Metadata.PEReader` 静态读取 `.dll` / `extra_dlls` 的 `AssemblyReferences`（**绝不加载未启用或损坏的 DLL**），自动过滤宿主自带库（`sts2` / `GodotSharp` / `0Harmony` / `Steamworks.NET` / `SmartFormat` / `Sentry` / `Vortice` 等）并标出「仅 DLL 隐式引用、未写入 manifest `dependencies`」的隐患。
- **完整图谱诊断**：Tarjan SCC 循环依赖检测（覆盖重叠多环与自环）、缺失依赖、目标未启用/加载失败、`min_version` 版本不足、大小写不匹配、传递链风险、反向依赖（「被谁依赖」），支持一键复制单 Mod 诊断或完整报告到剪贴板。
- **高效交互**：4 组筛选标签（全部 / 影响游戏 / 未启用与异常 / 缺失与冲突）、实时搜索、递归子树展开/折叠。

### 2. 主菜单右下角「影响游戏内容」统计与增强悬浮名单
- 在主菜单右下角原生“已加载 N 个 mod”下方追加一行：`其中 M 个影响游戏内容 (gameplay=1)`（`affects_gameplay` 缺省 `true`，与引擎 `ModManager.GetGameplayRelevantModNameList` 口径一致）。
- 沿用 `\u200B` 零宽空格幂等标记并声明 `[HarmonyPriority(Priority.Last)]` + `[HarmonyAfter("BaseLib", "MpConfigSync")]`，与旧版 `MpConfigSync` 或 `BaseLib` 的 `HASH` 行共存时均不重复拼接。
- 鼠标悬停时分区展示 **影响游戏内容 (`gameplay=1`) 名单**、**纯辅助/不改玩法 (`gameplay=0`) 名单**、原版 `Mod.errors` 摘要与未启用/失败计数，并动态避让右下角多行文本防悬浮闪烁。

### 3. 打开方式 / Controls
- **左键点击**主菜单右下角的 Mod 提示文本；
- 在游戏原生 **Mod 管理界面 (`NModdingScreen`)** 点击「查看依赖树 (F7)」按钮；
- 在主菜单或 Mod 界面按 **`F7`** 开关面板，按 **`Esc`** 退出搜索编辑或关闭面板（面板打开期间自动注册 `NHotkeyManager` 阻塞屏，关闭时自动释放焦点防热键锁死）。

---

## 安装 / Installation

将构建产物（`ModDepTree.dll` 与 `ModDepTree.json`）放入 `<Slay the Spire 2>/mods/ModDepTree/` 即可。无需 `.pck` 文件，无需 BaseLib。

---

## 从源码构建与测试 / Building & Testing

前置要求：**.NET 9 SDK** 与已安装的《杀戮尖塔 2》（`v0.115.0`）。

```powershell
# 构建 Mod（严格不写入游戏目录）
dotnet build mod/ModDepTree.csproj -c Release -p:Sts2Path="<path-to-Slay-the-Spire-2>"

# 运行 57 项核心单元与回归测试（含 PE AssemblyRefs 审计）
dotnet run --project tests/ModDepTree.Tests/ModDepTree.Tests.csproj -c Release -- `
  --mod-dll "<path-to-built-ModDepTree.dll>" `
  --manifest "mod/ModDepTree.json"
```

架构设计与审查历程详见 [DEVELOP.md](DEVELOP.md) 与 [DEVLOG.md](DEVLOG.md)。
