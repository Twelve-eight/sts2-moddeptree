using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using ModDepTree.Core;

namespace ModDepTree.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static int Main(string[] args)
    {
        string? builtModDll = null;
        string? modManifestPath = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--mod-dll") builtModDll = args[i + 1];
            if (args[i] == "--manifest") modManifestPath = args[i + 1];
        }

        Console.WriteLine("=== ModDepTree Core Unit & Regression Test Suite ===");

        TestSemVerParsingAndHostStrictFlag();
        TestStatusMergeDuplicateDiskFallbackAndNonModRejection();
        TestMissingDisabledFailedOptionalAndTransitiveWarnings();
        TestCaseSensitiveIdMismatchAndAssemblyOwnership();
        TestTarjanOverlappingCyclesAndSelfLoopAndSafeTreeTruncation();
        TestFlatSharedDirectoryPeIsolationAndBadManifestPreservation();
        TestHostLibraryFilteringInPeScanner();
        TestReverseDependentsAndFiltersAndTreePrefixes();
        TestMainMenuGameplayCountIdempotencyAndHoverErrorsAndBbcodeSafety();
        TestMindMapLayoutEngineAndHighlightChains();
        TestRealPeAssemblyRefScanning(builtModDll, modManifestPath);

        Console.WriteLine($"=== Summary: {_passed} passed, {_failed} failed ===");
        return _failed == 0 ? 0 : 1;
    }

    private static void Assert(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        else
        {
            _failed++;
            Console.Error.WriteLine($"[FAIL] {name}{(string.IsNullOrEmpty(detail) ? "" : " :: " + detail)}");
        }
    }

    private static void TestSemVerParsingAndHostStrictFlag()
    {
        Assert("SemVer parses standard 3-part (host-strict)",
            SemVer.TryParse("3.4.5", out var v345) && v345!.Major == 3 && v345.Minor == 4 && v345.Patch == 5 && v345.IsHostStrictSemVer);
        Assert("SemVer parses lowercase v-prefix (host-strict)",
            SemVer.TryParse("v1.2.0", out var v120) && v120!.Major == 1 && v120.Minor == 2 && v120.IsHostStrictSemVer);
        Assert("SemVer flags uppercase V-prefix as non-host-strict (m5)",
            SemVer.TryParse("V1.2.0", out var capV) && !capV!.IsHostStrictSemVer);
        Assert("SemVer flags 2-part and 4-part as non-host-strict (m5)",
            SemVer.TryParse("1.2", out var twoPart) && !twoPart!.IsHostStrictSemVer &&
            SemVer.TryParse("1.2.3.4", out var fourPart) && !fourPart!.IsHostStrictSemVer);
        Assert("SemVer parses prerelease < release",
            SemVer.TryParse("1.0.0-beta.2", out var beta2) &&
            SemVer.TryParse("1.0.0-beta.10", out var beta10) &&
            SemVer.TryParse("1.0.0", out var rel) &&
            beta2!.CompareTo(beta10!) < 0 &&
            beta10!.CompareTo(rel!) < 0);
        Assert("SemVer ignores build metadata",
            SemVer.TryParse("2.1.0+abc", out var m1) &&
            SemVer.TryParse("2.1.0+xyz", out var m2) &&
            m1!.CompareTo(m2!) == 0);
        Assert("SemVer rejects invalid string", !SemVer.TryParse("not-a-version", out _));
        Assert("SemVer compares 3.1.9 < 3.4.5",
            SemVer.TryParse("3.1.9", out var oldVer) &&
            SemVer.TryParse("3.4.5", out var newVer) &&
            oldVer!.CompareTo(newVer!) < 0);
    }

    private static void TestStatusMergeDuplicateDiskFallbackAndNonModRejection()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "moddeptree-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            string localBaseDir = Path.Combine(tempRoot, "BaseLibLocal");
            string workshopBaseDir = Path.Combine(tempRoot, "BaseLibWorkshop");
            string brokenDir = Path.Combine(tempRoot, "BrokenJsonMod");
            string missingIdDir = Path.Combine(tempRoot, "MissingIdMod");
            string npmDir = Path.Combine(tempRoot, "ToolingSubdir");
            Directory.CreateDirectory(localBaseDir);
            Directory.CreateDirectory(workshopBaseDir);
            Directory.CreateDirectory(brokenDir);
            Directory.CreateDirectory(missingIdDir);
            Directory.CreateDirectory(npmDir);

            // Local BaseLib manifest with optional_dependencies
            File.WriteAllText(Path.Combine(localBaseDir, "BaseLib.json"), """
            {
              "id": "BaseLib",
              "name": "BaseLib",
              "version": "3.4.5",
              "has_dll": true,
              "dependencies": [],
              "optional_dependencies": [{"id": "OptionalHelper", "min_version": "0.1.0"}]
            }
            """);

            // Broken JSON with mod keyword -> recovered by DiskManifestScanner
            File.WriteAllText(Path.Combine(brokenDir, "BrokenMod.json"), "{ \"id\": \"BrokenMod\", \"has_dll\": true, ");

            // Missing 'id' manifest -> recovered by DiskManifestScanner
            File.WriteAllText(Path.Combine(missingIdDir, "NoId.json"), """
            {
              "name": "Forgot ID Mod",
              "author": "Tester",
              "has_dll": true
            }
            """);

            // Unrelated localization JSON and package.json / npm-style JSON -> MUST be ignored (m4)
            File.WriteAllText(Path.Combine(tempRoot, "cards.json"), "{ \"STRIKE.title\": \"Strike\" }");
            File.WriteAllText(Path.Combine(npmDir, "package.json"), """
            {
              "name": "some-tool",
              "version": "1.0.0",
              "author": "dev",
              "description": "not a mod",
              "scripts": { "build": "tsc" },
              "dependencies": { "lodash": "^4.17.21" }
            }
            """);
            File.WriteAllText(Path.Combine(npmDir, "tool-meta.json"), """
            {
              "id": "tool-meta",
              "name": "Some Tool",
              "version": "1.0.0",
              "dependencies": { "chalk": "^5.0.0" },
              "devDependencies": { "vitest": "^1.0.0" }
            }
            """);

            var engineRecords = new List<ModRecord>
            {
                new()
                {
                    Id = "BaseLib",
                    Name = "BaseLib",
                    Version = "3.4.5",
                    LoadStatus = ModLoadStatus.Loaded,
                    Source = ModSourceKind.ModsDirectory,
                    DirectoryPath = localBaseDir,
                    AffectsGameplay = false,
                    FromEngine = true,
                },
                new()
                {
                    Id = "BaseLib",
                    Name = "BaseLib",
                    Version = "3.3.6",
                    LoadStatus = ModLoadStatus.DisabledDuplicate,
                    Source = ModSourceKind.SteamWorkshop,
                    DirectoryPath = workshopBaseDir,
                    WorkshopId = 123456789UL,
                    AffectsGameplay = false,
                    FromEngine = true,
                },
                new()
                {
                    Id = "DisabledMod",
                    Name = "Disabled Mod",
                    Version = "1.0.0",
                    LoadStatus = ModLoadStatus.Disabled,
                    Source = ModSourceKind.ModsDirectory,
                    DirectoryPath = Path.Combine(tempRoot, "DisabledMod"),
                    IsDisabledInSettings = false,
                    AffectsGameplay = true,
                    FromEngine = true,
                },
                new()
                {
                    Id = "PendingNoneMod",
                    Name = "Pending None",
                    Version = "1.0.0",
                    LoadStatus = ModLoadStatus.None,
                    Source = ModSourceKind.ModsDirectory,
                    DirectoryPath = Path.Combine(tempRoot, "PendingNoneMod"),
                    AffectsGameplay = false,
                    FromEngine = true,
                },
                new()
                {
                    Id = "ConsumerMod",
                    Name = "Consumer Mod",
                    Version = "1.0.0",
                    LoadStatus = ModLoadStatus.Loaded,
                    Source = ModSourceKind.ModsDirectory,
                    DirectoryPath = Path.Combine(tempRoot, "ConsumerMod"),
                    AffectsGameplay = true,
                    FromEngine = true,
                },
            };
            engineRecords[4].DeclaredDependencies.Add(new ModDependencySpec("BaseLib", "3.4.0", false, DependencyOrigin.Manifest));

            var diskManifests = DiskManifestScanner.ScanRootDirectory(tempRoot, ModSourceKind.ModsDirectory);
            var report = DepGraphAnalyzer.Analyze(engineRecords, diskManifests, peScanner: _ => new PeScanResult());

            Assert("Both Local and Workshop duplicate BaseLib entries preserved",
                report.NodesById.TryGetValue("BaseLib", out var baseList) && baseList.Count == 2);
            Assert("ConsumerMod resolves BaseLib dependency to Loaded v3.4.5 (not DisabledDuplicate v3.3.6)",
                report.NodesById["ConsumerMod"][0].OutgoingEdges.Single(e => e.TargetId == "BaseLib").Issue == EdgeIssueKind.Ok &&
                report.NodesById["ConsumerMod"][0].OutgoingEdges.Single(e => e.TargetId == "BaseLib").TargetVersion == "3.4.5");
            Assert("Local BaseLib enriched with optional_dependencies from disk JSON",
                baseList!.Single(n => n.Record.LoadStatus == ModLoadStatus.Loaded)
                    .OutgoingEdges.Any(e => e.TargetId == "OptionalHelper" && e.IsOptional));
            Assert("Broken JSON recovered as DiscoveredOnDiskOnly with error",
                report.Nodes.Any(n => n.Record.LoadStatus == ModLoadStatus.DiscoveredOnDiskOnly &&
                                      n.Record.Id.Contains("broken-json", StringComparison.OrdinalIgnoreCase) &&
                                      n.Record.EngineErrors.Count > 0));
            Assert("Missing-id manifest recovered as DiscoveredOnDiskOnly with error",
                report.Nodes.Any(n => n.Record.LoadStatus == ModLoadStatus.DiscoveredOnDiskOnly &&
                                      n.Record.Name == "Forgot ID Mod" &&
                                      n.Record.EngineErrors.Any(err => err.Contains("missing required 'id'", StringComparison.OrdinalIgnoreCase))));
            Assert("Unrelated localization, package.json, and object-dependency tool JSON ignored (m4)",
                !report.Nodes.Any(n => n.Record.Id.Contains("cards", StringComparison.OrdinalIgnoreCase) ||
                                       n.Record.Id.Contains("some-tool", StringComparison.OrdinalIgnoreCase) ||
                                       n.Record.Id.Contains("tool-meta", StringComparison.OrdinalIgnoreCase)));
            Assert("Pending restart state detected on DisabledMod",
                report.NodesById["DisabledMod"][0].Record.HasPendingSettingsRestartChange);
            Assert("Summary counts accurate including NoneStateCount & EngineErrorModCount (M4/m6)",
                report.Summary.LoadedCount == 2 &&
                report.Summary.DisabledCount == 1 &&
                report.Summary.DisabledDuplicateCount == 1 &&
                report.Summary.NoneStateCount == 1 &&
                report.Summary.DiskOnlyCount == 2 &&
                report.Summary.EngineErrorModCount == 2 &&
                report.Summary.MissingDependencyEdgeCount == 0); // OptionalHelper is optional!
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestMissingDisabledFailedOptionalAndTransitiveWarnings()
    {
        var libOld = new ModRecord
        {
            Id = "LibOld",
            Version = "1.0.0",
            LoadStatus = ModLoadStatus.Loaded,
            Source = ModSourceKind.ModsDirectory,
            DirectoryPath = "G:/fake/LibOld",
        };
        var libDisabled = new ModRecord
        {
            Id = "LibDisabled",
            Version = "2.0.0",
            LoadStatus = ModLoadStatus.Disabled,
            Source = ModSourceKind.ModsDirectory,
            DirectoryPath = "G:/fake/LibDisabled",
        };
        var midFail = new ModRecord
        {
            Id = "MidMod",
            Version = "1.0.0",
            LoadStatus = ModLoadStatus.Failed,
            Source = ModSourceKind.ModsDirectory,
            DirectoryPath = "G:/fake/MidMod",
        };
        midFail.DeclaredDependencies.Add(new ModDependencySpec("MissingCore", "1.0.0", false, DependencyOrigin.Manifest));

        var topMod = new ModRecord
        {
            Id = "TopMod",
            Version = "1.0.0",
            LoadStatus = ModLoadStatus.Failed,
            Source = ModSourceKind.ModsDirectory,
            DirectoryPath = "G:/fake/TopMod",
        };
        topMod.DeclaredDependencies.Add(new ModDependencySpec("LibOld", "1.5.0", false, DependencyOrigin.Manifest));
        topMod.DeclaredDependencies.Add(new ModDependencySpec("LibDisabled", null, false, DependencyOrigin.Manifest));
        topMod.DeclaredDependencies.Add(new ModDependencySpec("MidMod", null, false, DependencyOrigin.Manifest));
        topMod.DeclaredDependencies.Add(new ModDependencySpec("CompletelyMissing", null, false, DependencyOrigin.Manifest));
        topMod.OptionalDependencies.Add(new ModDependencySpec("OptionalAbsent", "1.0.0", true, DependencyOrigin.OptionalManifest));
        topMod.OptionalDependencies.Add(new ModDependencySpec("LibOld", "9.9.9", true, DependencyOrigin.OptionalManifest));

        var report = DepGraphAnalyzer.Analyze(new[] { libOld, libDisabled, midFail, topMod }, null, _ => new PeScanResult());
        var top = report.NodesById["TopMod"][0];

        Assert("VersionTooLow detected (1.0.0 < 1.5.0)",
            top.OutgoingEdges.Single(e => e.TargetId == "LibOld" && !e.IsOptional).Issue == EdgeIssueKind.VersionTooLow);
        Assert("TargetDisabled detected",
            top.OutgoingEdges.Single(e => e.TargetId == "LibDisabled").Issue == EdgeIssueKind.TargetDisabled);
        Assert("TargetFailed detected",
            top.OutgoingEdges.Single(e => e.TargetId == "MidMod").Issue == EdgeIssueKind.TargetFailed);
        Assert("MissingTarget detected",
            top.OutgoingEdges.Single(e => e.TargetId == "CompletelyMissing").Issue == EdgeIssueKind.MissingTarget);
        Assert("Optional missing dep is non-blocking, labelled Optional mod, and excluded from MissingDependencyEdgeCount (M8)",
            top.OutgoingEdges.Single(e => e.TargetId == "OptionalAbsent") is { IsOptional: true, IsBlockingIssue: false } optEdge &&
            optEdge.IssueDetail.StartsWith("Optional mod", StringComparison.Ordinal) &&
            report.Summary.MissingDependencyEdgeCount == 2 && // MissingCore + CompletelyMissing only
            report.Summary.VersionMismatchEdgeCount == 1);     // Only required LibOld >= 1.5.0
        Assert("Transitive warning propagated from MidMod -> MissingCore to TopMod",
            top.TransitiveWarnings.Any(w => w.Contains("MidMod -> MissingCore", StringComparison.Ordinal)));
    }

    private static void TestCaseSensitiveIdMismatchAndAssemblyOwnership()
    {
        // M10: Host ModManager compares IDs case-sensitively (Ordinal).
        var baseLib = new ModRecord
        {
            Id = "BaseLib",
            Name = "BaseLib",
            Version = "3.4.5",
            LoadStatus = ModLoadStatus.Loaded,
            DirectoryPath = "G:/fake/BaseLib",
        };
        var wrongCase = new ModRecord
        {
            Id = "WrongCaseConsumer",
            Version = "1.0.0",
            LoadStatus = ModLoadStatus.Failed,
            DirectoryPath = "G:/fake/WrongCase",
        };
        wrongCase.DeclaredDependencies.Add(new ModDependencySpec("baselib", "3.0.0", false, DependencyOrigin.Manifest));

        // m3: Exact Mod ID ownership (Alpha, Disabled) must NOT be hijacked by Beta's helper LocalAssemblyNames ("Alpha")
        var alpha = new ModRecord
        {
            Id = "Alpha",
            Name = "Real Alpha Mod",
            Version = "1.0.0",
            LoadStatus = ModLoadStatus.Disabled,
            DirectoryPath = "G:/fake/Alpha",
        };
        var beta = new ModRecord
        {
            Id = "Beta",
            Name = "Beta With Helper DLL",
            Version = "1.0.0",
            LoadStatus = ModLoadStatus.Loaded,
            DirectoryPath = "G:/fake/Beta",
        };
        beta.LocalAssemblyNames.Add("Alpha"); // Helper DLL inside Beta folder with same name as Alpha mod
        var gamma = new ModRecord
        {
            Id = "Gamma",
            Name = "Gamma Consumer",
            Version = "1.0.0",
            LoadStatus = ModLoadStatus.Loaded,
            DirectoryPath = "G:/fake/Gamma",
        };
        gamma.ScannedDllFiles.Add("Gamma.dll");
        gamma.PeExternalReferences.Add(new PeAssemblyRefInfo("Alpha", "1.0.0.0", "Gamma.dll"));

        var report = DepGraphAnalyzer.Analyze(new[] { baseLib, wrongCase, alpha, beta, gamma }, null, _ => new PeScanResult());

        var wrongEdge = report.NodesById["WrongCaseConsumer"][0].OutgoingEdges.Single(e => e.TargetId == "baselib");
        Assert("Case-mismatch declared dependency flagged as IdCaseMismatch blocking issue (M10)",
            wrongEdge.Issue == EdgeIssueKind.IdCaseMismatch &&
            wrongEdge.IsBlockingIssue &&
            wrongEdge.IssueDetail.Contains("case-sensitively", StringComparison.OrdinalIgnoreCase) &&
            report.Summary.CaseMismatchEdgeCount == 1);

        var gammaEdge = report.NodesById["Gamma"][0].OutgoingEdges.Single(e => e.Origin == DependencyOrigin.PeAssemblyRef);
        Assert("PE assemblyLookup preserves exact Mod ID Alpha over Beta helper LocalAssemblyNames (m3)",
            gammaEdge.TargetId == "Alpha" &&
            gammaEdge.TargetNodeKey == report.NodesById["Alpha"][0].NodeKey);
    }

    private static void TestTarjanOverlappingCyclesAndSelfLoopAndSafeTreeTruncation()
    {
        // Figure-8 overlapping cycles: A <-> B and B <-> C (all 3 nodes & 4 edges in one SCC), plus self-loop Self -> Self (m2)
        var a = new ModRecord { Id = "ModA", Version = "1.0.0", LoadStatus = ModLoadStatus.Failed, DirectoryPath = "G:/fake/A" };
        var b = new ModRecord { Id = "ModB", Version = "1.0.0", LoadStatus = ModLoadStatus.Failed, DirectoryPath = "G:/fake/B" };
        var c = new ModRecord { Id = "ModC", Version = "1.0.0", LoadStatus = ModLoadStatus.Failed, DirectoryPath = "G:/fake/C" };
        var self = new ModRecord { Id = "SelfLoop", Version = "1.0.0", LoadStatus = ModLoadStatus.Failed, DirectoryPath = "G:/fake/Self" };

        a.DeclaredDependencies.Add(new ModDependencySpec("ModB", null, false, DependencyOrigin.Manifest));
        b.DeclaredDependencies.Add(new ModDependencySpec("ModA", null, false, DependencyOrigin.Manifest));
        b.DeclaredDependencies.Add(new ModDependencySpec("ModC", null, false, DependencyOrigin.Manifest));
        c.DeclaredDependencies.Add(new ModDependencySpec("ModB", null, false, DependencyOrigin.Manifest));
        self.DeclaredDependencies.Add(new ModDependencySpec("SelfLoop", null, false, DependencyOrigin.Manifest));

        var report = DepGraphAnalyzer.Analyze(new[] { a, b, c, self }, null, _ => new PeScanResult());

        var nodeA = report.NodesById["ModA"][0];
        var nodeB = report.NodesById["ModB"][0];
        var nodeC = report.NodesById["ModC"][0];
        var nodeSelf = report.NodesById["SelfLoop"][0];

        Assert("Tarjan SCC detects all 3 overlapping-cycle nodes + self-loop node (m2)",
            nodeA.HasCycle && nodeB.HasCycle && nodeC.HasCycle && nodeSelf.HasCycle &&
            report.Summary.CycleNodeCount == 4);
        Assert("Tarjan SCC marks EVERY intra-SCC edge across both overlapping loops as CircularDependency (m2)",
            nodeA.OutgoingEdges.All(e => e.Issue == EdgeIssueKind.CircularDependency) &&
            nodeB.OutgoingEdges.All(e => e.Issue == EdgeIssueKind.CircularDependency) &&
            nodeC.OutgoingEdges.All(e => e.Issue == EdgeIssueKind.CircularDependency) &&
            nodeSelf.OutgoingEdges.Single().Issue == EdgeIssueKind.CircularDependency);

        // Expand A -> B -> A (cycle stop) and verify safe termination
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            nodeA.NodeKey,
            $"{nodeA.NodeKey}>ModB#0",
        };
        var rows = DepGraphAnalyzer.BuildTreeRows(report, ModFilterTab.All, "ModA", expanded);
        int modAIdx = rows.FindIndex(r => r.Depth == 0 && r.DisplayId == "ModA");
        Assert("Tree expansion stops cleanly at cycle marker without infinite recursion",
            modAIdx >= 0 &&
            rows[modAIdx + 1].DisplayId == "ModB" &&
            rows[modAIdx + 2].IsCycleMarker &&
            rows[modAIdx + 2].DisplayId == "ModA" &&
            !rows[modAIdx + 2].HasChildren);
    }

    private static void TestFlatSharedDirectoryPeIsolationAndBadManifestPreservation()
    {
        string tempFlatDir = Path.Combine(Path.GetTempPath(), "moddeptree-flat-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempFlatDir);
        try
        {
            // Copy real test assembly bytes as FlatA.dll and FlatB.dll in the SAME flat folder (M9)
            string selfDll = Assembly.GetExecutingAssembly().Location;
            File.Copy(selfDll, Path.Combine(tempFlatDir, "FlatA.dll"));
            File.Copy(selfDll, Path.Combine(tempFlatDir, "FlatB.dll"));
            File.WriteAllText(Path.Combine(tempFlatDir, "BadSibling.json"), """
            {
              "name": "Missing ID Sibling",
              "has_dll": true
            }
            """);

            var flatA = new ModRecord
            {
                Id = "FlatA",
                Version = "1.0.0",
                LoadStatus = ModLoadStatus.Loaded,
                DirectoryPath = tempFlatDir,
                FromEngine = true,
            };
            var flatB = new ModRecord
            {
                Id = "FlatB",
                Version = "1.0.0",
                LoadStatus = ModLoadStatus.Disabled,
                DirectoryPath = tempFlatDir,
                FromEngine = true,
            };

            var disk = DiskManifestScanner.ScanSingleModDirectory(tempFlatDir, ModSourceKind.ModsDirectory);
            var report = DepGraphAnalyzer.Analyze(new[] { flatA, flatB }, disk);

            var nodeA = report.NodesById["FlatA"][0];
            var nodeB = report.NodesById["FlatB"][0];
            Assert("Flat shared directory scans ONLY FlatA.dll for FlatA and ONLY FlatB.dll for FlatB (M9)",
                nodeA.Record.ScannedDllFiles.SequenceEqual(new[] { "FlatA.dll" }, StringComparer.OrdinalIgnoreCase) &&
                nodeB.Record.ScannedDllFiles.SequenceEqual(new[] { "FlatB.dll" }, StringComparer.OrdinalIgnoreCase));
            Assert("Missing-id bad manifest in same directory as valid engine mods is preserved as separate anomaly (M9)",
                report.Nodes.Count == 3 &&
                report.Nodes.Any(n => n.Record.LoadStatus == ModLoadStatus.DiscoveredOnDiskOnly &&
                                      n.Record.Name == "Missing ID Sibling"));
        }
        finally
        {
            try { Directory.Delete(tempFlatDir, recursive: true); } catch { }
        }
    }

    private static void TestHostLibraryFilteringInPeScanner()
    {
        string[] hostLibs =
        {
            "Steamworks.NET",
            "SmartFormat",
            "SmartFormat.ZString",
            "SmartFormat.Extensions.Time",
            "Sentry",
            "Sentry.Godot",
            "JetBrains.Annotations",
            "SharpGen.Runtime",
            "SharpGen.Runtime.COM",
            "Vortice.DirectX",
            "Vortice.DXGI",
            "Vortice.Mathematics",
        };
        Assert("All host-shipped non-System libraries filtered out (M7)",
            hostLibs.All(name => PeReferenceScanner.IsSystemOrEngineAssembly(name)));

        var dynamicHostSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CustomHostLib" };
        Assert("Dynamic runtime host DLL set respected while real mods remain visible (M7)",
            PeReferenceScanner.IsSystemOrEngineAssembly("CustomHostLib", dynamicHostSet) &&
            !PeReferenceScanner.IsSystemOrEngineAssembly("BaseLib", dynamicHostSet) &&
            !PeReferenceScanner.IsSystemOrEngineAssembly("MyAwesomeMod", dynamicHostSet));
    }

    private static void TestReverseDependentsAndFiltersAndTreePrefixes()
    {
        var core = new ModRecord { Id = "CoreLib", Name = "Core Library", Version = "2.0.0", LoadStatus = ModLoadStatus.Loaded, AffectsGameplay = false, DirectoryPath = "G:/fake/CoreLib" };
        var app1 = new ModRecord { Id = "AppOne", Name = "Gameplay Pack", Version = "1.0.0", LoadStatus = ModLoadStatus.Loaded, AffectsGameplay = true, DirectoryPath = "G:/fake/AppOne" };
        var app2 = new ModRecord { Id = "AppTwo", Name = "Silent Consumer", Version = "1.0.0", LoadStatus = ModLoadStatus.Disabled, AffectsGameplay = false, DirectoryPath = "G:/fake/AppTwo" };
        app1.DeclaredDependencies.Add(new ModDependencySpec("CoreLib", "2.0.0", false, DependencyOrigin.Manifest));
        app1.DeclaredDependencies.Add(new ModDependencySpec("MissingExtra", null, false, DependencyOrigin.Manifest));
        app2.PeExternalReferences.Add(new PeAssemblyRefInfo("CoreLib", "2.0.0.0", "AppTwo.dll"));
        app2.ScannedDllFiles.Add("AppTwo.dll");

        var report = DepGraphAnalyzer.Analyze(new[] { core, app1, app2 }, null, _ => new PeScanResult());
        var coreNode = report.NodesById["CoreLib"][0];
        var app1Node = report.NodesById["AppOne"][0];
        var app2Node = report.NodesById["AppTwo"][0];

        Assert("Reverse dependents include both declared and implicit PE consumers",
            coreNode.ReverseDependents.Count == 2 &&
            coreNode.ReverseDependents.Any(r => r.DependentId == "AppOne" && r.Origin == DependencyOrigin.Manifest) &&
            coreNode.ReverseDependents.Any(r => r.DependentId == "AppTwo" && r.Origin == DependencyOrigin.PeAssemblyRef));
        Assert("Implicit undeclared PE dependency flagged on AppTwo",
            app2Node.OutgoingEdges.Single(e => e.TargetId == "CoreLib").Issue == EdgeIssueKind.ImplicitUndeclared);

        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { app1Node.NodeKey };
        var rows = DepGraphAnalyzer.BuildTreeRows(report, ModFilterTab.AffectsGameplay, null, expanded);
        Assert("Gameplay filter shows only AppOne root + 2 children", rows.Count == 3);
        Assert("Tree connectors use ├─ then └─", rows[1].TreePrefix == "├─ " && rows[2].TreePrefix == "└─ ");
        Assert("Missing child row flagged as placeholder", rows[2].IsMissingPlaceholder && rows[2].DisplayId == "MissingExtra");

        var conflictRows = DepGraphAnalyzer.BuildTreeRows(report, ModFilterTab.MissingOrConflict, null, new HashSet<string>());
        Assert("MissingOrConflict tab catches AppOne (missing) and AppTwo (implicit PE) but not clean CoreLib",
            conflictRows.Count == 2 && conflictRows.All(r => r.DisplayId != "CoreLib"));
    }

    private static void TestMainMenuGameplayCountIdempotencyAndHoverErrorsAndBbcodeSafety()
    {
        Assert("Gameplay count treats true and null as gameplay=1, false as gameplay=0",
            MainMenuSummaryFormatter.CountGameplayRelevantMods(new bool?[] { true, null, false, true, false }) == 3);
        Assert("Gameplay count all false = 0",
            MainMenuSummaryFormatter.CountGameplayRelevantMods(new bool?[] { false, false }) == 0);

        string baseZh = "已加载 5 个模组";
        string zhOnce = MainMenuSummaryFormatter.AppendGameplayCountLine(baseZh, 3, isChinese: true);
        Assert("ZH suffix contains expected gameplay=1 line",
            zhOnce.Contains("其中 3 个影响游戏内容 (gameplay=1)", StringComparison.Ordinal));
        Assert("ZH suffix ends with \\u200B marker",
            zhOnce.EndsWith("\u200B", StringComparison.Ordinal));
        Assert("Second ZH call is idempotent",
            MainMenuSummaryFormatter.AppendGameplayCountLine(zhOnce, 3, isChinese: true) == zhOnce);

        string withBaseLibHash = zhOnce + "\nHASH [DEADBEEF]";
        Assert("Still idempotent even after BaseLib appends HASH line after \\u200B",
            MainMenuSummaryFormatter.AppendGameplayCountLine(withBaseLibHash, 3, isChinese: true) == withBaseLibHash);

        string mpConfigSyncLine = "5 mods loaded\n3 of them affect gameplay (gameplay=1)\u200B";
        Assert("Co-installed MpConfigSync \\u200B line is not duplicated",
            MainMenuSummaryFormatter.AppendGameplayCountLine(mpConfigSyncLine, 3, isChinese: false) == mpConfigSyncLine);

        // Hover BBCode with non-fatal engine errors, version mismatch, and bracket safety (M4 + m1)
        var g1 = new ModRecord { Id = "RelicPack", Name = "Relic [Pack]", Version = "1.2.0", LoadStatus = ModLoadStatus.Loaded, AffectsGameplay = true, DirectoryPath = "G:/f/1" };
        g1.EngineErrors.Add("Branch warning [beta] detected");
        g1.EngineErrors.Add("Second error line");
        g1.DeclaredDependencies.Add(new ModDependencySpec("ModDepTree", "9.0.0", false, DependencyOrigin.Manifest)); // Version mismatch!

        var g0 = new ModRecord { Id = "ModDepTree", Name = "Mod 依赖树", Version = "1.0.0", LoadStatus = ModLoadStatus.Loaded, AffectsGameplay = false, DirectoryPath = "G:/f/2" };
        var dis = new ModRecord { Id = "OffMod", Name = "Off Mod", Version = "0.1.0", LoadStatus = ModLoadStatus.Disabled, AffectsGameplay = true, DirectoryPath = "G:/f/3" };
        var fail = new ModRecord { Id = "BadMod", Name = "Bad Mod", Version = "0.1.0", LoadStatus = ModLoadStatus.Failed, AffectsGameplay = true, DirectoryPath = "G:/f/4" };
        fail.EngineErrors.Add("Err 3");
        fail.EngineErrors.Add("Err 4");
        fail.EngineErrors.Add("Err 5 overflow");

        var report = DepGraphAnalyzer.Analyze(new[] { g1, g0, dis, fail }, null, _ => new PeScanResult());
        string hoverZh = MainMenuSummaryFormatter.BuildHoverSummaryBbcode(report, isChinese: true, maxErrorLines: 4);

        Assert("Hover ZH uses safe parentheses (1) instead of bare [1] (m1)",
            hoverZh.Contains("影响游戏内容 (gameplay=1) (1)", StringComparison.Ordinal) &&
            hoverZh.Contains("纯辅助 / 不改玩法 (gameplay=0) (1)", StringComparison.Ordinal) &&
            !hoverZh.Contains("[1]", StringComparison.Ordinal));
        Assert("Hover ZH alert banner includes failed, engine error mods, and version mismatch (M4)",
            hoverZh.Contains("失败 1", StringComparison.Ordinal) &&
            hoverZh.Contains("报错 2", StringComparison.Ordinal) &&
            hoverZh.Contains("版本不符 1", StringComparison.Ordinal));
        Assert("Hover ZH preserves escaped engine error snippets and truncates >4 errors cleanly (M4)",
            hoverZh.Contains("Branch warning ［beta］ detected", StringComparison.Ordinal) &&
            hoverZh.Contains("另有 1 条报错", StringComparison.Ordinal));
        Assert("Hover ZH contains disabled & failed counts and F7 footer hint",
            hoverZh.Contains("未启用 1", StringComparison.Ordinal) &&
            hoverZh.Contains("加载失败 1", StringComparison.Ordinal) &&
            hoverZh.Contains("点击右下角或按 F7 查看完整 Mod 依赖树", StringComparison.Ordinal));

        string hoverEn = MainMenuSummaryFormatter.BuildHoverSummaryBbcode(report, isChinese: false);
        Assert("Hover EN uses safe parentheses and includes F7 hint",
            hoverEn.Contains("Affects Gameplay (gameplay=1) (1)", StringComparison.Ordinal) &&
            hoverEn.Contains("Non-Gameplay / Utility (gameplay=0) (1)", StringComparison.Ordinal) &&
            hoverEn.Contains("press F7", StringComparison.OrdinalIgnoreCase));
    }

    private static void TestMindMapLayoutEngineAndHighlightChains()
    {
        // 1. Version tag deduplication (fixes vv1.4.5 -> v1.4.5).
        Assert("FormatVersionTag deduplicates leading v/V cleanly",
            MindMapLayoutEngine.FormatVersionTag("1.4.5") == "v1.4.5" &&
            MindMapLayoutEngine.FormatVersionTag("v1.4.5") == "v1.4.5" &&
            MindMapLayoutEngine.FormatVersionTag("vv3.4.10") == "v3.4.10" &&
            MindMapLayoutEngine.FormatVersionTag("V0.3.2") == "v0.3.2" &&
            MindMapLayoutEngine.FormatVersionTag("  ") == string.Empty);

        // 2. Build a realistic mixed graph:
        //    BaseLib <- Spire1 <- Spire1Events
        //    BaseLib <- Spire1 <- Forms (also depends directly on BaseLib: diamond DAG!)
        //    BaseLib <- ModA, ModB, ModC, ModD (fan-out)
        //    BrokenMod -> MissingLib (missing required target)
        //    CycleA <-> CycleB (cycle!)
        //    Solo1, Solo2 (standalone zero-dependency mods)
        var baseLib = new ModRecord { Id = "BaseLib", Name = "BaseLib", Version = "v3.4.10", AffectsGameplay = false, LoadStatus = ModLoadStatus.Loaded, FromEngine = true };
        var spire1 = new ModRecord { Id = "Spire1", Name = "Spire1", Version = "1.3.3", AffectsGameplay = true, LoadStatus = ModLoadStatus.Loaded, FromEngine = true };
        spire1.DeclaredDependencies.Add(new ModDependencySpec("BaseLib", "3.4.5", false, DependencyOrigin.Manifest));
        var spire1Events = new ModRecord { Id = "Spire1Events", Name = "Spire1Events", Version = "1.0.2", AffectsGameplay = true, LoadStatus = ModLoadStatus.Loaded, FromEngine = true };
        spire1Events.DeclaredDependencies.Add(new ModDependencySpec("Spire1", "1.3.0", false, DependencyOrigin.Manifest));
        var forms = new ModRecord { Id = "Forms", Name = "Forms", Version = "0.1.1", AffectsGameplay = true, LoadStatus = ModLoadStatus.Loaded, FromEngine = true };
        forms.DeclaredDependencies.Add(new ModDependencySpec("BaseLib", "3.4.5", false, DependencyOrigin.Manifest));
        forms.DeclaredDependencies.Add(new ModDependencySpec("Spire1", "1.3.0", true, DependencyOrigin.OptionalManifest));

        var fanMods = new List<ModRecord>();
        for (int i = 1; i <= 5; i++)
        {
            var m = new ModRecord { Id = $"FanMod{i}", Name = $"FanMod{i}", Version = $"1.0.{i}", AffectsGameplay = false, LoadStatus = ModLoadStatus.Loaded, FromEngine = true };
            m.DeclaredDependencies.Add(new ModDependencySpec("BaseLib", "3.4.0", false, DependencyOrigin.Manifest));
            fanMods.Add(m);
        }

        var broken = new ModRecord { Id = "BrokenMod", Name = "BrokenMod", Version = "0.5.0", AffectsGameplay = true, LoadStatus = ModLoadStatus.Failed, FromEngine = true };
        broken.DeclaredDependencies.Add(new ModDependencySpec("MissingLib", "1.0.0", false, DependencyOrigin.Manifest));

        var cycA = new ModRecord { Id = "CycleA", Name = "CycleA", Version = "1.0.0", AffectsGameplay = true, LoadStatus = ModLoadStatus.Failed, FromEngine = true };
        cycA.DeclaredDependencies.Add(new ModDependencySpec("CycleB", null, false, DependencyOrigin.Manifest));
        var cycB = new ModRecord { Id = "CycleB", Name = "CycleB", Version = "1.0.0", AffectsGameplay = true, LoadStatus = ModLoadStatus.Failed, FromEngine = true };
        cycB.DeclaredDependencies.Add(new ModDependencySpec("CycleA", null, false, DependencyOrigin.Manifest));

        var solo1 = new ModRecord { Id = "Solo1", Name = "Solo1", Version = "1.0.0", AffectsGameplay = false, LoadStatus = ModLoadStatus.Loaded, FromEngine = true };
        var solo2 = new ModRecord { Id = "Solo2", Name = "Solo2", Version = "1.0.0", AffectsGameplay = false, LoadStatus = ModLoadStatus.Disabled, FromEngine = true };

        var allRecs = new List<ModRecord> { baseLib, spire1, spire1Events, forms, broken, cycA, cycB, solo1, solo2 };
        allRecs.AddRange(fanMods);
        ModGraphReport report = DepGraphAnalyzer.Analyze(allRecs);

        // 3. ProviderToConsumer mind-map layout: BaseLib (L0) -> Spire1 (L1) -> Forms/Spire1Events (L2).
        MindMapLayoutResult mapP2C = MindMapLayoutEngine.BuildLayout(
            report,
            ModFilterTab.All,
            null,
            MindMapDirection.ProviderToConsumer,
            includeStandalone: true,
            isChinese: true);

        MindMapNodeItem nBase = mapP2C.NodesByKey[report.NodesById["BaseLib"][0].NodeKey];
        MindMapNodeItem nSpire1 = mapP2C.NodesByKey[report.NodesById["Spire1"][0].NodeKey];
        MindMapNodeItem nForms = mapP2C.NodesByKey[report.NodesById["Forms"][0].NodeKey];
        MindMapNodeItem nEvents = mapP2C.NodesByKey[report.NodesById["Spire1Events"][0].NodeKey];
        string missingKey = MindMapLayoutEngine.BuildMissingKey("MissingLib");

        Assert("ProviderToConsumer layers BaseLib(0) < Spire1(1) < Forms(2) & Spire1Events(2) strictly left-to-right",
            nBase.Layer == 0 && nSpire1.Layer == 1 && nForms.Layer == 2 && nEvents.Layer == 2 &&
            nBase.X < nSpire1.X && nSpire1.X < nForms.X && nSpire1.X < nEvents.X);

        Assert("ProviderToConsumer synthesizes MissingLib placeholder node with severe flag",
            mapP2C.NodesByKey.TryGetValue(missingKey, out MindMapNodeItem? nMissing) &&
            nMissing.IsMissingPlaceholder && nMissing.HasSevereIssue &&
            mapP2C.Edges.Any(e => e.FromKey == missingKey && e.Edge.Issue == EdgeIssueKind.MissingTarget));

        Assert("CycleA <-> CycleB breaks cleanly with exactly one back-edge (no infinite loop)",
            mapP2C.Edges.Count(e => e.IsBackEdge) == 1);

        Assert("Fan-out edges from BaseLib shift LabelT toward children (0.72) to avoid label pileup",
            mapP2C.Edges.Where(e => e.FromKey == nBase.Key && !e.IsBackEdge).All(e => e.LabelT >= 0.70f));

        // 4. Zero pairwise bounding-box overlap across ALL laid-out cards (trees + standalone grid).
        bool anyOverlap = false;
        string overlapPair = string.Empty;
        for (int i = 0; i < mapP2C.Nodes.Count && !anyOverlap; i++)
        {
            MindMapNodeItem a = mapP2C.Nodes[i];
            for (int j = i + 1; j < mapP2C.Nodes.Count; j++)
            {
                MindMapNodeItem b = mapP2C.Nodes[j];
                bool ovX = a.X < b.X + b.Width - 0.5f && a.X + a.Width > b.X + 0.5f;
                bool ovY = a.Y < b.Y + b.Height - 0.5f && a.Y + a.Height > b.Y + 0.5f;
                if (ovX && ovY)
                {
                    anyOverlap = true;
                    overlapPair = $"{a.DisplayName} vs {b.DisplayName}";
                    break;
                }
            }
        }
        Assert("MindMap layout has ZERO overlapping node cards across trees & standalone grid", !anyOverlap, overlapPair);

        // 5. Parent centering: BaseLib sits vertically inside the vertical span of its children (true mind-map center).
        float minKidY = mapP2C.Edges.Where(e => e.FromKey == nBase.Key).Min(e => mapP2C.NodesByKey[e.ToKey].Y);
        float maxKidY = mapP2C.Edges.Where(e => e.FromKey == nBase.Key).Max(e => mapP2C.NodesByKey[e.ToKey].Y);
        Assert("BaseLib root card centers vertically within its children fan (mind-map balance)",
            nBase.Y > minKidY && nBase.Y < maxKidY,
            $"BaseLib.Y={nBase.Y:F1}, kids=[{minKidY:F1}..{maxKidY:F1}]");

        // 6. Hiding standalone mods removes Solo1/Solo2 while keeping connected trees intact.
        MindMapLayoutResult treesOnly = MindMapLayoutEngine.BuildLayout(
            report,
            ModFilterTab.All,
            null,
            MindMapDirection.ProviderToConsumer,
            includeStandalone: false,
            isChinese: true);
        Assert("includeStandalone=false hides Solo1 & Solo2 while reporting HiddenStandaloneCount=2",
            treesOnly.HiddenStandaloneCount == 2 &&
            !treesOnly.Nodes.Any(n => n.IsStandalone) &&
            treesOnly.ConnectedNodeCount == mapP2C.ConnectedNodeCount);

        // 7. ConsumerToProvider reverses edge flow: Forms(0) -> Spire1(1) -> BaseLib(2).
        MindMapLayoutResult mapC2P = MindMapLayoutEngine.BuildLayout(
            report,
            ModFilterTab.All,
            null,
            MindMapDirection.ConsumerToProvider,
            includeStandalone: false,
            isChinese: false);
        Assert("ConsumerToProvider layers Forms(0) < Spire1(1) < BaseLib(2)",
            mapC2P.NodesByKey[nForms.Key].Layer < mapC2P.NodesByKey[nSpire1.Key].Layer &&
            mapC2P.NodesByKey[nSpire1.Key].Layer < mapC2P.NodesByKey[nBase.Key].Layer);

        // 8. Filter/search keeps directional ancestors & descendants ONLY (W28e MDT-M1 / MDT-G1),
        // NEVER leaking unrelated sibling consumers of shared hub BaseLib (FanMod1..5, Forms)!
        MindMapLayoutResult filtered = MindMapLayoutEngine.BuildLayout(
            report,
            ModFilterTab.All,
            "Spire1Events",
            MindMapDirection.ProviderToConsumer,
            includeStandalone: true,
            isChinese: true);
        Assert("Search for 'Spire1Events' preserves ancestor chain BaseLib -> Spire1 -> Spire1Events and excludes unrelated BaseLib siblings",
            filtered.NodesByKey.ContainsKey(nEvents.Key) &&
            filtered.NodesByKey.ContainsKey(nSpire1.Key) &&
            filtered.NodesByKey.ContainsKey(nBase.Key) &&
            filtered.NodesByKey[nEvents.Key].IsMatched &&
            !filtered.NodesByKey[nBase.Key].IsMatched &&
            !filtered.NodesByKey.ContainsKey(nForms.Key) &&
            !filtered.NodesByKey.ContainsKey(report.NodesById["FanMod1"][0].NodeKey));

        // 8b. W28e MDT-M4 + W29f MDT-M1: 3-way BaseLib + MpConfigSync + ModDepTree dedup collapses duplicate
        // gameplay=1 lines AND refreshes cross-language (e.g. zht English -> Chinese) wording & count in place.
        string dup3Way = "Running 10 mods\n3 of them affect gameplay (gameplay=1)\u200B\nHASH [abcd]\n其中 2 个影响游戏内容 (gameplay=1)\u200B";
        string dedup3Way = MainMenuSummaryFormatter.AppendGameplayCountLine(dup3Way, 5, isChinese: true);
        Assert("AppendGameplayCountLine collapses duplicate (gameplay=1) lines and normalizes bilingual zht wording/count",
            dedup3Way.Split("(gameplay=1)").Length - 1 == 1 &&
            dedup3Way.Contains("HASH [abcd]") &&
            dedup3Way.Contains("其中 5 个影响游戏内容 (gameplay=1)"));

        // 8c. W29f MDT-M2: optional_dependencies + hard static PE AssemblyRef to disabled target preserves both warnings in mind-map label.
        var optLib = new ModRecord { Id = "OptLib", Name = "OptLib", Version = "1.0.0", LoadStatus = ModLoadStatus.Disabled, FromEngine = true };
        optLib.LocalAssemblyNames.Add("OptLib");
        var optConsumer = new ModRecord { Id = "OptConsumer", Name = "OptConsumer", Version = "1.0.0", LoadStatus = ModLoadStatus.Loaded, FromEngine = true };
        optConsumer.OptionalDependencies.Add(new ModDependencySpec("OptLib", null, true, DependencyOrigin.OptionalManifest));
        optConsumer.PeExternalReferences.Add(new PeAssemblyRefInfo("OptLib", "1.0.0.0", "OptConsumer.dll"));
        var optHardRecords = new List<ModRecord> { optLib, optConsumer };
        ModGraphReport optHardReport = DepGraphAnalyzer.Analyze(optHardRecords);
        MindMapLayoutResult optHardMap = MindMapLayoutEngine.BuildLayout(optHardReport, ModFilterTab.All, string.Empty, MindMapDirection.ProviderToConsumer, true, true);
        MindMapEdgeItem? optHardEdge = optHardMap.Edges.FirstOrDefault(e => e.TargetId == "OptLib");
        Assert("Optional manifest + hard PE AssemblyRef to disabled mod preserves both Optional Hard-PE & Disabled in mind-map label",
            optHardEdge != null &&
            optHardEdge.Edge.IsOptionalHardPeRef &&
            optHardEdge.Edge.OptionalCounterpartIssue == EdgeIssueKind.TargetDisabled &&
            MindMapLayoutEngine.BuildEdgeLabel(optHardEdge.Edge, isChinese: true) == "可选硬DLL · 未启用" &&
            optHardEdge.Edge.IssueDetail.Contains("optional_dependencies", StringComparison.OrdinalIgnoreCase));

        // 9. Spotlight chain computation from Spire1 highlights upstream BaseLib AND downstream Spire1Events/Forms.
        MindMapHighlightSet hl = MindMapLayoutEngine.ComputeHighlightChain(mapP2C, nSpire1.Key);
        Assert("ComputeHighlightChain from Spire1 highlights upstream BaseLib and downstream Spire1Events & Forms",
            hl.IsActive &&
            hl.UpstreamKeys.Contains(nBase.Key) &&
            hl.DownstreamKeys.Contains(nEvents.Key) &&
            hl.DownstreamKeys.Contains(nForms.Key) &&
            !hl.IsNodeHighlighted(report.NodesById["FanMod1"][0].NodeKey));

        // 10. Edge labels reflect Chinese/English semantics clearly.
        DependencyEdge reqEdge = report.NodesById["Spire1"][0].OutgoingEdges[0];
        DependencyEdge missEdge = report.NodesById["BrokenMod"][0].OutgoingEdges[0];
        Assert("BuildEdgeLabel emits clear Chinese & English relationship labels",
            MindMapLayoutEngine.BuildEdgeLabel(reqEdge, isChinese: true) == "依赖 >=v3.4.5" &&
            MindMapLayoutEngine.BuildEdgeLabel(missEdge, isChinese: true).StartsWith("缺失!", StringComparison.Ordinal) &&
            MindMapLayoutEngine.BuildEdgeLabel(reqEdge, isChinese: false) == "Requires >=v3.4.5");
    }

    private static void TestRealPeAssemblyRefScanning(string? builtModDll, string? modManifestPath)
    {
        string selfDll = Assembly.GetExecutingAssembly().Location;
        var (selfName, selfRefs, selfWarn) = PeReferenceScanner.ReadSingleDllAssemblyReferences(selfDll);
        Assert("PEReader reads real ModDepTree.Tests.dll metadata cleanly",
            selfWarn == null &&
            string.Equals(selfName, "ModDepTree.Tests", StringComparison.OrdinalIgnoreCase) &&
            selfRefs.Any(r => r.Name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)));

        string? sampleDepDll = new[]
        {
            @"G:\omp works\Sts\.nuget\alchyr.sts2.baselib\3.4.5\lib\net9.0\BaseLib.dll",
        }.FirstOrDefault(File.Exists);

        if (sampleDepDll != null)
        {
            var (sampleName, sampleRefs, sampleWarn) = PeReferenceScanner.ReadSingleDllAssemblyReferences(sampleDepDll);
            Assert($"PEReader reads real external DLL ({Path.GetFileName(sampleDepDll)}) without loading it",
                sampleWarn == null && !string.IsNullOrEmpty(sampleName) && sampleRefs.Count > 0);
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "moddeptree-pe-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "native_stub.dll"), "not a valid pe binary");
            var scanBad = PeReferenceScanner.ScanModDirectory(tempDir, "FakeMod", null);
            Assert("PE scanner handles corrupted/non-PE .dll gracefully with warning (no crash)",
                scanBad.ScannedDllFiles.Contains("native_stub.dll") && scanBad.Warnings.Count > 0);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        if (!string.IsNullOrWhiteSpace(builtModDll) && File.Exists(builtModDll))
        {
            Console.WriteLine($"--- Auditing built ModDepTree.dll: {builtModDll} ---");
            var (modAsmName, allRefs, warn) = PeReferenceScanner.ReadSingleDllAssemblyReferences(builtModDll);
            Assert("Built ModDepTree.dll readable via PEReader", warn == null && modAsmName == "ModDepTree");

            var nonSystemRefs = allRefs.Where(r => !PeReferenceScanner.IsSystemOrEngineAssembly(r.Name)).ToList();
            Console.WriteLine("  All PE AssemblyRefs in ModDepTree.dll:");
            foreach (var (name, ver) in allRefs.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            {
                bool allowed = PeReferenceScanner.IsSystemOrEngineAssembly(name);
                Console.WriteLine($"    - {name} v{ver} [{(allowed ? "BCL/Engine" : "EXTERNAL!")}]");
            }

            Assert("Built ModDepTree.dll has ZERO external mod dependencies (matches dependencies: [])",
                nonSystemRefs.Count == 0,
                nonSystemRefs.Count > 0 ? "Found unexpected refs: " + string.Join(", ", nonSystemRefs.Select(r => r.Name)) : null);

            Assert("Built ModDepTree.dll references sts2, GodotSharp, and 0Harmony",
                allRefs.Any(r => r.Name.Equals("sts2", StringComparison.OrdinalIgnoreCase)) &&
                allRefs.Any(r => r.Name.Equals("GodotSharp", StringComparison.OrdinalIgnoreCase)) &&
                allRefs.Any(r => r.Name.Equals("0Harmony", StringComparison.OrdinalIgnoreCase)));

            var selfModRec = new ModRecord
            {
                Id = "ModDepTree",
                Name = "Mod 依赖树 (ModDepTree)",
                Version = "1.0.0",
                HasDll = true,
                HasPck = false,
                AffectsGameplay = false,
                LoadStatus = ModLoadStatus.Loaded,
                Source = ModSourceKind.ModsDirectory,
                DirectoryPath = Path.GetDirectoryName(builtModDll) ?? string.Empty,
                FromEngine = true,
            };
            var selfGraph = DepGraphAnalyzer.Analyze(new[] { selfModRec });
            var selfNode = selfGraph.NodesById["ModDepTree"][0];
            Assert("End-to-end DepGraphAnalyzer on real ModDepTree.dll finds 0 outgoing edges and 0 warnings",
                selfNode.Record.ScannedDllFiles.Contains("ModDepTree.dll", StringComparer.OrdinalIgnoreCase) &&
                selfNode.OutgoingEdges.Count == 0 &&
                !selfNode.HasImplicitPeWarning &&
                !selfNode.IsAbnormal);

            if (!string.IsNullOrWhiteSpace(modManifestPath) && File.Exists(modManifestPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(modManifestPath));
                var root = doc.RootElement;
                Assert("ModDepTree.json has id=ModDepTree, min_game_version=0.115.0, has_pck=false, has_dll=true, affects_gameplay=false, dependencies=[] (m6)",
                    root.GetProperty("id").GetString() == "ModDepTree" &&
                    root.GetProperty("min_game_version").GetString() == "0.115.0" &&
                    root.GetProperty("has_pck").GetBoolean() == false &&
                    root.GetProperty("has_dll").GetBoolean() == true &&
                    root.GetProperty("affects_gameplay").GetBoolean() == false &&
                    root.GetProperty("dependencies").GetArrayLength() == 0);
            }
        }
    }
}
