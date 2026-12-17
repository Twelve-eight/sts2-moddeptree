# DEVELOP.md — ModDepTree 架构与契约

## 1. 设计目标与边界
- **零外部 Mod 依赖**：`ModDepTree.json` 声明 `"dependencies": []`，编译产出 DLL 的 PE `AssemblyRefs` 严格仅含 `0Harmony`、`GodotSharp`、`sts2` 与 `.NET 9` BCL（由 `tests/ModDepTree.Tests` 持续门禁审计）。
- **零玩法改动**：`affects_gameplay: false`，仅读取 `ModManager` 与磁盘清单并渲染 UI。
- **构建输出隔离**：`mod/Directory.Build.props` 与 `tests/ModDepTree.Tests/Directory.Build.props` 锁定输出/中间目录，`.csproj` 不含任何向游戏目录自动部署的目标。

## 2. 分层架构
- **`mod/ModDepTreeCode/Core/`（纯 C#，零 Godot 强耦合，直供 `.NET 9` 单测）**：
  - `ModModels.cs`：全状态节点（`Loaded`/`Disabled`/`Failed`/`DisabledDuplicate`/`AddedAtRuntime`/`None`/`DiscoveredOnDiskOnly`）、边故障枚举（含 `IdCaseMismatch`、`CircularDependency`、`ImplicitMissingTarget` 等）与汇总模型。
  - `SemVerParser.cs`：支持标准 3 段小写 `v` 宿主严格判定 (`IsHostStrictSemVer`) 与宽松展示解析。
  - `PeReferenceScanner.cs`：基于 `System.Reflection.Metadata.PEReader` 以 `FileShare.ReadWrite | FileShare.Delete` 静态读取 `.dll` / `extra_dlls` 的 `AssemblyReferences`，永不调用 `Assembly.LoadFrom`；静态+运行期双层过滤宿主随附程序集（`sts2`/`GodotSharp`/`0Harmony`/`Steamworks.NET`/`SmartFormat*`/`Sentry*`/`Vortice*`/`SharpGen*` 及宿主目录实时 `*.dll`）；平铺共享目录（多 Mod 共处同目录或 `mods/` 根）严格仅扫 `{modId}.dll` + `extraDlls`。
  - `DiskManifestScanner.cs`：兜底恢复游戏未入表的损坏 JSON 或缺失 `id` 清单，补读 `optional_dependencies`，严格过滤无关本地化与 `package.json`。
  - `DepGraphAnalyzer.cs`：按 `id + source + path` 合并去重、严格 `Ordinal` 大小写校验（命中大小写不符标阻断故障）、Tarjan SCC 全环与自环检测、反向依赖索引、排除 `IsOptional` 的阻断汇总计数。
  - `MainMenuSummaryFormatter.cs`：主菜单右下角 `gameplay=1` 追加行（`\u200B` 幂等）与安全圆括号 BBCode 悬浮分区名单（保留转义后前 4 条原版 `Mod.errors` 摘要）。
- **`mod/ModDepTreeCode/Patches/`（独立 `try/catch` 注册）**：
  - `MainMenuDebugLabelPatches.cs`：Patch `NDebugInfoLabelManager._Ready`（点击绑定）、`UpdateText`（`[HarmonyPriority(Priority.Last)]` + `[HarmonyAfter("BaseLib", "MpConfigSync")]`）、`OnModdedWarningHovered`（递归设 `_modWarningContainer` 子树 `MouseFilter = Ignore` 并按 `_moddedWarning.Size.Y` 动态上移 `OffsetBottom` 防重叠闪烁）。
  - `ModdingScreenButtonPatch.cs`：Patch `NModdingScreen.OnSubmenuOpened` 对齐 `_modInfoContainer` 上方左侧空位避开右上角 `ReleaseInfo`；Patch `OnModEnabledOrDisabled` 立即失效快照缓存。
  - `HotkeyInputPatch.cs`：Patch `NGame._Input` 管理 `F7`/`Esc`，打开前放行 `NDevConsole`、`NModalContainer.OpenModal` 与正在编辑的文本输入框。
- **`mod/ModDepTreeCode/UI/`**：
  - `ModDepTreeOverlay.cs`：独立 `CanvasLayer` (`Layer = 100`) 挂在 `NGame.Instance`，开关统一收口至 `SetOverlayVisible(bool)`，打开同步注册 `NHotkeyManager.AddBlockingScreen(_backdropRoot)`，关闭与 `_ExitTree()` 先释放 `_backdropRoot` 内焦点（含 `_searchInput.Unedit()`）再移除阻塞屏并隐藏 `_backdropRoot` 与 `CanvasLayer`。
