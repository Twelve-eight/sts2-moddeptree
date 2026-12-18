using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ModDepTree.Core;

/// <summary>
/// Pure C# mod dependency graph analyzer.
/// Merges ModManager records, disk fallback manifests, and static PE AssemblyRefs;
/// detects all strongly connected cycle components (Tarjan SCC), case-sensitive ID mismatches,
/// missing/disabled/failed/outdated targets, implicit DLL dependencies, transitive risks,
/// reverse dependents, and flattened expandable tree rows.
/// </summary>
public static class DepGraphAnalyzer
{
    public static ModGraphReport Analyze(
        IEnumerable<ModRecord> engineRecords,
        IEnumerable<DiskManifestInfo>? diskManifests = null,
        Func<ModRecord, PeScanResult>? peScanner = null,
        IReadOnlySet<string>? hostIgnoredAssemblies = null,
        IEnumerable<string>? rootDirectories = null)
    {
        var report = new ModGraphReport { GeneratedAtUtc = DateTimeOffset.UtcNow };
        var mergedRecords = MergeEngineAndDiskRecords(engineRecords, diskManifests);

        // Identify shared/flat directories (>1 mod in same folder) or known mods root folders
        // so PE scan does not cross-attribute sibling mod DLLs.
        var dirModCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (ModRecord rec in mergedRecords)
        {
            string normDir = NormalizePath(rec.DirectoryPath);
            if (!string.IsNullOrEmpty(normDir))
            {
                dirModCounts[normDir] = dirModCounts.TryGetValue(normDir, out int c) ? c + 1 : 1;
            }
        }

        var normalizedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rootDirectories != null)
        {
            foreach (string root in rootDirectories)
            {
                string nr = NormalizePath(root);
                if (!string.IsNullOrEmpty(nr))
                {
                    normalizedRoots.Add(nr);
                }
            }
        }

        bool IsSharedOrRootDir(string? dirPath)
        {
            string norm = NormalizePath(dirPath);
            if (string.IsNullOrEmpty(norm)) return true;
            if (normalizedRoots.Contains(norm)) return true;
            if (dirModCounts.TryGetValue(norm, out int count) && count > 1) return true;
            string leaf = Path.GetFileName(norm);
            return string.Equals(leaf, "mods", StringComparison.OrdinalIgnoreCase)
                || string.Equals(leaf, "mods_STEAMTEST", StringComparison.OrdinalIgnoreCase);
        }

        peScanner ??= r => PeReferenceScanner.ScanModDirectory(
            r.DirectoryPath,
            r.Id,
            r.ExtraDlls,
            hostIgnoredAssemblies,
            scanTopLevelDirectoryDlls: !IsSharedOrRootDir(r.DirectoryPath));

        // 1. Static PE scan (if not already pre-populated by caller/tests) and build nodes.
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModRecord record in mergedRecords)
        {
            if (record.ScannedDllFiles.Count == 0 && record.PeExternalReferences.Count == 0 && !string.IsNullOrWhiteSpace(record.DirectoryPath))
            {
                PeScanResult scan = peScanner(record);
                foreach (string dll in scan.ScannedDllFiles)
                {
                    if (!record.ScannedDllFiles.Contains(dll, StringComparer.OrdinalIgnoreCase))
                        record.ScannedDllFiles.Add(dll);
                }
                foreach (string asm in scan.LocalAssemblyNames)
                {
                    if (!record.LocalAssemblyNames.Contains(asm, StringComparer.OrdinalIgnoreCase))
                        record.LocalAssemblyNames.Add(asm);
                }
                foreach (PeAssemblyRefInfo ext in scan.ExternalReferences)
                {
                    record.PeExternalReferences.Add(ext);
                }
                foreach (string warn in scan.Warnings)
                {
                    record.PeScanWarnings.Add(warn);
                }
            }

            string nodeKey = BuildUniqueNodeKey(record, usedKeys);
            var analysis = new ModNodeAnalysis
            {
                NodeKey = nodeKey,
                Record = record,
            };

            report.Nodes.Add(analysis);
            report.NodesByKey[nodeKey] = analysis;

            if (!string.IsNullOrWhiteSpace(record.Id))
            {
                if (!report.NodesById.TryGetValue(record.Id, out var idList))
                {
                    idList = new List<ModNodeAnalysis>();
                    report.NodesById[record.Id] = idList;
                }
                idList.Add(analysis);
            }
        }

        // 2. Build exact (Ordinal, matching host ModManager) and case-insensitive ID maps.
        var nodesByIdExact = new Dictionary<string, List<ModNodeAnalysis>>(StringComparer.Ordinal);
        foreach (ModNodeAnalysis node in report.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Record.Id)) continue;
            if (!nodesByIdExact.TryGetValue(node.Record.Id, out var list))
            {
                list = new List<ModNodeAnalysis>();
                nodesByIdExact[node.Record.Id] = list;
            }
            list.Add(node);
        }

        var bestByIdExact = new Dictionary<string, ModNodeAnalysis>(StringComparer.Ordinal);
        foreach (var kv in nodesByIdExact)
        {
            bestByIdExact[kv.Key] = PickPreferredCandidate(kv.Value);
        }

        var bestByIdIgnoreCase = new Dictionary<string, ModNodeAnalysis>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in report.NodesById)
        {
            bestByIdIgnoreCase[kv.Key] = PickPreferredCandidate(kv.Value);
        }

        // 3. Build AssemblyName -> Best ModNodeAnalysis lookup table.
        // Exact Mod ID ownership takes strict precedence over helper LocalAssemblyNames in other mod folders.
        var assemblyLookup = new Dictionary<string, ModNodeAnalysis>(StringComparer.OrdinalIgnoreCase);
        var protectedModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in bestByIdIgnoreCase)
        {
            assemblyLookup[kv.Key] = kv.Value;
            protectedModIds.Add(kv.Key);
        }

        foreach (ModNodeAnalysis node in report.Nodes)
        {
            foreach (string loaded in node.Record.LoadedAssemblyNames)
            {
                if (string.IsNullOrWhiteSpace(loaded)) continue;
                if (protectedModIds.Contains(loaded) && !string.Equals(loaded, node.Record.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!assemblyLookup.TryGetValue(loaded, out ModNodeAnalysis? existing) ||
                    StatusPriority(node.Record.LoadStatus) > StatusPriority(existing.Record.LoadStatus))
                {
                    assemblyLookup[loaded] = node;
                }
            }
        }

        foreach (ModNodeAnalysis node in report.Nodes)
        {
            foreach (string local in node.Record.LocalAssemblyNames)
            {
                if (string.IsNullOrWhiteSpace(local)) continue;
                if (protectedModIds.Contains(local) && !string.Equals(local, node.Record.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!assemblyLookup.TryGetValue(local, out ModNodeAnalysis? existing) ||
                    StatusPriority(node.Record.LoadStatus) > StatusPriority(existing.Record.LoadStatus))
                {
                    assemblyLookup[local] = node;
                }
            }
        }

        // 4. Build outgoing edges (Declared + Optional + Implicit PE AssemblyRefs).
        foreach (ModNodeAnalysis node in report.Nodes)
        {
            var declaredIdsExact = new HashSet<string>(StringComparer.Ordinal);
            var declaredIdsCi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var declaredTargetAsmNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddManifestDeps(IEnumerable<ModDependencySpec> specs)
            {
                foreach (ModDependencySpec spec in specs)
                {
                    if (string.IsNullOrWhiteSpace(spec.Id))
                    {
                        continue;
                    }
                    if (!declaredIdsExact.Add(spec.Id))
                    {
                        continue;
                    }
                    if (!spec.IsOptional)
                    {
                        declaredIdsCi.Add(spec.Id);
                    }

                    bool exactMatch = bestByIdExact.TryGetValue(spec.Id, out ModNodeAnalysis? target);
                    bool caseMismatch = false;
                    if (!exactMatch && bestByIdIgnoreCase.TryGetValue(spec.Id, out ModNodeAnalysis? ciTarget))
                    {
                        target = ciTarget;
                        caseMismatch = true;
                    }

                    var edge = new DependencyEdge
                    {
                        SourceNodeKey = node.NodeKey,
                        TargetId = spec.Id,
                        TargetNodeKey = target?.NodeKey,
                        TargetDisplayName = target?.Record.DisplayName,
                        TargetVersion = target?.Record.Version,
                        TargetStatus = target?.Record.LoadStatus,
                        MinVersion = spec.MinVersion,
                        IsOptional = spec.IsOptional,
                        Origin = spec.Origin,
                    };

                    if (caseMismatch && target != null)
                    {
                        edge.Issue = EdgeIssueKind.IdCaseMismatch;
                        edge.IssueDetail =
                            $"Case mismatch: declared '{spec.Id}' vs installed '{target.Record.Id}'. Host ModManager matches mod IDs case-sensitively (Ordinal), so this dependency will fail to resolve in-game.";
                    }
                    else
                    {
                        EvaluateDeclaredEdgeStatus(edge, target);
                    }

                    node.OutgoingEdges.Add(edge);

                    if (target != null && !spec.IsOptional)
                    {
                        declaredTargetAsmNames.Add(target.Record.Id);
                        foreach (string a in target.Record.LoadedAssemblyNames) declaredTargetAsmNames.Add(a);
                        foreach (string a in target.Record.LocalAssemblyNames) declaredTargetAsmNames.Add(a);
                    }
                }
            }

            AddManifestDeps(node.Record.DeclaredDependencies);
            AddManifestDeps(node.Record.OptionalDependencies);

            // Inspect static PE AssemblyRefs against declared dependencies.
            var seenImplicitTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PeAssemblyRefInfo peRef in node.Record.PeExternalReferences)
            {
                if (peRef.IsBundledInModDir)
                {
                    continue;
                }

                // Ignore self-reference by mod id or own assembly name.
                if (string.Equals(peRef.AssemblyName, node.Record.Id, StringComparison.OrdinalIgnoreCase) ||
                    node.Record.LocalAssemblyNames.Contains(peRef.AssemblyName, StringComparer.OrdinalIgnoreCase) ||
                    node.Record.LoadedAssemblyNames.Contains(peRef.AssemblyName, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                assemblyLookup.TryGetValue(peRef.AssemblyName, out ModNodeAnalysis? resolvedTarget);
                string canonicalTargetId = resolvedTarget?.Record.Id ?? peRef.AssemblyName;

                // Match against an already declared required edge? Mark as PE-verified!
                // W28e MDT-M3: A hard static PE AssemblyRef to an optional_dependencies entry still risks
                // FileNotFoundException/TypeLoadException when absent, so emit an implicit PE warning edge too.
                DependencyEdge? matchingDeclared = node.OutgoingEdges.FirstOrDefault(e =>
                    e.Origin != DependencyOrigin.PeAssemblyRef &&
                    !e.IsOptional &&
                    (string.Equals(e.TargetId, canonicalTargetId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.TargetId, peRef.AssemblyName, StringComparison.OrdinalIgnoreCase) ||
                     (resolvedTarget != null && string.Equals(e.TargetNodeKey, resolvedTarget.NodeKey, StringComparison.OrdinalIgnoreCase))));

                if (matchingDeclared != null)
                {
                    matchingDeclared.VerifiedByPeRef = true;
                    continue;
                }

                DependencyEdge? matchingOptional = node.OutgoingEdges.FirstOrDefault(e =>
                    e.Origin != DependencyOrigin.PeAssemblyRef &&
                    e.IsOptional &&
                    (string.Equals(e.TargetId, canonicalTargetId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.TargetId, peRef.AssemblyName, StringComparison.OrdinalIgnoreCase) ||
                     (resolvedTarget != null && string.Equals(e.TargetNodeKey, resolvedTarget.NodeKey, StringComparison.OrdinalIgnoreCase))));
                if (matchingOptional != null)
                {
                    matchingOptional.VerifiedByPeRef = true;
                }

                if (declaredIdsCi.Contains(canonicalTargetId) || declaredTargetAsmNames.Contains(peRef.AssemblyName))
                {
                    continue;
                }

                if (!seenImplicitTargets.Add(canonicalTargetId))
                {
                    continue;
                }

                var implicitEdge = new DependencyEdge
                {
                    SourceNodeKey = node.NodeKey,
                    TargetId = canonicalTargetId,
                    TargetNodeKey = resolvedTarget?.NodeKey,
                    TargetDisplayName = resolvedTarget?.Record.DisplayName,
                    TargetVersion = resolvedTarget?.Record.Version,
                    TargetStatus = resolvedTarget?.Record.LoadStatus,
                    IsOptional = false,
                    Origin = DependencyOrigin.PeAssemblyRef,
                    VerifiedByPeRef = true,
                    IsOptionalHardPeRef = matchingOptional != null,
                    OptionalCounterpartIssue = matchingOptional?.Issue,
                    SourceDllFile = peRef.SourceDllFile,
                    PeRefVersion = peRef.Version,
                };

                if (resolvedTarget == null)
                {
                    implicitEdge.Issue = EdgeIssueKind.ImplicitMissingTarget;
                    implicitEdge.IssueDetail = matchingOptional != null
                        ? $"DLL '{peRef.SourceDllFile}' has a hard static PE reference to optional_dependencies target '{peRef.AssemblyName}' ({peRef.Version}), which is not installed (unguarded CLR types will crash)."
                        : $"DLL '{peRef.SourceDllFile}' references '{peRef.AssemblyName}' ({peRef.Version}), not declared in manifest and no matching mod found.";
                }
                else
                {
                    implicitEdge.Issue = EdgeIssueKind.ImplicitUndeclared;
                    implicitEdge.IssueDetail = matchingOptional != null
                        ? $"DLL '{peRef.SourceDllFile}' has a hard static PE reference to optional_dependencies target '{resolvedTarget.Record.Id}' (status: {resolvedTarget.Record.LoadStatus}); guard with reflection or promote to required dependencies."
                        : resolvedTarget.Record.LoadStatus == ModLoadStatus.Loaded
                            ? $"DLL '{peRef.SourceDllFile}' implicitly references '{resolvedTarget.Record.Id}' ({peRef.AssemblyName}), missing from manifest dependencies."
                            : $"DLL '{peRef.SourceDllFile}' implicitly references '{resolvedTarget.Record.Id}' (status: {resolvedTarget.Record.LoadStatus}), missing from manifest dependencies.";
                }

                node.OutgoingEdges.Add(implicitEdge);
            }
        }

        // 5. Detect all cycles (including overlapping secondary cycles) via Tarjan SCC.
        DetectCyclesTarjan(report);

        // 6. Build reverse dependents map.
        foreach (ModNodeAnalysis node in report.Nodes)
        {
            foreach (DependencyEdge edge in node.OutgoingEdges)
            {
                if (edge.TargetNodeKey != null && report.NodesByKey.TryGetValue(edge.TargetNodeKey, out ModNodeAnalysis? target))
                {
                    bool alreadyAdded = target.ReverseDependents.Any(r =>
                        string.Equals(r.DependentNodeKey, node.NodeKey, StringComparison.OrdinalIgnoreCase) &&
                        r.Origin == edge.Origin);
                    if (!alreadyAdded)
                    {
                        target.ReverseDependents.Add(new ReverseDependentInfo(
                            node.NodeKey,
                            node.Record.Id,
                            node.Record.DisplayName,
                            node.Record.LoadStatus,
                            edge.Origin,
                            edge.IsOptional,
                            edge.MinVersion));
                    }
                }
            }
        }

        // 7. Compute transitive warnings (e.g. A depends on B, B is missing C or failed).
        ComputeTransitiveWarnings(report);

        // 8. Stable sort nodes.
        report.Nodes.Sort(static (a, b) =>
        {
            int sa = DisplaySortOrder(a.Record.LoadStatus).CompareTo(DisplaySortOrder(b.Record.LoadStatus));
            if (sa != 0) return sa;
            int g = b.Record.AffectsGameplay.CompareTo(a.Record.AffectsGameplay);
            if (g != 0) return g;
            int n = string.Compare(a.Record.DisplayName, b.Record.DisplayName, StringComparison.OrdinalIgnoreCase);
            if (n != 0) return n;
            return string.Compare(a.Record.Id, b.Record.Id, StringComparison.OrdinalIgnoreCase);
        });

        // 9. Compute summary counts.
        report.Summary = BuildSummary(report);
        return report;
    }

    private static List<ModRecord> MergeEngineAndDiskRecords(
        IEnumerable<ModRecord> engineRecords,
        IEnumerable<DiskManifestInfo>? diskManifests)
    {
        var merged = new List<ModRecord>();
        foreach (ModRecord rec in engineRecords)
        {
            merged.Add(rec);
        }

        if (diskManifests == null)
        {
            return merged;
        }

        foreach (DiskManifestInfo disk in diskManifests)
        {
            string diskDirNorm = NormalizePath(disk.DirectoryPath);
            bool diskHasId = !string.IsNullOrWhiteSpace(disk.Id)
                && !disk.Id.StartsWith("(broken-json:", StringComparison.OrdinalIgnoreCase)
                && !disk.Id.StartsWith("(unreadable:", StringComparison.OrdinalIgnoreCase);

            ModRecord? existing = merged.FirstOrDefault(r =>
            {
                if (!string.IsNullOrWhiteSpace(r.ManifestFilePath) &&
                    string.Equals(NormalizePath(r.ManifestFilePath), NormalizePath(disk.ManifestFilePath), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string rDirNorm = NormalizePath(r.DirectoryPath);
                bool sameDir = !string.IsNullOrEmpty(diskDirNorm) && string.Equals(rDirNorm, diskDirNorm, StringComparison.OrdinalIgnoreCase);
                if (!sameDir)
                {
                    return false;
                }

                if (diskHasId)
                {
                    return string.Equals(r.Id, disk.Id, StringComparison.OrdinalIgnoreCase);
                }

                // Missing-id / broken disk manifest must NOT be swallowed by a valid engine mod in the same folder.
                // Only merge if the existing record itself lacks a valid id.
                return string.IsNullOrWhiteSpace(r.Id) || string.Equals(r.Id, "(missing-id)", StringComparison.OrdinalIgnoreCase);
            });

            if (existing != null)
            {
                existing.FromDiskFallback = true;
                existing.ManifestFilePath ??= disk.ManifestFilePath;

                foreach (string extraDll in disk.ExtraDlls)
                {
                    if (!existing.ExtraDlls.Contains(extraDll, StringComparer.OrdinalIgnoreCase))
                        existing.ExtraDlls.Add(extraDll);
                }
                foreach (string extraPck in disk.ExtraPcks)
                {
                    if (!existing.ExtraPcks.Contains(extraPck, StringComparer.OrdinalIgnoreCase))
                        existing.ExtraPcks.Add(extraPck);
                }
                foreach (ModDependencySpec dep in disk.Dependencies)
                {
                    if (!existing.DeclaredDependencies.Any(d => string.Equals(d.Id, dep.Id, StringComparison.Ordinal)))
                        existing.DeclaredDependencies.Add(dep);
                }
                foreach (ModDependencySpec opt in disk.OptionalDependencies)
                {
                    if (!existing.OptionalDependencies.Any(d => string.Equals(d.Id, opt.Id, StringComparison.Ordinal)))
                        existing.OptionalDependencies.Add(opt);
                }
                foreach (string warn in disk.ParseWarnings)
                {
                    if (!existing.EngineErrors.Contains(warn, StringComparer.Ordinal))
                        existing.EngineErrors.Add(warn);
                }
            }
            else
            {
                string fallbackId = !string.IsNullOrWhiteSpace(disk.Id)
                    ? disk.Id!
                    : $"(missing-id:{Path.GetFileNameWithoutExtension(disk.ManifestFilePath)})";

                var rec = new ModRecord
                {
                    Id = fallbackId,
                    Name = disk.Name ?? fallbackId,
                    Author = disk.Author,
                    Description = disk.Description,
                    Version = disk.Version,
                    MinGameVersion = disk.MinGameVersion,
                    HasDll = disk.HasDll,
                    HasPck = disk.HasPck,
                    AffectsGameplay = disk.AffectsGameplay,
                    LoadStatus = ModLoadStatus.DiscoveredOnDiskOnly,
                    Source = disk.Source,
                    DirectoryPath = disk.DirectoryPath,
                    ManifestFilePath = disk.ManifestFilePath,
                    FromEngine = false,
                    FromDiskFallback = true,
                };

                rec.ExtraDlls.AddRange(disk.ExtraDlls);
                rec.ExtraPcks.AddRange(disk.ExtraPcks);
                rec.DeclaredDependencies.AddRange(disk.Dependencies);
                rec.OptionalDependencies.AddRange(disk.OptionalDependencies);
                if (!string.IsNullOrWhiteSpace(disk.ParseError))
                {
                    rec.EngineErrors.Add(disk.ParseError!);
                }
                rec.EngineErrors.AddRange(disk.ParseWarnings);

                merged.Add(rec);
            }
        }

        return merged;
    }

    private static void EvaluateDeclaredEdgeStatus(DependencyEdge edge, ModNodeAnalysis? target)
    {
        string role = edge.IsOptional ? "Optional mod" : "Required mod";

        if (target == null)
        {
            edge.Issue = EdgeIssueKind.MissingTarget;
            edge.IssueDetail = $"{role} '{edge.TargetId}' is not installed.";
            return;
        }

        switch (target.Record.LoadStatus)
        {
            case ModLoadStatus.Disabled:
            case ModLoadStatus.DisabledDuplicate:
                edge.Issue = EdgeIssueKind.TargetDisabled;
                edge.IssueDetail = $"{role} '{target.Record.Id}' is disabled ({target.Record.LoadStatus}).";
                return;
            case ModLoadStatus.Failed:
                edge.Issue = EdgeIssueKind.TargetFailed;
                edge.IssueDetail = $"{role} '{target.Record.Id}' failed to load.";
                return;
            case ModLoadStatus.AddedAtRuntime:
            case ModLoadStatus.DiscoveredOnDiskOnly:
            case ModLoadStatus.None:
                edge.Issue = EdgeIssueKind.TargetNotLoaded;
                edge.IssueDetail = $"{role} '{target.Record.Id}' is not loaded ({target.Record.LoadStatus}).";
                return;
        }

        // Target is Loaded; verify min_version if specified.
        if (!string.IsNullOrWhiteSpace(edge.MinVersion))
        {
            if (!SemVer.TryParse(edge.MinVersion, out SemVer? minSemVer))
            {
                edge.Issue = EdgeIssueKind.VersionUnparseable;
                edge.IssueDetail = $"Declared min_version '{edge.MinVersion}' cannot be parsed as SemVer.";
                return;
            }

            if (string.IsNullOrWhiteSpace(target.Record.Version))
            {
                edge.Issue = EdgeIssueKind.VersionUnparseable;
                edge.IssueDetail = $"Target '{target.Record.Id}' declares no version (requires >= {edge.MinVersion}).";
                return;
            }

            if (!SemVer.TryParse(target.Record.Version, out SemVer? actualSemVer))
            {
                edge.Issue = EdgeIssueKind.VersionUnparseable;
                edge.IssueDetail = $"Target '{target.Record.Id}' version '{target.Record.Version}' cannot be parsed as SemVer (requires >= {edge.MinVersion}).";
                return;
            }

            if (actualSemVer!.CompareTo(minSemVer!) < 0)
            {
                edge.Issue = EdgeIssueKind.VersionTooLow;
                edge.IssueDetail = $"Requires {target.Record.Id} >= {edge.MinVersion}, installed {target.Record.Version}.";
                return;
            }
        }

        edge.Issue = EdgeIssueKind.Ok;
        edge.IssueDetail = string.Empty;
    }

    /// <summary>
    /// Tarjan Strongly Connected Components (SCC) cycle detection over required declared edges.
    /// Captures all primary and overlapping secondary cycles (every node and every intra-SCC edge).
    /// </summary>
    private static void DetectCyclesTarjan(ModGraphReport report)
    {
        var indexMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lowlinkMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var onStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<ModNodeAnalysis>();
        int nextIndex = 0;

        static bool IsCycleCandidateEdge(DependencyEdge e) =>
            !e.IsOptional
            && e.Origin != DependencyOrigin.PeAssemblyRef
            && e.Issue != EdgeIssueKind.IdCaseMismatch
            && !string.IsNullOrEmpty(e.TargetNodeKey);

        void StrongConnect(ModNodeAnalysis v)
        {
            indexMap[v.NodeKey] = nextIndex;
            lowlinkMap[v.NodeKey] = nextIndex;
            nextIndex++;
            stack.Push(v);
            onStack.Add(v.NodeKey);

            foreach (DependencyEdge edge in v.OutgoingEdges)
            {
                if (!IsCycleCandidateEdge(edge)) continue;
                if (!report.NodesByKey.TryGetValue(edge.TargetNodeKey!, out ModNodeAnalysis? w)) continue;

                if (!indexMap.ContainsKey(w.NodeKey))
                {
                    StrongConnect(w);
                    lowlinkMap[v.NodeKey] = Math.Min(lowlinkMap[v.NodeKey], lowlinkMap[w.NodeKey]);
                }
                else if (onStack.Contains(w.NodeKey))
                {
                    lowlinkMap[v.NodeKey] = Math.Min(lowlinkMap[v.NodeKey], indexMap[w.NodeKey]);
                }
            }

            if (lowlinkMap[v.NodeKey] == indexMap[v.NodeKey])
            {
                var scc = new List<ModNodeAnalysis>();
                while (true)
                {
                    ModNodeAnalysis w = stack.Pop();
                    onStack.Remove(w.NodeKey);
                    scc.Add(w);
                    if (string.Equals(w.NodeKey, v.NodeKey, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }

                bool hasSelfLoop = scc.Count == 1 && scc[0].OutgoingEdges.Any(e =>
                    IsCycleCandidateEdge(e) &&
                    string.Equals(e.TargetNodeKey, scc[0].NodeKey, StringComparison.OrdinalIgnoreCase));

                if (scc.Count > 1 || hasSelfLoop)
                {
                    var sccKeys = new HashSet<string>(scc.Select(n => n.NodeKey), StringComparer.OrdinalIgnoreCase);
                    scc.Reverse(); // Discovery order

                    string chainSummary = BuildSccChainSummary(scc, sccKeys, report);

                    foreach (ModNodeAnalysis member in scc)
                    {
                        if (!member.CycleChains.Contains(chainSummary, StringComparer.Ordinal))
                        {
                            member.CycleChains.Add(chainSummary);
                        }

                        foreach (DependencyEdge edge in member.OutgoingEdges)
                        {
                            if (IsCycleCandidateEdge(edge) && sccKeys.Contains(edge.TargetNodeKey!))
                            {
                                edge.Issue = EdgeIssueKind.CircularDependency;
                                edge.IssueDetail = $"Circular dependency: {chainSummary}";
                            }
                        }
                    }
                }
            }
        }

        foreach (ModNodeAnalysis node in report.Nodes)
        {
            if (!indexMap.ContainsKey(node.NodeKey))
            {
                StrongConnect(node);
            }
        }

        // Incorporate engine-reported _circularDependencies even if partial/missing edges prevented graph closure.
        foreach (ModNodeAnalysis node in report.Nodes)
        {
            if (!string.IsNullOrWhiteSpace(node.Record.EngineCircularChain))
            {
                string tag = $"Engine: {node.Record.EngineCircularChain}";
                if (!node.CycleChains.Contains(tag, StringComparer.Ordinal))
                {
                    node.CycleChains.Add(tag);
                }
            }
        }
    }

    private static string BuildSccChainSummary(
        List<ModNodeAnalysis> scc,
        HashSet<string> sccKeys,
        ModGraphReport report)
    {
        if (scc.Count == 1)
        {
            return $"{scc[0].Record.Id} -> {scc[0].Record.Id}";
        }

        // Trace one readable cycle path inside the SCC and list all SCC members when overlapping cycles exist.
        var visited = new List<ModNodeAnalysis>();
        var visitedIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        ModNodeAnalysis? curr = scc[0];
        string? traced = null;

        while (curr != null)
        {
            if (visitedIdx.TryGetValue(curr.NodeKey, out int startIdx))
            {
                var slice = visited.Skip(startIdx).Select(n => n.Record.Id).Append(curr.Record.Id);
                traced = string.Join(" -> ", slice);
                break;
            }
            visitedIdx[curr.NodeKey] = visited.Count;
            visited.Add(curr);

            DependencyEdge? nextEdge = curr.OutgoingEdges.FirstOrDefault(e =>
                !e.IsOptional &&
                e.Origin != DependencyOrigin.PeAssemblyRef &&
                e.Issue != EdgeIssueKind.IdCaseMismatch &&
                !string.IsNullOrEmpty(e.TargetNodeKey) &&
                sccKeys.Contains(e.TargetNodeKey!));

            curr = nextEdge != null && report.NodesByKey.TryGetValue(nextEdge.TargetNodeKey!, out var nextNode)
                ? nextNode
                : null;
        }

        string allMembers = string.Join(", ", scc.Select(n => n.Record.Id));
        if (traced != null && visited.Count == scc.Count)
        {
            return traced;
        }

        return traced != null
            ? $"{traced} (SCC: {allMembers})"
            : $"SCC: {allMembers}";
    }

    private static void ComputeTransitiveWarnings(ModGraphReport report)
    {
        foreach (ModNodeAnalysis root in report.Nodes)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.NodeKey };
            var queue = new Queue<(ModNodeAnalysis Node, int Depth)>();

            foreach (DependencyEdge direct in root.OutgoingEdges)
            {
                if (direct.IsOptional) continue;
                if (direct.TargetNodeKey != null &&
                    report.NodesByKey.TryGetValue(direct.TargetNodeKey, out ModNodeAnalysis? child) &&
                    visited.Add(child.NodeKey))
                {
                    queue.Enqueue((child, 1));
                }
            }

            while (queue.Count > 0)
            {
                var (curr, depth) = queue.Dequeue();
                foreach (DependencyEdge sub in curr.OutgoingEdges)
                {
                    if (sub.IsOptional) continue;
                    if (sub.IsBlockingIssue)
                    {
                        string msg = $"{curr.Record.Id} -> {sub.TargetId} ({sub.Issue})";
                        if (!root.TransitiveWarnings.Contains(msg, StringComparer.Ordinal))
                        {
                            root.TransitiveWarnings.Add(msg);
                        }
                    }

                    if (sub.TargetNodeKey != null &&
                        report.NodesByKey.TryGetValue(sub.TargetNodeKey, out ModNodeAnalysis? next) &&
                        visited.Add(next.NodeKey))
                    {
                        queue.Enqueue((next, depth + 1));
                    }
                }
            }
        }
    }

    public static bool MatchesFilter(ModNodeAnalysis node, ModFilterTab tab, string? searchQuery)
    {
        bool tabMatch = tab switch
        {
            ModFilterTab.All => true,
            ModFilterTab.AffectsGameplay => node.Record.AffectsGameplay,
            ModFilterTab.DisabledOrAbnormal => node.IsAbnormal,
            ModFilterTab.MissingOrConflict => node.HasMissingOrConflict,
            _ => true,
        };

        if (!tabMatch)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(searchQuery))
        {
            return true;
        }

        string q = searchQuery.Trim();
        if (ContainsIgnoreCase(node.Record.Id, q) ||
            ContainsIgnoreCase(node.Record.Name, q) ||
            ContainsIgnoreCase(node.Record.Author, q) ||
            ContainsIgnoreCase(node.Record.DirectoryPath, q) ||
            ContainsIgnoreCase(node.Record.LoadStatus.ToString(), q))
        {
            return true;
        }

        foreach (DependencyEdge edge in node.OutgoingEdges)
        {
            if (ContainsIgnoreCase(edge.TargetId, q) ||
                ContainsIgnoreCase(edge.TargetDisplayName, q) ||
                ContainsIgnoreCase(edge.SourceDllFile, q))
            {
                return true;
            }
        }

        foreach (PeAssemblyRefInfo pe in node.Record.PeExternalReferences)
        {
            if (ContainsIgnoreCase(pe.AssemblyName, q))
            {
                return true;
            }
        }

        foreach (string err in node.Record.EngineErrors)
        {
            if (ContainsIgnoreCase(err, q))
            {
                return true;
            }
        }

        return false;
    }

    public static List<TreeRowView> BuildTreeRows(
        ModGraphReport report,
        ModFilterTab tab,
        string? searchQuery,
        ISet<string> expandedRowIds,
        int maxDepth = 12)
    {
        var rows = new List<TreeRowView>();
        foreach (ModNodeAnalysis root in report.Nodes)
        {
            if (!MatchesFilter(root, tab, searchQuery))
            {
                continue;
            }

            string rowId = root.NodeKey;
            bool hasChildren = root.OutgoingEdges.Count > 0;
            bool isExpanded = hasChildren && expandedRowIds.Contains(rowId);

            rows.Add(new TreeRowView(
                RowId: rowId,
                NodeKey: root.NodeKey,
                DisplayId: root.Record.Id,
                DisplayName: root.Record.DisplayName,
                Version: root.Record.Version,
                Depth: 0,
                TreePrefix: string.Empty,
                HasChildren: hasChildren,
                IsExpanded: isExpanded,
                IsCycleMarker: false,
                IsMissingPlaceholder: false,
                Status: root.Record.LoadStatus,
                AffectsGameplay: root.Record.AffectsGameplay,
                IncomingEdge: null,
                Analysis: root));

            if (isExpanded)
            {
                var ancestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.NodeKey };
                AppendChildren(report, root, rowId, string.Empty, 1, maxDepth, ancestors, expandedRowIds, rows);
            }
        }

        return rows;
    }

    private static void AppendChildren(
        ModGraphReport report,
        ModNodeAnalysis parent,
        string parentRowId,
        string ancestorIndent,
        int depth,
        int maxDepth,
        HashSet<string> ancestors,
        ISet<string> expandedRowIds,
        List<TreeRowView> rows)
    {
        if (depth > maxDepth)
        {
            return;
        }

        int count = parent.OutgoingEdges.Count;
        for (int i = 0; i < count; i++)
        {
            DependencyEdge edge = parent.OutgoingEdges[i];
            bool isLast = i == count - 1;
            string branch = ancestorIndent + (isLast ? "└─ " : "├─ ");
            string nextIndent = ancestorIndent + (isLast ? "   " : "│  ");
            string childRowId = $"{parentRowId}>{edge.TargetId}#{i}";

            ModNodeAnalysis? target = edge.TargetNodeKey != null && report.NodesByKey.TryGetValue(edge.TargetNodeKey, out var found)
                ? found
                : null;

            if (target == null)
            {
                rows.Add(new TreeRowView(
                    RowId: childRowId,
                    NodeKey: null,
                    DisplayId: edge.TargetId,
                    DisplayName: edge.TargetId,
                    Version: edge.PeRefVersion ?? edge.MinVersion,
                    Depth: depth,
                    TreePrefix: branch,
                    HasChildren: false,
                    IsExpanded: false,
                    IsCycleMarker: false,
                    IsMissingPlaceholder: true,
                    Status: null,
                    AffectsGameplay: null,
                    IncomingEdge: edge,
                    Analysis: null));
                continue;
            }

            bool isCycleHit = ancestors.Contains(target.NodeKey);
            bool hasChildren = !isCycleHit && depth < maxDepth && target.OutgoingEdges.Count > 0;
            bool isExpanded = hasChildren && expandedRowIds.Contains(childRowId);

            rows.Add(new TreeRowView(
                RowId: childRowId,
                NodeKey: target.NodeKey,
                DisplayId: target.Record.Id,
                DisplayName: target.Record.DisplayName,
                Version: target.Record.Version,
                Depth: depth,
                TreePrefix: branch,
                HasChildren: hasChildren,
                IsExpanded: isExpanded,
                IsCycleMarker: isCycleHit,
                IsMissingPlaceholder: false,
                Status: target.Record.LoadStatus,
                AffectsGameplay: target.Record.AffectsGameplay,
                IncomingEdge: edge,
                Analysis: target));

            if (isExpanded)
            {
                ancestors.Add(target.NodeKey);
                AppendChildren(report, target, childRowId, nextIndent, depth + 1, maxDepth, ancestors, expandedRowIds, rows);
                ancestors.Remove(target.NodeKey);
            }
        }
    }

    public static string FormatModDiagnosticText(ModNodeAnalysis node, bool isChinese)
    {
        var sb = new StringBuilder();
        ModRecord r = node.Record;
        sb.AppendLine($"=== {r.DisplayName} ({r.Id}) ===");
        sb.AppendLine(isChinese
            ? $"版本: {r.Version ?? "(未声明)"} | 作者: {r.Author ?? "(未知)"} | 最低游戏版本: {r.MinGameVersion ?? "(未声明)"}"
            : $"Version: {r.Version ?? "(none)"} | Author: {r.Author ?? "(unknown)"} | MinGameVersion: {r.MinGameVersion ?? "(none)"}");
        sb.AppendLine(isChinese
            ? $"加载状态: {r.LoadStatus} | 影响游戏内容: {(r.AffectsGameplay ? "是 (gameplay=1)" : "否 (gameplay=0)")}"
            : $"Status: {r.LoadStatus} | AffectsGameplay: {(r.AffectsGameplay ? "Yes (gameplay=1)" : "No (gameplay=0)")}");
        if (r.IsDisabledInSettings.HasValue)
        {
            sb.AppendLine(isChinese
                ? $"设置启用状态: {(r.IsDisabledInSettings.Value ? "已禁用" : "已启用")}{(r.HasPendingSettingsRestartChange ? " [重启后生效]" : "")}"
                : $"Settings Enabled: {(!r.IsDisabledInSettings.Value)}{(r.HasPendingSettingsRestartChange ? " [Restart Required]" : "")}");
        }
        sb.AppendLine(isChinese
            ? $"来源: {r.Source}{(r.WorkshopId.HasValue ? $" (WorkshopId={r.WorkshopId.Value})" : "")}"
            : $"Source: {r.Source}{(r.WorkshopId.HasValue ? $" (WorkshopId={r.WorkshopId.Value})" : "")}");
        sb.AppendLine(isChinese ? $"路径: {r.DirectoryPath}" : $"Path: {r.DirectoryPath}");

        sb.AppendLine();
        sb.AppendLine(isChinese ? "[依赖关系]" : "[Dependencies]");
        if (node.OutgoingEdges.Count == 0)
        {
            sb.AppendLine(isChinese ? "  (无依赖)" : "  (none)");
        }
        else
        {
            foreach (DependencyEdge e in node.OutgoingEdges)
            {
                string ver = string.IsNullOrWhiteSpace(e.MinVersion) ? "" : $" >= {e.MinVersion}";
                string opt = e.IsOptional ? " [optional]" : "";
                string originTag = e.Origin == DependencyOrigin.PeAssemblyRef ? " [PE-Implicit]" : (e.VerifiedByPeRef ? " [Manifest+PE]" : " [Manifest]");
                string targetVer = string.IsNullOrWhiteSpace(e.TargetVersion) ? "" : $" (installed {e.TargetVersion})";
                sb.AppendLine($"  - {e.TargetId}{ver}{opt}{originTag} => {e.Issue}{targetVer}{(string.IsNullOrEmpty(e.IssueDetail) ? "" : " | " + e.IssueDetail)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine(isChinese ? "[静态 PE AssemblyRefs]" : "[Static PE AssemblyRefs]");
        sb.AppendLine(isChinese
            ? $"  已扫描 DLL: {(r.ScannedDllFiles.Count > 0 ? string.Join(", ", r.ScannedDllFiles) : "(无)")}"
            : $"  Scanned DLLs: {(r.ScannedDllFiles.Count > 0 ? string.Join(", ", r.ScannedDllFiles) : "(none)")}");
        if (r.PeExternalReferences.Count == 0)
        {
            sb.AppendLine(isChinese ? "  (无非系统/非引擎外部程序集引用)" : "  (no non-system/engine assembly references)");
        }
        else
        {
            foreach (PeAssemblyRefInfo pe in r.PeExternalReferences)
            {
                string bundled = pe.IsBundledInModDir ? " [bundled-local]" : "";
                sb.AppendLine($"  - {pe.AssemblyName} v{pe.Version} (from {pe.SourceDllFile}){bundled}");
            }
        }
        foreach (string warn in r.PeScanWarnings)
        {
            sb.AppendLine($"  ! {warn}");
        }

        sb.AppendLine();
        sb.AppendLine(isChinese ? "[反向依赖 (被谁依赖)]" : "[Reverse Dependents]");
        if (node.ReverseDependents.Count == 0)
        {
            sb.AppendLine(isChinese ? "  (无)" : "  (none)");
        }
        else
        {
            foreach (ReverseDependentInfo rev in node.ReverseDependents)
            {
                string req = string.IsNullOrWhiteSpace(rev.RequiredMinVersion) ? "" : $" (>= {rev.RequiredMinVersion})";
                string tag = rev.Origin == DependencyOrigin.PeAssemblyRef ? " [PE-Implicit]" : (rev.IsOptional ? " [optional]" : "");
                sb.AppendLine($"  - {rev.DependentDisplayName} ({rev.DependentId}) [{rev.DependentStatus}]{req}{tag}");
            }
        }

        if (node.CycleChains.Count > 0 || node.TransitiveWarnings.Count > 0 || r.EngineErrors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(isChinese ? "[错误与传递警告]" : "[Errors & Transitive Warnings]");
            foreach (string c in node.CycleChains) sb.AppendLine($"  [CYCLE] {c}");
            foreach (string tw in node.TransitiveWarnings) sb.AppendLine($"  [TRANSITIVE] {tw}");
            foreach (string err in r.EngineErrors) sb.AppendLine($"  [ERROR] {err}");
        }

        return sb.ToString();
    }

    public static string FormatFullReportText(ModGraphReport report, bool isChinese)
    {
        var sb = new StringBuilder();
        ModGraphSummary s = report.Summary;
        sb.AppendLine(isChinese ? "===== ModDepTree 完整依赖诊断报告 =====" : "===== ModDepTree Full Dependency Report =====");
        sb.AppendLine($"GeneratedAtUtc: {report.GeneratedAtUtc:O}");
        sb.AppendLine(isChinese
            ? $"总计: {s.TotalDiscovered} | 已加载: {s.LoadedCount} (影响游戏 G1={s.LoadedGameplayCount}, 纯辅助 G0={s.LoadedNonGameplayCount}) | 未启用: {s.DisabledCount} | 重复禁用: {s.DisabledDuplicateCount} | 失败: {s.FailedCount} | 仅磁盘: {s.DiskOnlyCount} | 未知状态: {s.NoneStateCount}"
            : $"Total: {s.TotalDiscovered} | Loaded: {s.LoadedCount} (G1={s.LoadedGameplayCount}, G0={s.LoadedNonGameplayCount}) | Disabled: {s.DisabledCount} | Duplicate: {s.DisabledDuplicateCount} | Failed: {s.FailedCount} | DiskOnly: {s.DiskOnlyCount} | None: {s.NoneStateCount}");
        sb.AppendLine(isChinese
            ? $"问题统计: 报错Mod={s.EngineErrorModCount} | 缺失依赖边={s.MissingDependencyEdgeCount} | 版本异常边={s.VersionMismatchEdgeCount} | 大小写不匹配边={s.CaseMismatchEdgeCount} | 循环依赖节点={s.CycleNodeCount} | 隐式DLL依赖边={s.ImplicitPeEdgeCount}"
            : $"Issues: ErrorMods={s.EngineErrorModCount} | MissingEdges={s.MissingDependencyEdgeCount} | VersionEdges={s.VersionMismatchEdgeCount} | CaseMismatchEdges={s.CaseMismatchEdgeCount} | CycleNodes={s.CycleNodeCount} | ImplicitPeEdges={s.ImplicitPeEdgeCount}");
        sb.AppendLine();

        foreach (ModNodeAnalysis node in report.Nodes)
        {
            sb.AppendLine(FormatModDiagnosticText(node, isChinese));
        }

        return sb.ToString();
    }

    private static ModGraphSummary BuildSummary(ModGraphReport report)
    {
        int loaded = 0, loadedG1 = 0, loadedG0 = 0;
        int disabled = 0, dup = 0, failed = 0, runtimeAdded = 0, diskOnly = 0, noneState = 0;
        int engineErrorMods = 0, missingEdges = 0, versionEdges = 0, caseEdges = 0;
        int cycleNodes = 0, implicitEdges = 0, abnormalMods = 0;

        foreach (ModNodeAnalysis n in report.Nodes)
        {
            switch (n.Record.LoadStatus)
            {
                case ModLoadStatus.Loaded:
                    loaded++;
                    if (n.Record.AffectsGameplay) loadedG1++;
                    else loadedG0++;
                    break;
                case ModLoadStatus.Disabled:
                    disabled++;
                    break;
                case ModLoadStatus.DisabledDuplicate:
                    dup++;
                    break;
                case ModLoadStatus.Failed:
                    failed++;
                    break;
                case ModLoadStatus.AddedAtRuntime:
                    runtimeAdded++;
                    break;
                case ModLoadStatus.DiscoveredOnDiskOnly:
                    diskOnly++;
                    break;
                case ModLoadStatus.None:
                    noneState++;
                    break;
            }

            if (n.HasEngineErrors) engineErrorMods++;
            if (n.HasCycle) cycleNodes++;
            if (n.IsAbnormal) abnormalMods++;

            foreach (DependencyEdge e in n.OutgoingEdges)
            {
                if (!e.IsOptional)
                {
                    if (e.Issue == EdgeIssueKind.MissingTarget) missingEdges++;
                    if (e.Issue is EdgeIssueKind.VersionTooLow or EdgeIssueKind.VersionUnparseable) versionEdges++;
                    if (e.Issue == EdgeIssueKind.IdCaseMismatch) caseEdges++;
                }
                if (e.Issue is EdgeIssueKind.ImplicitUndeclared or EdgeIssueKind.ImplicitMissingTarget) implicitEdges++;
            }
        }

        return new ModGraphSummary
        {
            TotalDiscovered = report.Nodes.Count,
            LoadedCount = loaded,
            LoadedGameplayCount = loadedG1,
            LoadedNonGameplayCount = loadedG0,
            DisabledCount = disabled,
            DisabledDuplicateCount = dup,
            FailedCount = failed,
            AddedAtRuntimeCount = runtimeAdded,
            DiskOnlyCount = diskOnly,
            NoneStateCount = noneState,
            EngineErrorModCount = engineErrorMods,
            MissingDependencyEdgeCount = missingEdges,
            VersionMismatchEdgeCount = versionEdges,
            CaseMismatchEdgeCount = caseEdges,
            CycleNodeCount = cycleNodes,
            ImplicitPeEdgeCount = implicitEdges,
            AbnormalModCount = abnormalMods,
        };
    }

    private static ModNodeAnalysis PickPreferredCandidate(List<ModNodeAnalysis> candidates)
    {
        ModNodeAnalysis best = candidates[0];
        for (int i = 1; i < candidates.Count; i++)
        {
            if (StatusPriority(candidates[i].Record.LoadStatus) > StatusPriority(best.Record.LoadStatus))
            {
                best = candidates[i];
            }
        }
        return best;
    }

    private static int StatusPriority(ModLoadStatus status) => status switch
    {
        ModLoadStatus.Loaded => 60,
        ModLoadStatus.AddedAtRuntime => 50,
        ModLoadStatus.Failed => 40,
        ModLoadStatus.Disabled => 30,
        ModLoadStatus.DisabledDuplicate => 20,
        ModLoadStatus.DiscoveredOnDiskOnly => 10,
        _ => 0,
    };

    private static int DisplaySortOrder(ModLoadStatus status) => status switch
    {
        ModLoadStatus.Failed => 0,
        ModLoadStatus.Loaded => 1,
        ModLoadStatus.Disabled => 2,
        ModLoadStatus.DisabledDuplicate => 3,
        ModLoadStatus.AddedAtRuntime => 4,
        ModLoadStatus.DiscoveredOnDiskOnly => 5,
        _ => 6,
    };

    private static string BuildUniqueNodeKey(ModRecord record, HashSet<string> usedKeys)
    {
        string baseKey = $"{(record.Id ?? string.Empty).Trim().ToLowerInvariant()}|{(int)record.Source}|{NormalizePath(record.DirectoryPath)}";
        if (usedKeys.Add(baseKey))
        {
            return baseKey;
        }
        int suffix = 2;
        while (!usedKeys.Add($"{baseKey}#{suffix}"))
        {
            suffix++;
        }
        return $"{baseKey}#{suffix}";
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
        }
        catch
        {
            return path.Trim().TrimEnd('\\', '/').Replace('\\', '/');
        }
    }

    private static bool ContainsIgnoreCase(string? text, string query) =>
        !string.IsNullOrEmpty(text) && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
}
