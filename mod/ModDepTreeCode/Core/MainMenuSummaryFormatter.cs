using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ModDepTree.Core;

/// <summary>
/// Formats the main-menu bottom-right gameplay mod-count line (with \u200B idempotency marker
/// compatible with MpConfigSync) and the enhanced hover BBCode panel.
/// </summary>
public static class MainMenuSummaryFormatter
{
    /// <summary>
    /// Zero-width space idempotency marker shared with MpConfigSync so installing both mods
    /// never duplicates the gameplay=1 line.
    /// </summary>
    public const string IdempotencyMarker = "\u200B";

    public static int CountGameplayRelevantMods(IEnumerable<bool?> loadedAffectsGameplayFlags) =>
        loadedAffectsGameplayFlags.Count(static f => f ?? true);

    public static string BuildGameplayCountSuffix(int gameplayCount, bool isChinese) =>
        isChinese
            ? $"\n其中 {gameplayCount} 个影响游戏内容 (gameplay=1)"
            : $"\n{gameplayCount} of them affect gameplay (gameplay=1)";

    /// <summary>
    /// Appends the gameplay=1 line once per label text, idempotent under repeated UpdateText calls
    /// and 3-way co-installed BaseLib + MpConfigSync + ModDepTree patches (W28e MDT-M4).
    /// </summary>
    public static string AppendGameplayCountLine(string? currentText, int gameplayCount, bool isChinese)
    {
        string current = currentText ?? string.Empty;
        bool hasMarker = current.Contains(IdempotencyMarker, StringComparison.Ordinal);
        bool hasGameplayLine = current.Contains("(gameplay=1)", StringComparison.OrdinalIgnoreCase);

        if (hasMarker || hasGameplayLine)
        {
            // Collapse duplicates AND refresh the canonical localized (gameplay=1) line in place
            // so zht bilingual MpConfigSync+ModDepTree co-installs and count changes stay consistent (W29f MDT-M1).
            string canonicalLine = BuildGameplayCountSuffix(gameplayCount, isChinese).TrimStart('\n') + IdempotencyMarker;
            string[] rawLines = current.Split('\n');
            var kept = new List<string>(rawLines.Length);
            bool seenGameplay = false;
            foreach (string line in rawLines)
            {
                bool isGp = line.Contains("(gameplay=1)", StringComparison.OrdinalIgnoreCase);
                if (isGp)
                {
                    if (seenGameplay) continue;
                    seenGameplay = true;
                    kept.Add(canonicalLine);
                    continue;
                }
                kept.Add(line.Replace(IdempotencyMarker, string.Empty, StringComparison.Ordinal));
            }
            if (!seenGameplay)
            {
                kept.Add(canonicalLine);
            }
            return string.Join("\n", kept);
        }

        return current + BuildGameplayCountSuffix(gameplayCount, isChinese) + IdempotencyMarker;
    }

    public static string EscapeBbcode(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        return text.Replace("[", "［").Replace("]", "］");
    }

    public static string BuildHoverSummaryBbcode(
        ModGraphReport report,
        bool isChinese,
        int maxNamesPerSection = 24,
        int maxErrorLines = 4)
    {
        var sb = new StringBuilder();
        ModGraphSummary s = report.Summary;

        var gameplayMods = report.Nodes
            .Where(n => n.Record.LoadStatus == ModLoadStatus.Loaded && n.Record.AffectsGameplay)
            .ToList();
        var nonGameplayMods = report.Nodes
            .Where(n => n.Record.LoadStatus == ModLoadStatus.Loaded && !n.Record.AffectsGameplay)
            .ToList();

        int issueAlerts = s.FailedCount
            + s.EngineErrorModCount
            + s.MissingDependencyEdgeCount
            + s.VersionMismatchEdgeCount
            + s.CaseMismatchEdgeCount
            + s.CycleNodeCount;

        if (issueAlerts > 0)
        {
            var alertParts = new List<string>();
            if (s.FailedCount > 0) alertParts.Add(isChinese ? $"失败 {s.FailedCount}" : $"Failed {s.FailedCount}");
            if (s.EngineErrorModCount > 0) alertParts.Add(isChinese ? $"报错 {s.EngineErrorModCount}" : $"Errors {s.EngineErrorModCount}");
            if (s.MissingDependencyEdgeCount > 0) alertParts.Add(isChinese ? $"缺依赖 {s.MissingDependencyEdgeCount}" : $"Missing {s.MissingDependencyEdgeCount}");
            if (s.VersionMismatchEdgeCount > 0) alertParts.Add(isChinese ? $"版本不符 {s.VersionMismatchEdgeCount}" : $"VerMismatch {s.VersionMismatchEdgeCount}");
            if (s.CaseMismatchEdgeCount > 0) alertParts.Add(isChinese ? $"大小写不符 {s.CaseMismatchEdgeCount}" : $"CaseMismatch {s.CaseMismatchEdgeCount}");
            if (s.CycleNodeCount > 0) alertParts.Add(isChinese ? $"循环 {s.CycleNodeCount}" : $"Cycles {s.CycleNodeCount}");

            sb.AppendLine(isChinese
                ? $"[color=#ff7a6b][b]⚠ 异常提示: {string.Join(" | ", alertParts)}[/b][/color]"
                : $"[color=#ff7a6b][b]⚠ Alerts: {string.Join(" | ", alertParts)}[/b][/color]");
        }

        // Preserve original engine mod errors (up to maxErrorLines) so vanilla error visibility is never lost.
        var allErrors = new List<string>();
        foreach (ModNodeAnalysis node in report.Nodes)
        {
            if (node.Record.EngineErrors.Count == 0) continue;
            string modTag = EscapeBbcode(node.Record.Id);
            foreach (string err in node.Record.EngineErrors)
            {
                if (string.IsNullOrWhiteSpace(err)) continue;
                string singleLine = err.Replace("\r", " ").Replace("\n", " ").Trim();
                if (singleLine.Length > 140) singleLine = singleLine[..137] + "...";
                allErrors.Add($"{modTag}: {EscapeBbcode(singleLine)}");
            }
        }

        if (allErrors.Count > 0)
        {
            int showCount = Math.Min(allErrors.Count, maxErrorLines);
            for (int i = 0; i < showCount; i++)
            {
                sb.AppendLine($"  [color=#ff9a8d]• {allErrors[i]}[/color]");
            }
            if (allErrors.Count > showCount)
            {
                int rem = allErrors.Count - showCount;
                sb.AppendLine(isChinese
                    ? $"  [color=#ff9a8d]... 另有 {rem} 条报错，点击查看完整依赖树[/color]"
                    : $"  [color=#ff9a8d]... +{rem} more error(s), click for full details[/color]");
            }
        }

        // Section 1: gameplay=1 (use parentheses rather than bare brackets to keep MegaLabel BBCode parser safe)
        sb.AppendLine(isChinese
            ? $"[color=#e6c36e][b]影响游戏内容 (gameplay=1) ({gameplayMods.Count})[/b][/color]"
            : $"[color=#e6c36e][b]Affects Gameplay (gameplay=1) ({gameplayMods.Count})[/b][/color]");
        sb.AppendLine(FormatModNameList(gameplayMods, isChinese, maxNamesPerSection));

        // Section 2: gameplay=0
        sb.AppendLine(isChinese
            ? $"[color=#6ec1e4][b]纯辅助 / 不改玩法 (gameplay=0) ({nonGameplayMods.Count})[/b][/color]"
            : $"[color=#6ec1e4][b]Non-Gameplay / Utility (gameplay=0) ({nonGameplayMods.Count})[/b][/color]");
        sb.AppendLine(FormatModNameList(nonGameplayMods, isChinese, maxNamesPerSection));

        // Section 3: Unloaded / Failed / Disabled / None counts
        int inactiveTotal = s.DisabledCount + s.DisabledDuplicateCount + s.FailedCount
            + s.AddedAtRuntimeCount + s.DiskOnlyCount + s.NoneStateCount;
        if (inactiveTotal > 0)
        {
            var parts = new List<string>();
            if (s.DisabledCount > 0) parts.Add(isChinese ? $"未启用 {s.DisabledCount}" : $"Disabled {s.DisabledCount}");
            if (s.DisabledDuplicateCount > 0) parts.Add(isChinese ? $"重复禁用 {s.DisabledDuplicateCount}" : $"Duplicate {s.DisabledDuplicateCount}");
            if (s.FailedCount > 0) parts.Add(isChinese ? $"加载失败 {s.FailedCount}" : $"Failed {s.FailedCount}");
            if (s.AddedAtRuntimeCount > 0) parts.Add(isChinese ? $"运行时新增 {s.AddedAtRuntimeCount}" : $"RuntimeAdded {s.AddedAtRuntimeCount}");
            if (s.DiskOnlyCount > 0) parts.Add(isChinese ? $"仅磁盘发现 {s.DiskOnlyCount}" : $"DiskOnly {s.DiskOnlyCount}");
            if (s.NoneStateCount > 0) parts.Add(isChinese ? $"待定状态 {s.NoneStateCount}" : $"None {s.NoneStateCount}");

            sb.AppendLine(isChinese
                ? $"[color=#a9ada8]已发现未加载 ({inactiveTotal}): {string.Join(" · ", parts)}[/color]"
                : $"[color=#a9ada8]Discovered Inactive ({inactiveTotal}): {string.Join(" · ", parts)}[/color]");
        }
        else
        {
            sb.AppendLine(isChinese
                ? "[color=#a9ada8]已发现未启用 / 失败 Mod: 0[/color]"
                : "[color=#a9ada8]Disabled / Failed Mods: 0[/color]");
        }

        if (s.ImplicitPeEdgeCount > 0)
        {
            sb.AppendLine(isChinese
                ? $"[color=#f6ad55]提示: 检测到 {s.ImplicitPeEdgeCount} 处仅 DLL 隐式引用 (未写进 manifest)[/color]"
                : $"[color=#f6ad55]Note: {s.ImplicitPeEdgeCount} implicit DLL ref(s) missing from manifest[/color]");
        }

        // Footer hint
        sb.Append(isChinese
            ? "[color=#d8b464]点击右下角或按 F7 查看完整 Mod 依赖树[/color]"
            : "[color=#d8b464]Click bottom-right or press F7 to view full Mod Dependency Tree[/color]");

        return sb.ToString();
    }

    private static string FormatModNameList(List<ModNodeAnalysis> list, bool isChinese, int maxNames)
    {
        if (list.Count == 0)
        {
            return isChinese ? "  [color=#8c918e](无)[/color]" : "  [color=#8c918e](none)[/color]";
        }

        int shown = Math.Min(list.Count, maxNames);
        var names = new List<string>(shown + 1);
        for (int i = 0; i < shown; i++)
        {
            ModRecord r = list[i].Record;
            string name = EscapeBbcode(r.DisplayName);
            string verTag = MindMapLayoutEngine.FormatVersionTag(r.Version);
            string ver = string.IsNullOrEmpty(verTag) ? string.Empty : $" {EscapeBbcode(verTag)}";
            names.Add(name + ver);
        }

        if (list.Count > shown)
        {
            int remain = list.Count - shown;
            names.Add(isChinese ? $"... 另有 {remain} 个" : $"... +{remain} more");
        }

        return "  " + string.Join(", ", names);
    }
}
