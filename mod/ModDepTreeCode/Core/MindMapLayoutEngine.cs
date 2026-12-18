using System;
using System.Collections.Generic;
using System.Linq;

namespace ModDepTree.Core;

public enum MindMapDirection
{
    /// <summary>
    /// Base library / dependency on the left (parent), dependent mods branching to the right (children).
    /// Matches natural mental model: BaseLib -> Spire1 -> Spire1Events / Forms.
    /// </summary>
    ProviderToConsumer = 0,

    /// <summary>
    /// Mod on the left (parent), its required dependencies branching to the right (children).
    /// </summary>
    ConsumerToProvider = 1,
}

public sealed class MindMapNodeItem
{
    public string Key { get; init; } = string.Empty;
    public string? NodeKey { get; init; }
    public string DisplayId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? Version { get; init; }
    public ModLoadStatus? Status { get; init; }
    public bool AffectsGameplay { get; init; }
    public bool IsMissingPlaceholder { get; init; }
    public bool IsOptionalOnlyMissing { get; init; }
    public bool IsMatched { get; set; } = true;
    public bool IsStandalone { get; set; }
    public int ComponentIndex { get; set; } = -1;
    public int Layer { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    public int DepCount { get; init; }
    public int ReverseDepCount { get; init; }
    public bool HasSevereIssue { get; init; }
    public bool HasWarningIssue { get; init; }
    public ModNodeAnalysis? Analysis { get; init; }
    public DependencyEdge? MissingSampleEdge { get; init; }
}

public sealed class MindMapEdgeItem
{
    public string FromKey { get; init; } = string.Empty;
    public string ToKey { get; init; } = string.Empty;
    public string ConsumerNodeKey { get; init; } = string.Empty;
    public string TargetId { get; init; } = string.Empty;
    public DependencyEdge Edge { get; init; } = new();
    public bool IsBackEdge { get; set; }
    public float LabelT { get; set; } = 0.5f;
}

public sealed class MindMapSectionHeader
{
    public string Title { get; init; } = string.Empty;
    public float X { get; init; }
    public float Y { get; init; }
    public float Width { get; init; }
    public bool IsStandaloneSection { get; init; }
}

public sealed class MindMapLayoutResult
{
    public MindMapDirection Direction { get; init; }
    public List<MindMapNodeItem> Nodes { get; } = new();
    public Dictionary<string, MindMapNodeItem> NodesByKey { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MindMapEdgeItem> Edges { get; } = new();
    public List<MindMapSectionHeader> Sections { get; } = new();
    public float TotalWidth { get; set; }
    public float TotalHeight { get; set; }
    public int ConnectedNodeCount { get; set; }
    public int StandaloneNodeCount { get; set; }
    public int HiddenStandaloneCount { get; set; }
}

public sealed class MindMapHighlightSet
{
    public string? FocusKey { get; init; }
    public HashSet<string> UpstreamKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DownstreamKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<int> HighlightedEdgeIndices { get; } = new();

    public bool IsActive => !string.IsNullOrEmpty(FocusKey);

    public bool IsNodeHighlighted(string key) =>
        string.Equals(FocusKey, key, StringComparison.OrdinalIgnoreCase)
        || UpstreamKeys.Contains(key)
        || DownstreamKeys.Contains(key);
}

/// <summary>
/// Deterministic layered mind-map layout engine for ModDepTree.
/// Organizes connected dependency graphs into left-to-right mind-map trees with
/// barycenter crossing minimization, centered parent-child vertical balance,
/// guaranteed zero card overlap, non-colliding edge label placement, and
/// tidy grid grouping for standalone (zero-dependency) mods.
/// </summary>
public static class MindMapLayoutEngine
{
    public const float CardWidth = 244f;
    public const float CardHeight = 68f;
    public const float LayerGapX = 148f;
    public const float RowGapY = 20f;
    public const float ComponentGapY = 58f;
    public const float SectionHeaderHeight = 30f;
    public const float CanvasPadding = 36f;
    public const float StandaloneGapX = 20f;
    public const float StandaloneGapY = 16f;

    public static string FormatVersionTag(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return string.Empty;
        }

        string trimmed = version.Trim();
        int idx = 0;
        while (idx < trimmed.Length && (trimmed[idx] == 'v' || trimmed[idx] == 'V'))
        {
            idx++;
        }

        string clean = idx < trimmed.Length ? trimmed[idx..] : trimmed;
        return string.IsNullOrWhiteSpace(clean) ? string.Empty : "v" + clean;
    }

    public static string BuildEdgeLabel(DependencyEdge edge, bool isChinese)
    {
        string minVer = string.IsNullOrWhiteSpace(edge.MinVersion)
            ? string.Empty
            : " >=" + FormatVersionTag(edge.MinVersion);

        if (edge.Issue == EdgeIssueKind.CircularDependency)
        {
            return isChinese ? "↻ 循环依赖" : "↻ Cycle";
        }

        if (edge.Issue == EdgeIssueKind.IdCaseMismatch)
        {
            return isChinese ? "大小写不匹配" : "Case Mismatch";
        }

        if (edge.Issue == EdgeIssueKind.MissingTarget)
        {
            if (edge.IsOptional)
            {
                return isChinese ? "可选 · 未装" : "Optional (Absent)";
            }
            return isChinese ? $"缺失!{minVer}" : $"Missing!{minVer}";
        }

        if (edge.Issue == EdgeIssueKind.ImplicitMissingTarget)
        {
            return edge.IsOptionalHardPeRef
                ? (isChinese ? "可选硬DLL · 缺失" : "Opt Hard-PE · Missing")
                : (isChinese ? "隐式DLL · 缺失" : "PE-DLL Missing");
        }

        if (edge.Issue == EdgeIssueKind.ImplicitUndeclared)
        {
            if (edge.IsOptionalHardPeRef)
            {
                if (edge.OptionalCounterpartIssue == EdgeIssueKind.TargetDisabled)
                    return isChinese ? "可选硬DLL · 未启用" : "Opt Hard-PE · Disabled";
                if (edge.OptionalCounterpartIssue is EdgeIssueKind.VersionTooLow or EdgeIssueKind.VersionUnparseable)
                    return isChinese ? "可选硬DLL · 版本过低" : "Opt Hard-PE · Ver Low";
                return isChinese ? "可选 · 硬DLL引用" : "Opt · Hard PE-DLL";
            }
            return isChinese ? "隐式DLL" : "Implicit DLL";
        }

        if (edge.Issue == EdgeIssueKind.TargetFailed)
        {
            return isChinese ? "前置失败!" : "Dep Failed!";
        }

        if (edge.Issue == EdgeIssueKind.TargetDisabled)
        {
            return edge.IsOptional
                ? (isChinese ? "可选 · 未启用" : "Opt (Disabled)")
                : (isChinese ? "未启用!" : "Disabled!");
        }

        if (edge.Issue == EdgeIssueKind.TargetNotLoaded)
        {
            return isChinese ? "未加载" : "Not Loaded";
        }

        if (edge.Issue is EdgeIssueKind.VersionTooLow or EdgeIssueKind.VersionUnparseable)
        {
            return isChinese ? $"版本过低{minVer}" : $"Ver Low{minVer}";
        }

        if (edge.IsOptional)
        {
            return isChinese ? $"可选{minVer}" : $"Optional{minVer}";
        }

        return isChinese ? $"依赖{minVer}" : $"Requires{minVer}";
    }

    public static MindMapLayoutResult BuildLayout(
        ModGraphReport report,
        ModFilterTab tab,
        string? searchQuery,
        MindMapDirection direction,
        bool includeStandalone,
        bool isChinese)
    {
        var result = new MindMapLayoutResult { Direction = direction };
        if (report == null || report.Nodes.Count == 0)
        {
            result.TotalWidth = CanvasPadding * 2;
            result.TotalHeight = CanvasPadding * 2;
            return result;
        }

        // 1. Determine matched nodes under current filter + search.
        bool hasFilter = tab != ModFilterTab.All || !string.IsNullOrWhiteSpace(searchQuery);
        var matchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModNodeAnalysis node in report.Nodes)
        {
            if (DepGraphAnalyzer.MatchesFilter(node, tab, searchQuery))
            {
                matchedKeys.Add(node.NodeKey);
            }
        }

        if (matchedKeys.Count == 0)
        {
            result.TotalWidth = CanvasPadding * 2;
            result.TotalHeight = CanvasPadding * 2;
            return result;
        }

        // Include directed ancestry (dependencies) and directed descendants (dependents)
        // of matched mods via two separate one-way BFS passes (W28e MDT-M1), so searching
        // one BaseLib-dependent mod does not pull in unrelated sibling consumers of BaseLib.
        var includedNodeKeys = new HashSet<string>(matchedKeys, StringComparer.OrdinalIgnoreCase);
        if (hasFilter)
        {
            var upQueue = new Queue<string>(matchedKeys);
            var upVisited = new HashSet<string>(matchedKeys, StringComparer.OrdinalIgnoreCase);
            while (upQueue.Count > 0)
            {
                string key = upQueue.Dequeue();
                if (!report.NodesByKey.TryGetValue(key, out ModNodeAnalysis? cur)) continue;

                foreach (DependencyEdge e in cur.OutgoingEdges)
                {
                    if (!string.IsNullOrEmpty(e.TargetNodeKey)
                        && report.NodesByKey.ContainsKey(e.TargetNodeKey)
                        && upVisited.Add(e.TargetNodeKey))
                    {
                        includedNodeKeys.Add(e.TargetNodeKey);
                        upQueue.Enqueue(e.TargetNodeKey);
                    }
                }
            }

            var downQueue = new Queue<string>(matchedKeys);
            var downVisited = new HashSet<string>(matchedKeys, StringComparer.OrdinalIgnoreCase);
            while (downQueue.Count > 0)
            {
                string key = downQueue.Dequeue();
                if (!report.NodesByKey.TryGetValue(key, out ModNodeAnalysis? cur)) continue;

                foreach (ReverseDependentInfo rev in cur.ReverseDependents)
                {
                    if (report.NodesByKey.ContainsKey(rev.DependentNodeKey)
                        && downVisited.Add(rev.DependentNodeKey))
                    {
                        includedNodeKeys.Add(rev.DependentNodeKey);
                        downQueue.Enqueue(rev.DependentNodeKey);
                    }
                }
            }
        }

        // 2. Build visual node items (real mods + missing target placeholders) and directed layout edges.
        var nodesByKey = new Dictionary<string, MindMapNodeItem>(StringComparer.Ordinal);
        var missingPlaceholders = new Dictionary<string, (DependencyEdge Sample, bool AllOptional, int RefCount)>(StringComparer.Ordinal);

        foreach (ModNodeAnalysis a in report.Nodes)
        {
            if (!includedNodeKeys.Contains(a.NodeKey)) continue;

            bool hasSevere = a.HasMissingOrBrokenDep || a.HasCycle || a.HasEngineErrors || a.Record.LoadStatus == ModLoadStatus.Failed;
            bool hasWarn = a.HasImplicitPeWarning || a.HasTransitiveWarning || a.HasVersionIssue || a.Record.HasPendingSettingsRestartChange;

            var item = new MindMapNodeItem
            {
                Key = a.NodeKey,
                NodeKey = a.NodeKey,
                DisplayId = a.Record.Id,
                DisplayName = a.Record.DisplayName,
                Version = a.Record.Version,
                Status = a.Record.LoadStatus,
                AffectsGameplay = a.Record.AffectsGameplay,
                IsMissingPlaceholder = false,
                IsMatched = matchedKeys.Contains(a.NodeKey),
                Width = CardWidth,
                Height = CardHeight,
                DepCount = a.OutgoingEdges.Count,
                ReverseDepCount = a.ReverseDependents.Count,
                HasSevereIssue = hasSevere,
                HasWarningIssue = hasWarn,
                Analysis = a,
            };
            nodesByKey[item.Key] = item;

            foreach (DependencyEdge e in a.OutgoingEdges)
            {
                if (!string.IsNullOrEmpty(e.TargetNodeKey) && includedNodeKeys.Contains(e.TargetNodeKey))
                {
                    continue;
                }

                // Synthesize missing/unresolved target node so the tree visibly shows broken links.
                string missKey = BuildMissingKey(e.TargetId);
                if (!missingPlaceholders.TryGetValue(missKey, out var existing))
                {
                    missingPlaceholders[missKey] = (e, e.IsOptional, 1);
                }
                else
                {
                    bool allOpt = existing.AllOptional && e.IsOptional;
                    DependencyEdge sample = (!e.IsOptional && existing.Sample.IsOptional) ? e : existing.Sample;
                    missingPlaceholders[missKey] = (sample, allOpt, existing.RefCount + 1);
                }
            }
        }

        foreach (var kv in missingPlaceholders)
        {
            DependencyEdge sample = kv.Value.Sample;
            bool optOnly = kv.Value.AllOptional;
            var placeholder = new MindMapNodeItem
            {
                Key = kv.Key,
                NodeKey = null,
                DisplayId = sample.TargetId,
                DisplayName = sample.TargetId,
                Version = null,
                Status = null,
                AffectsGameplay = false,
                IsMissingPlaceholder = true,
                IsOptionalOnlyMissing = optOnly,
                IsMatched = true,
                Width = CardWidth,
                Height = CardHeight,
                DepCount = 0,
                ReverseDepCount = kv.Value.RefCount,
                HasSevereIssue = !optOnly,
                HasWarningIssue = optOnly,
                MissingSampleEdge = sample,
            };
            nodesByKey[placeholder.Key] = placeholder;
        }

        // Build directed edges according to chosen MindMapDirection (deduplicated per ordered pair, keeping highest severity).
        var rawEdges = new List<MindMapEdgeItem>();
        var edgeIndexByPair = new Dictionary<string, int>(StringComparer.Ordinal);

        static int EdgeSeverityRank(DependencyEdge edge)
        {
            if (edge.Issue is EdgeIssueKind.MissingTarget or EdgeIssueKind.ImplicitMissingTarget or EdgeIssueKind.IdCaseMismatch or EdgeIssueKind.TargetFailed or EdgeIssueKind.CircularDependency)
                return edge.IsOptional ? 2 : 5;
            if (edge.Issue is EdgeIssueKind.TargetDisabled or EdgeIssueKind.TargetNotLoaded or EdgeIssueKind.VersionTooLow or EdgeIssueKind.VersionUnparseable)
                return edge.IsOptional ? 2 : 4;
            if (edge.Issue == EdgeIssueKind.ImplicitUndeclared)
                return 3;
            return edge.IsOptional ? 0 : 1;
        }

        foreach (ModNodeAnalysis a in report.Nodes)
        {
            if (!nodesByKey.ContainsKey(a.NodeKey)) continue;

            foreach (DependencyEdge e in a.OutgoingEdges)
            {
                string targetVisualKey = (!string.IsNullOrEmpty(e.TargetNodeKey) && nodesByKey.ContainsKey(e.TargetNodeKey))
                    ? e.TargetNodeKey
                    : BuildMissingKey(e.TargetId);

                if (!nodesByKey.ContainsKey(targetVisualKey)) continue;

                string fromKey = direction == MindMapDirection.ProviderToConsumer ? targetVisualKey : a.NodeKey;
                string toKey = direction == MindMapDirection.ProviderToConsumer ? a.NodeKey : targetVisualKey;

                string pairId = fromKey + "->" + toKey;
                var candidate = new MindMapEdgeItem
                {
                    FromKey = fromKey,
                    ToKey = toKey,
                    ConsumerNodeKey = a.NodeKey,
                    TargetId = e.TargetId,
                    Edge = e,
                };
                if (edgeIndexByPair.TryGetValue(pairId, out int existingIdx))
                {
                    if (EdgeSeverityRank(e) > EdgeSeverityRank(rawEdges[existingIdx].Edge))
                    {
                        rawEdges[existingIdx] = candidate;
                    }
                    continue;
                }

                edgeIndexByPair[pairId] = rawEdges.Count;
                rawEdges.Add(candidate);
            }
        }

        // 3. Build adjacency lists and partition into connected components vs standalone mods.
        var outAdj = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var inAdj = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var undirected = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (string k in nodesByKey.Keys)
        {
            outAdj[k] = new List<int>();
            inAdj[k] = new List<int>();
            undirected[k] = new List<string>();
        }

        for (int i = 0; i < rawEdges.Count; i++)
        {
            MindMapEdgeItem edge = rawEdges[i];
            outAdj[edge.FromKey].Add(i);
            inAdj[edge.ToKey].Add(i);
            if (!string.Equals(edge.FromKey, edge.ToKey, StringComparison.OrdinalIgnoreCase))
            {
                undirected[edge.FromKey].Add(edge.ToKey);
                undirected[edge.ToKey].Add(edge.FromKey);
            }
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var components = new List<List<MindMapNodeItem>>();
        var standaloneNodes = new List<MindMapNodeItem>();

        var sortedAllNodes = nodesByKey.Values
            .OrderByDescending(n => n.IsMissingPlaceholder ? 0 : 1)
            .ThenByDescending(n => n.ReverseDepCount + n.DepCount)
            .ThenBy(n => StatusSortRank(n.Status))
            .ThenBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (MindMapNodeItem node in sortedAllNodes)
        {
            if (outAdj[node.Key].Count == 0 && inAdj[node.Key].Count == 0)
            {
                node.IsStandalone = true;
                standaloneNodes.Add(node);
                visited.Add(node.Key);
                continue;
            }

            if (!visited.Add(node.Key)) continue;

            var comp = new List<MindMapNodeItem>();
            var q = new Queue<string>();
            q.Enqueue(node.Key);
            while (q.Count > 0)
            {
                string cur = q.Dequeue();
                comp.Add(nodesByKey[cur]);
                foreach (string nxt in undirected[cur])
                {
                    if (visited.Add(nxt))
                    {
                        q.Enqueue(nxt);
                    }
                }
            }
            components.Add(comp);
        }

        // Order connected components: largest tree first, then most issues/loaded first, then root name.
        components.Sort((a, b) =>
        {
            int c = b.Count.CompareTo(a.Count);
            if (c != 0) return c;
            int aRoots = a.Count(n => inAdj[n.Key].Count == 0);
            int bRoots = b.Count(n => inAdj[n.Key].Count == 0);
            c = aRoots.CompareTo(bRoots);
            if (c != 0) return c;
            string aName = PickComponentHeadline(a, inAdj, outAdj);
            string bName = PickComponentHeadline(b, inAdj, outAdj);
            return string.Compare(aName, bName, StringComparison.OrdinalIgnoreCase);
        });

        // 4. Layout each connected component as a clean left-to-right mind-map tree.
        float cursorY = CanvasPadding;
        float maxCanvasX = CanvasPadding + CardWidth;
        int connectedTotal = 0;

        for (int compIdx = 0; compIdx < components.Count; compIdx++)
        {
            List<MindMapNodeItem> comp = components[compIdx];
            connectedTotal += comp.Count;
            foreach (MindMapNodeItem n in comp) n.ComponentIndex = compIdx;

            string headline = PickComponentHeadline(comp, inAdj, outAdj);
            string secTitle = isChinese
                ? $"依赖树 #{compIdx + 1} · {headline}（{comp.Count} 个节点）"
                : $"Dependency Tree #{compIdx + 1} · {headline} ({comp.Count} nodes)";

            (float compW, float compH) = LayoutComponent(comp, nodesByKey, rawEdges, outAdj, inAdj, CanvasPadding, cursorY + SectionHeaderHeight);

            result.Sections.Add(new MindMapSectionHeader
            {
                Title = secTitle,
                X = CanvasPadding,
                Y = cursorY,
                Width = MathF.Max(compW, CardWidth * 2),
                IsStandaloneSection = false,
            });

            maxCanvasX = MathF.Max(maxCanvasX, CanvasPadding + compW);
            cursorY += SectionHeaderHeight + compH + ComponentGapY;
        }

        // Compute non-colliding LabelT for every edge based on fan-out vs fan-in degree.
        foreach (MindMapEdgeItem edge in rawEdges)
        {
            if (edge.IsBackEdge || string.Equals(edge.FromKey, edge.ToKey, StringComparison.OrdinalIgnoreCase))
            {
                edge.LabelT = 0.5f;
                continue;
            }

            int srcOut = outAdj[edge.FromKey].Count;
            int dstIn = inAdj[edge.ToKey].Count;
            if (srcOut > dstIn && srcOut >= 2)
            {
                // Fan-out from hub (e.g. BaseLib -> 20 mods): place label closer to child card where curves are spaced apart.
                edge.LabelT = 0.72f;
            }
            else if (dstIn > srcOut && dstIn >= 2)
            {
                // Fan-in to hub (e.g. 20 mods -> BaseLib): place label closer to source card.
                edge.LabelT = 0.28f;
            }
            else
            {
                edge.LabelT = 0.50f;
            }
        }

        // 5. Layout standalone (zero-dependency) mods in a tidy grid below the dependency trees.
        result.ConnectedNodeCount = connectedTotal;
        result.StandaloneNodeCount = standaloneNodes.Count;

        standaloneNodes.Sort((a, b) =>
        {
            int c = StatusSortRank(a.Status).CompareTo(StatusSortRank(b.Status));
            if (c != 0) return c;
            c = b.AffectsGameplay.CompareTo(a.AffectsGameplay);
            if (c != 0) return c;
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        });

        if (includeStandalone && standaloneNodes.Count > 0)
        {
            float targetWidth = MathF.Max(maxCanvasX - CanvasPadding, (CardWidth + StandaloneGapX) * 4 - StandaloneGapX);
            int cols = Math.Max(3, Math.Min(6, (int)MathF.Floor((targetWidth + StandaloneGapX) / (CardWidth + StandaloneGapX))));

            string secTitle = isChinese
                ? $"独立 Mod · 无依赖关系（{standaloneNodes.Count} 个）"
                : $"Standalone Mods · No Dependencies ({standaloneNodes.Count})";

            float gridWidth = cols * CardWidth + (cols - 1) * StandaloneGapX;
            result.Sections.Add(new MindMapSectionHeader
            {
                Title = secTitle,
                X = CanvasPadding,
                Y = cursorY,
                Width = MathF.Max(gridWidth, maxCanvasX - CanvasPadding),
                IsStandaloneSection = true,
            });

            float startY = cursorY + SectionHeaderHeight + 6f;
            for (int i = 0; i < standaloneNodes.Count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                MindMapNodeItem n = standaloneNodes[i];
                n.Layer = 0;
                n.X = CanvasPadding + col * (CardWidth + StandaloneGapX);
                n.Y = startY + row * (CardHeight + StandaloneGapY);
            }

            int totalRows = (standaloneNodes.Count + cols - 1) / cols;
            float gridHeight = totalRows * CardHeight + Math.Max(0, totalRows - 1) * StandaloneGapY;
            maxCanvasX = MathF.Max(maxCanvasX, CanvasPadding + gridWidth);
            cursorY = startY + gridHeight + CanvasPadding;
        }
        else
        {
            result.HiddenStandaloneCount = standaloneNodes.Count;
            if (components.Count > 0)
            {
                cursorY = MathF.Max(CanvasPadding * 2, cursorY - ComponentGapY + CanvasPadding);
            }
            else
            {
                cursorY = CanvasPadding * 2;
            }
        }

        // 6. Emit final visible nodes & edges into result.
        foreach (List<MindMapNodeItem> comp in components)
        {
            foreach (MindMapNodeItem n in comp)
            {
                result.Nodes.Add(n);
                result.NodesByKey[n.Key] = n;
            }
        }

        if (includeStandalone)
        {
            foreach (MindMapNodeItem n in standaloneNodes)
            {
                result.Nodes.Add(n);
                result.NodesByKey[n.Key] = n;
            }
        }

        foreach (MindMapEdgeItem edge in rawEdges)
        {
            if (result.NodesByKey.ContainsKey(edge.FromKey) && result.NodesByKey.ContainsKey(edge.ToKey))
            {
                result.Edges.Add(edge);
            }
        }

        result.TotalWidth = maxCanvasX + CanvasPadding;
        result.TotalHeight = MathF.Max(cursorY, CanvasPadding * 2);
        return result;
    }

    /// <summary>
    /// Computes the full upstream (ancestors) and downstream (descendants) highlight chain
    /// from the focused visual node key.
    /// </summary>
    public static MindMapHighlightSet ComputeHighlightChain(MindMapLayoutResult layout, string? focusKey)
    {
        var hl = new MindMapHighlightSet { FocusKey = focusKey };
        if (layout == null || string.IsNullOrEmpty(focusKey) || !layout.NodesByKey.ContainsKey(focusKey))
        {
            return new MindMapHighlightSet { FocusKey = null };
        }

        var outEdges = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var inEdges = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < layout.Edges.Count; i++)
        {
            MindMapEdgeItem e = layout.Edges[i];
            if (!outEdges.TryGetValue(e.FromKey, out var ol))
            {
                ol = new List<int>();
                outEdges[e.FromKey] = ol;
            }
            ol.Add(i);

            if (!inEdges.TryGetValue(e.ToKey, out var il))
            {
                il = new List<int>();
                inEdges[e.ToKey] = il;
            }
            il.Add(i);
        }

        // Walk downstream (children -> grandchildren).
        var qDown = new Queue<string>();
        var seenDown = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { focusKey };
        qDown.Enqueue(focusKey);
        while (qDown.Count > 0)
        {
            string cur = qDown.Dequeue();
            if (!outEdges.TryGetValue(cur, out var list)) continue;
            foreach (int ei in list)
            {
                hl.HighlightedEdgeIndices.Add(ei);
                string next = layout.Edges[ei].ToKey;
                if (seenDown.Add(next))
                {
                    hl.DownstreamKeys.Add(next);
                    qDown.Enqueue(next);
                }
            }
        }

        // Walk upstream (parents -> grandparents).
        var qUp = new Queue<string>();
        var seenUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { focusKey };
        qUp.Enqueue(focusKey);
        while (qUp.Count > 0)
        {
            string cur = qUp.Dequeue();
            if (!inEdges.TryGetValue(cur, out var list)) continue;
            foreach (int ei in list)
            {
                hl.HighlightedEdgeIndices.Add(ei);
                string prev = layout.Edges[ei].FromKey;
                if (seenUp.Add(prev))
                {
                    hl.UpstreamKeys.Add(prev);
                    qUp.Enqueue(prev);
                }
            }
        }

        return hl;
    }

    private static (float Width, float Height) LayoutComponent(
        List<MindMapNodeItem> comp,
        Dictionary<string, MindMapNodeItem> nodesByKey,
        List<MindMapEdgeItem> allEdges,
        Dictionary<string, List<int>> outAdj,
        Dictionary<string, List<int>> inAdj,
        float originX,
        float originY)
    {
        var compKeySet = new HashSet<string>(comp.Select(n => n.Key), StringComparer.OrdinalIgnoreCase);

        // 1. Break cycles deterministically via DFS starting from true roots (in-degree 0) then highest out-degree.
        var dfsOrder = comp
            .OrderBy(n => inAdj[n.Key].Count)
            .ThenByDescending(n => outAdj[n.Key].Count)
            .ThenBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 0=unvisited, 1=visiting, 2=done
        foreach (MindMapNodeItem n in comp) state[n.Key] = 0;

        void DfsBreak(string u)
        {
            state[u] = 1;
            var edgeIds = outAdj[u]
                .OrderByDescending(ei => outAdj[allEdges[ei].ToKey].Count)
                .ThenBy(ei => nodesByKey[allEdges[ei].ToKey].DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (int ei in edgeIds)
            {
                MindMapEdgeItem e = allEdges[ei];
                string v = e.ToKey;
                if (!compKeySet.Contains(v)) continue;

                if (string.Equals(u, v, StringComparison.OrdinalIgnoreCase) || state[v] == 1)
                {
                    e.IsBackEdge = true;
                }
                else if (state[v] == 0)
                {
                    DfsBreak(v);
                }
            }
            state[u] = 2;
        }

        foreach (MindMapNodeItem n in dfsOrder)
        {
            if (state[n.Key] == 0)
            {
                DfsBreak(n.Key);
            }
        }

        // Build DAG parent/child adjacency excluding back-edges.
        var dagChildren = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var dagParents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var inDeg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (MindMapNodeItem n in comp)
        {
            dagChildren[n.Key] = new List<string>();
            dagParents[n.Key] = new List<string>();
            inDeg[n.Key] = 0;
        }

        foreach (MindMapNodeItem n in comp)
        {
            foreach (int ei in outAdj[n.Key])
            {
                MindMapEdgeItem e = allEdges[ei];
                if (e.IsBackEdge || !compKeySet.Contains(e.ToKey)) continue;
                dagChildren[e.FromKey].Add(e.ToKey);
                dagParents[e.ToKey].Add(e.FromKey);
                inDeg[e.ToKey]++;
            }
        }

        // 2. Longest-path topological layering so every forward edge points strictly left -> right.
        var layerOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var topoQ = new Queue<string>();
        foreach (MindMapNodeItem n in dfsOrder)
        {
            layerOf[n.Key] = 0;
            if (inDeg[n.Key] == 0)
            {
                topoQ.Enqueue(n.Key);
            }
        }

        while (topoQ.Count > 0)
        {
            string u = topoQ.Dequeue();
            int nextLayer = layerOf[u] + 1;
            foreach (string v in dagChildren[u])
            {
                if (nextLayer > layerOf[v])
                {
                    layerOf[v] = nextLayer;
                }
                inDeg[v]--;
                if (inDeg[v] == 0)
                {
                    topoQ.Enqueue(v);
                }
            }
        }

        int maxLayer = 0;
        foreach (MindMapNodeItem n in comp)
        {
            n.Layer = layerOf[n.Key];
            if (n.Layer > maxLayer) maxLayer = n.Layer;
        }

        // Group nodes by layer.
        var layers = new List<MindMapNodeItem>[maxLayer + 1];
        for (int l = 0; l <= maxLayer; l++) layers[l] = new List<MindMapNodeItem>();
        foreach (MindMapNodeItem n in comp) layers[n.Layer].Add(n);

        // Initial deterministic sort per layer: hub / subtree weight descending, then status, then name.
        for (int l = 0; l <= maxLayer; l++)
        {
            layers[l].Sort((a, b) =>
            {
                int c = dagChildren[b.Key].Count.CompareTo(dagChildren[a.Key].Count);
                if (c != 0) return c;
                c = StatusSortRank(a.Status).CompareTo(StatusSortRank(b.Status));
                if (c != 0) return c;
                c = b.AffectsGameplay.CompareTo(a.AffectsGameplay);
                if (c != 0) return c;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
        }

        // 3. Barycenter crossing reduction (3 forward-backward sweeps).
        var indexInLayer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void RefreshIndices()
        {
            for (int l = 0; l <= maxLayer; l++)
            {
                for (int i = 0; i < layers[l].Count; i++)
                {
                    indexInLayer[layers[l][i].Key] = i;
                }
            }
        }
        RefreshIndices();

        for (int pass = 0; pass < 3; pass++)
        {
            for (int l = 1; l <= maxLayer; l++)
            {
                SortLayerByBarycenter(layers[l], dagParents, indexInLayer);
                RefreshIndices();
            }
            for (int l = maxLayer - 1; l >= 0; l--)
            {
                SortLayerByBarycenter(layers[l], dagChildren, indexInLayer);
                RefreshIndices();
            }
        }

        // 4. Vertical Y coordinate balancing (mind-map parent centering + zero-overlap clump solver).
        float stepY = CardHeight + RowGapY;
        var yPos = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        for (int l = 0; l <= maxLayer; l++)
        {
            for (int i = 0; i < layers[l].Count; i++)
            {
                yPos[layers[l][i].Key] = i * stepY;
            }
        }

        for (int iter = 0; iter < 8; iter++)
        {
            // Right-to-left: center parent nodes vertically around their children (mind-map root centering!).
            for (int l = maxLayer - 1; l >= 0; l--)
            {
                var desired = new float[layers[l].Count];
                for (int i = 0; i < layers[l].Count; i++)
                {
                    MindMapNodeItem u = layers[l][i];
                    List<string> kids = dagChildren[u.Key];
                    if (kids.Count > 0)
                    {
                        float sum = 0f;
                        foreach (string k in kids) sum += yPos[k];
                        desired[i] = sum / kids.Count;
                    }
                    else
                    {
                        desired[i] = yPos[u.Key];
                    }
                }
                ResolveLayerSpacing(desired, stepY);
                for (int i = 0; i < layers[l].Count; i++)
                {
                    yPos[layers[l][i].Key] = desired[i];
                }
            }

            // Left-to-right: pull leaf/child nodes smoothly toward their parents while keeping zero overlap.
            for (int l = 1; l <= maxLayer; l++)
            {
                var desired = new float[layers[l].Count];
                for (int i = 0; i < layers[l].Count; i++)
                {
                    MindMapNodeItem v = layers[l][i];
                    List<string> pars = dagParents[v.Key];
                    List<string> kids = dagChildren[v.Key];

                    float? pAvg = null;
                    if (pars.Count > 0)
                    {
                        float sum = 0f;
                        foreach (string p in pars) sum += yPos[p];
                        pAvg = sum / pars.Count;
                    }

                    float? cAvg = null;
                    if (kids.Count > 0)
                    {
                        float sum = 0f;
                        foreach (string c in kids) sum += yPos[c];
                        cAvg = sum / kids.Count;
                    }

                    desired[i] = pAvg is float pv && cAvg is float cv
                        ? 0.35f * pv + 0.65f * cv
                        : (pAvg ?? cAvg ?? yPos[v.Key]);
                }
                ResolveLayerSpacing(desired, stepY);
                for (int i = 0; i < layers[l].Count; i++)
                {
                    yPos[layers[l][i].Key] = desired[i];
                }
            }
        }

        // Final right-to-left centering pass so roots sit cleanly at the exact midpoint of their fan.
        for (int l = maxLayer - 1; l >= 0; l--)
        {
            var desired = new float[layers[l].Count];
            for (int i = 0; i < layers[l].Count; i++)
            {
                MindMapNodeItem u = layers[l][i];
                List<string> kids = dagChildren[u.Key];
                if (kids.Count > 0)
                {
                    float sum = 0f;
                    foreach (string k in kids) sum += yPos[k];
                    desired[i] = sum / kids.Count;
                }
                else
                {
                    desired[i] = yPos[u.Key];
                }
            }
            ResolveLayerSpacing(desired, stepY);
            for (int i = 0; i < layers[l].Count; i++)
            {
                yPos[layers[l][i].Key] = desired[i];
            }
        }

        // Normalize Y to start at originY and assign X per layer.
        float minY = float.MaxValue;
        float maxY = float.MinValue;
        foreach (MindMapNodeItem n in comp)
        {
            float y = yPos[n.Key];
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }

        foreach (MindMapNodeItem n in comp)
        {
            n.X = originX + n.Layer * (CardWidth + LayerGapX);
            n.Y = originY + (yPos[n.Key] - minY);
        }

        float compWidth = (maxLayer + 1) * CardWidth + maxLayer * LayerGapX;
        float compHeight = (maxY - minY) + CardHeight;
        return (compWidth, compHeight);
    }

    private static void SortLayerByBarycenter(
        List<MindMapNodeItem> layerNodes,
        Dictionary<string, List<string>> neighborMap,
        Dictionary<string, int> indexInLayer)
    {
        if (layerNodes.Count <= 1) return;

        var scored = new List<(MindMapNodeItem Node, double Barycenter, int OriginalIdx)>(layerNodes.Count);
        for (int i = 0; i < layerNodes.Count; i++)
        {
            MindMapNodeItem n = layerNodes[i];
            List<string> neighbors = neighborMap[n.Key];
            double score;
            if (neighbors.Count > 0)
            {
                double sum = 0;
                int cnt = 0;
                foreach (string nb in neighbors)
                {
                    if (indexInLayer.TryGetValue(nb, out int idx))
                    {
                        sum += idx;
                        cnt++;
                    }
                }
                score = cnt > 0 ? sum / cnt : i;
            }
            else
            {
                score = i;
            }
            scored.Add((n, score, i));
        }

        scored.Sort((a, b) =>
        {
            int c = a.Barycenter.CompareTo(b.Barycenter);
            if (c != 0) return c;
            return a.OriginalIdx.CompareTo(b.OriginalIdx);
        });

        for (int i = 0; i < scored.Count; i++)
        {
            layerNodes[i] = scored[i].Node;
        }
    }

    /// <summary>
    /// Pool-Adjacent-Violators (isotonic) spacing solver:
    /// guarantees desired[i+1] - desired[i] >= minStep while preserving each clumped block's
    /// exact center of mass (so parents stay centered rather than drifting downward).
    /// </summary>
    internal static void ResolveLayerSpacing(float[] y, float minStep)
    {
        int n = y.Length;
        if (n <= 1) return;

        // Transform to shifted values z[i] = y[i] - i * minStep; enforcing y[i+1] - y[i] >= minStep
        // is mathematically equivalent to enforcing monotonic non-decreasing z[0] <= z[1] <= ... <= z[n-1]!
        var blockSum = new float[n];
        var blockCnt = new int[n];
        int top = -1;

        for (int i = 0; i < n; i++)
        {
            float z = y[i] - i * minStep;
            top++;
            blockSum[top] = z;
            blockCnt[top] = 1;

            while (top > 0 && (blockSum[top - 1] / blockCnt[top - 1]) > (blockSum[top] / blockCnt[top]))
            {
                blockSum[top - 1] += blockSum[top];
                blockCnt[top - 1] += blockCnt[top];
                top--;
            }
        }

        int cursor = 0;
        for (int b = 0; b <= top; b++)
        {
            float avgZ = blockSum[b] / blockCnt[b];
            for (int k = 0; k < blockCnt[b]; k++)
            {
                y[cursor] = avgZ + cursor * minStep;
                cursor++;
            }
        }
    }

    private static string PickComponentHeadline(
        List<MindMapNodeItem> comp,
        Dictionary<string, List<int>> inAdj,
        Dictionary<string, List<int>> outAdj)
    {
        MindMapNodeItem best = comp
            .OrderBy(n => inAdj[n.Key].Count == 0 ? 0 : 1)
            .ThenByDescending(n => outAdj[n.Key].Count)
            .ThenBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase)
            .First();
        return best.DisplayName;
    }

    private static int StatusSortRank(ModLoadStatus? status) => status switch
    {
        ModLoadStatus.Failed => 0,
        ModLoadStatus.Loaded => 1,
        ModLoadStatus.AddedAtRuntime => 2,
        ModLoadStatus.Disabled => 3,
        ModLoadStatus.DisabledDuplicate => 4,
        ModLoadStatus.DiscoveredOnDiskOnly => 5,
        _ => 6,
    };

    public static string BuildMissingKey(string targetId) =>
        "missing:" + (targetId ?? string.Empty).Trim();
}
