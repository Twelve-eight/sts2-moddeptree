# DEVLOG.md — ModDepTree 变更日志

## 2026-12-18 — v1.1.0 默认思维导图依赖树画布、聚光高亮与 `vv` 前缀去重

- **默认思维导图式可视化依赖树画布**：新增 `MindMapLayoutEngine` 与 `ModDepMindMapCanvas`，默认进入左→右分层三阶贝塞尔卡片导图（重心法交叉最小化、父子垂直居中、保序零重叠排版、扇出/扇入标签自动错位）；支持拖拽平移、光标中心滚轮缩放（`28%~185%`）、一键适配全树、单击聚光高亮上下游链（`DEP`/`USER` 微徽章）、双击居中、`基座→上层 / Mod→前置` 流向切换、`含独立项 / 仅依赖树` 开关、详情栏折叠与 `导图树 / 列表` 随时切换。
- **版本号前缀规范化与启动常量对齐**：`FormatVersionTag` 统一去除清单中多余 `v`/`V` 前缀消除 `vv` 重复显示；`MainFile.ModVersion` 同步至 `"1.1.0"`。
- **文档与发版准备 `[C]`**：同步 [README.md](README.md)，新增 Steam Workshop 首发 VDF/文案/封面并接入 `.tooling/workshop-push-all.ps1` 门禁。`dotnet build -c Release` 0 警告 0 错误，`ModDepTree.Tests` **`64/64 PASS`**。实机多 Mod 画面排版交互标记 `[U]`。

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
