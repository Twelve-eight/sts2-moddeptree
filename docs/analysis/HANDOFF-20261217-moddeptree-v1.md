# ModDepTree v1.0.0 构建与盲审修复验收报告 (Rev 2)

- **Date**: 2026-12-17
- **Author Model**: Gemini (subagent `ba4bfff7-9341-4d48-a1f2-2a519c0d3767`)
- **Workspace Scope**: `g:\omp works\Sts\sts2-moddeptree\`（构建缓存钉死在 `G:\omp works\.tmp\moddeptree-build\`，零 `C:` 写入、零 Steam 目录写入、零修改 `sts2-mpconfigsync`）
- **Reference API**: 只读引用 `G:\steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64\sts2.dll` (v0.115.0) 与 `0Harmony.dll`

## 1. 交付产物与最新校验哈希 (`[C]`)

| 产物 | 路径 | 大小 | SHA-256 |
|---|---|---|---|
| Mod DLL | `g:\omp works\Sts\sts2-moddeptree\dist\ModDepTree\ModDepTree.dll` | `150,528 bytes` | `42F56275D6B6230FF3B92C9D86E2615C83FF56E918FC67D2FD5C7D3A3FC4A982` |
| Mod Manifest | `g:\omp works\Sts\sts2-moddeptree\dist\ModDepTree\ModDepTree.json` | `730 bytes` | `593F6D24A8FCA0791ECAC0191AB01E3E3988766C137B981F9B8D1B0BCB2694C2` |
| 说明文档 | `g:\omp works\Sts\sts2-moddeptree\dist\ModDepTree\README.md` | `2,478 bytes` | - |

## 2. 独立金鱼盲审修复清单 (1 Blocker + 10 Major + 6 Minor 全部清零)

- **B1** (`UI/ModDepTreeOverlay.cs`)：保存 `_backdropRoot`，全部开关收口到 `SetOverlayVisible(bool)`；打开时显式同步 `_backdropRoot.Visible = true` 并幂等注册 `NHotkeyManager.Instance?.AddBlockingScreen(_backdropRoot)`；关闭及 `_ExitTree()` 时对 `_backdropRoot` 子树内的焦点控件调用 `_searchInput.Unedit()` 与 `ReleaseFocus()`，再幂等 `RemoveBlockingScreen(_backdropRoot)` 并隐藏 `_backdropRoot`。
- **M1** (`UI/ModDepTreeOverlay.cs`)：移除 `HSplitContainer.SplitOffset = 680`，完全由 `SizeFlagsStretchRatio` (`1.28f` : `1.0f`) 全分辨率自适应分栏。
- **M2** (`Patches/MainMenuDebugLabelPatches.cs`)：`AppendGameplayModCount` 显式标注 `[HarmonyPriority(Priority.Last)]` 与 `[HarmonyAfter("BaseLib", "MpConfigSync")]`。
- **M3** (`Patches/MainMenuDebugLabelPatches.cs`)：递归将 `_modWarningContainer` 及其全部子节点设为 `MouseFilter = Ignore`；悬浮显示前按 `_moddedWarning.Size.Y` 动态设置 `_modWarningContainer.OffsetBottom = Mathf.Min(-35f, -(warning.Size.Y + 18f))`，防止盖住多行 `_moddedWarning` 引发闪烁循环与吞点击。
- **M4** (`Core/ModModels.cs`, `Core/DepGraphAnalyzer.cs`, `Core/MainMenuSummaryFormatter.cs`)：`ModGraphSummary` 新增 `EngineErrorModCount` 与 `CaseMismatchEdgeCount`；悬浮窗告警统计纳入失败、报错、缺依赖、版本不符、大小写不符与循环；顶部保留前 4 条原版 `EngineErrors` 精简转义摘要（超出时提示剩余条数）。
- **M5** (`Patches/ModdingScreenButtonPatch.cs`)：移除 `BoxContainer` 死代码与压住右上角 `ReleaseInfo` 的锚点；直接定位到 `_modInfoContainer` 上方左侧空位（`x = infoPos.X` / 回退 `1061`, `y = 24..72`, `w = 254`），与右侧 `ReleaseInfo` (`x=1614..1826`) 留出约 300px 间距。
- **M6** (`Patches/HotkeyInputPatch.cs`, `UI/ModDepTreeOverlay.cs`)：面板打开时通过 `AddBlockingScreen` + `_UnhandledInput` + `_UnhandledKeyInput` 全拦截下层输入；记录因关闭消费的 `Esc`/`F7` 键以吞掉紧随其后的 Key Release 事件；`_searchInput` 编辑态首次按 `Esc` 优先 `Unedit()` + `ReleaseFocus()`；未打开面板按 `F7` 前严格过滤 `NDevConsole.IsConsoleVisible`、`NModalContainer.Instance?.OpenModal != null` 以及处于编辑态的 `LineEdit` / `NMegaTextEdit` / `TextEdit`。
- **M7** (`Core/PeReferenceScanner.cs`, `Runtime/ModSnapshotCollector.cs`)：内置过滤 `Steamworks.NET`、`SmartFormat*`、`Sentry*`、`JetBrains.Annotations`、`SharpGen*`、`Vortice*` 等宿主非 System 库；运行时动态扫描 `typeof(ModManager).Assembly.Location` 同目录 `*.dll` 注入忽略集。
- **M8** (`Core/DepGraphAnalyzer.cs`, `UI/ModDepTreeOverlay.cs`)：`BuildSummary` 的 `MissingDependencyEdgeCount` / `VersionMismatchEdgeCount` / `CaseMismatchEdgeCount` 仅统计必需依赖；`EvaluateDeclaredEdgeStatus` 区分 `Optional mod` 与 `Required mod`；树行 `hasSevere` 仅对必需缺失标红。
- **M9** (`Core/PeReferenceScanner.cs`, `Core/DepGraphAnalyzer.cs`)：同一目录包含 `> 1` 个 Mod 或为 `mods`/`mods_STEAMTEST` 根目录时关闭通配 `*.dll` 扫描，严格仅扫 `{modId}.dll` + `extraDlls`；同目录已有带合法 `id` 引擎 Mod 时，绝不吞掉缺失 `id` 的坏 manifest，保留独立 `DiscoveredOnDiskOnly` 异常节点。
- **M10** (`Core/ModModels.cs`, `Core/DepGraphAnalyzer.cs`, `UI/ModDepTreeStyle.cs`)：`bestById` 优先 `Ordinal` 精确匹配；仅大小写不敏感命中时标记 `EdgeIssueKind.IdCaseMismatch`（阻塞问题）并在 `IssueDetail` 明确提示宿主 `ModManager` 区分大小写。
- **m1** (`Core/MainMenuSummaryFormatter.cs`)：悬浮窗分区标题改用安全圆括号 `({count})` 替换裸 `[{count}]`。
- **m2** (`Core/DepGraphAnalyzer.cs`)：`DetectCyclesTarjan` 升级为完整 Tarjan SCC，覆盖所有重叠次级环与自环及全部环内边。
- **m3** (`Core/DepGraphAnalyzer.cs`)：`assemblyLookup` 中精确 Mod ID 归属受保护，不被其他 Mod 目录中的辅助 `LocalAssemblyNames` 劫持。
- **m4** (`Core/DiskManifestScanner.cs`)：改用 `FileShare.ReadWrite | FileShare.Delete` 共享只读；过滤 `package.json` 及对象型 `dependencies`/tooling JSON。
- **m5** (`Core/SemVerParser.cs`)：增加 `IsHostStrictSemVer`（严格 3 段且仅允许小写 `v` 前缀）。
- **m6** (`ModDepTree.csproj`, `ModDepTree.json`, `ModSnapshotCollector.cs`, `ModdingScreenButtonPatch.cs`, `ModDepTreeOverlay.cs`, `ModModels.cs`)：补 `ModAnalyzers` `PrivateAssets="All"`；`min_game_version` 收紧至 `"0.115.0"`；挂钩 `NModdingScreen.OnModEnabledOrDisabled` 失效缓存且将悬停缓存 TTL 调整为 `30s`；刷新清空 `_selectedMissingEdge`；切换 Mod 重置复制按钮文案；`ClearChildren` 先 `RemoveChild` 再 `QueueFree`；`ModGraphSummary` 补记 `NoneStateCount`。

## 3. PE `AssemblyRefs` 审计结果 (`[C]`)

`System.Reflection.Metadata.PEReader` 静态审计 `dist\ModDepTree\ModDepTree.dll`：9 条引用全部为 BCL / GodotSharp / 0Harmony / sts2，**0 条外部 Mod 依赖**：
- `0Harmony v2.4.2.0`
- `GodotSharp v4.5.1.0`
- `sts2 v0.1.0.0`
- `System.Collections v9.0.0.0`
- `System.Linq v9.0.0.0`
- `System.Reflection.Metadata v9.0.0.0`
- `System.Runtime v9.0.0.0`
- `System.Text.Json v9.0.0.0`
- `System.Threading v9.0.0.0`

## 4. 门禁与单元测试 (`[C]`)

- `dotnet build mod/ModDepTree.csproj -c Release -m:2`：退出码 `0`（`0 警告 / 0 错误`）
- `dotnet build tests/ModDepTree.Tests/ModDepTree.Tests.csproj -c Release -m:2`：退出码 `0`（`0 警告 / 0 错误`）
- `ModDepTree.Tests.exe --mod-dll dist\ModDepTree\ModDepTree.dll --manifest dist\ModDepTree\ModDepTree.json`：退出码 `0`（**57 passed, 0 failed**）

## 5. 待实机验证项 (`[U]`)

1. 主菜单右下角追加 `gameplay=1` 行及与 `MpConfigSync` / `BaseLib` 共存顺序、字号自适应与点击不闪烁（M2/M3）。
2. 悬浮窗 BBCode 分区、原版 `Mod.errors` 摘要与圆括号渲染无异常（M4/m1）。
3. `ModDepTreeOverlay` 开关后 `LineEdit` 编辑态释焦、`NHotkeyManager` 阻断注册/解除、以及全游戏热键在关闭后完好无损（B1/M6）。
4. `NModdingScreen` 上方左侧空位按钮视觉对齐、无遮挡 `ReleaseInfo`、以及切换启用开关后缓存实时失效（M5/m6）。
5. 全分辨率下 `HSplitContainer` 56%/44% 比例、右侧详情与一键复制体验（M1）。
