# DEVLOG.md — ModDepTree 变更日志

## 2026-12-17 — v0.1.0 初始构建与零锚定金鱼盲审收口

### 初版实现
- 对齐 live Slay the Spire 2 `v0.115.0` `sts2.dll` 完成全量 `ModManager.Mods` 采集、磁盘兜底扫描、`PEReader` 静态 PE `AssemblyRefs` 扫描、依赖图分析、主菜单右下角 `gameplay=1` 追加与增强悬浮名单、以及游戏内原生风格依赖树面板（`50/50` 单测通过，PE 9 条零外部 Mod 依赖）。

### 零锚定金鱼盲审（1 Blocker / 10 Major / 6 Minor）全量修复
- **B1**：关闭面板同步隐藏 `_backdropRoot`、调用 `_searchInput.Unedit()`/`ReleaseFocus()` 并配对 `NHotkeyManager.AddBlockingScreen` / `RemoveBlockingScreen`，彻底消除带焦关闭后全游戏热键永久失效风险。
- **M1–M10**：移除 `HSplitContainer.SplitOffset = 680`；补 `[HarmonyPriority(Priority.Last)]` + `[HarmonyAfter("BaseLib", "MpConfigSync")]`；递归设 `_modWarningContainer` `MouseFilter = Ignore` 并动态抬升 `OffsetBottom` 消除悬浮闪屏；悬浮窗保留原版 `Mod.errors` 摘要并计入版本/大小写/错误告警；`ModdingScreen` 按钮对齐 `_modInfoContainer` 上方避开 `ReleaseInfo`；完善 Key Release 吞吐与控制台/模态框/输入框放行；补全宿主随附非 System DLL 静/动态过滤；排除 `optional_dependencies` 误报红警；防共享目录 `*.dll` 串扫与坏 manifest 被吞；严格区分依赖 ID 大小写。
- **m1–m6**：BBCode 改安全圆括号、升级 Tarjan SCC、保护精确 ID 程序集归属、`FileShare.ReadWrite | FileShare.Delete` + 收紧 `LooksLikeModManifest`、`IsHostStrictSemVer`、`OnModEnabledOrDisabled` 缓存失效与 `30s` TTL、`RemoveChild` 先于 `QueueFree`、`ModAnalyzers` 补 `PrivateAssets="All"`、`min_game_version` 收紧为 `"0.115.0"`。

### 终验结果 `[C]`
- `dotnet build mod/ModDepTree.csproj -c Release`：0 警告，0 错误。
- `ModDepTree.Tests.exe`：**57/57 PASS**；PE `AssemblyRefs` 9 条（0 外部 Mod 依赖）。
- 实机画面排版与多 Mod 滚动交互标记 `[U]` 待实机验证。
