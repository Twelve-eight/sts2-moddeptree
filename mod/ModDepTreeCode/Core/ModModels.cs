using System;
using System.Collections.Generic;

namespace ModDepTree.Core;

public enum ModLoadStatus
{
    None = 0,
    Loaded = 1,
    Failed = 2,
    Disabled = 3,
    DisabledDuplicate = 4,
    AddedAtRuntime = 5,
    DiscoveredOnDiskOnly = 6,
}

public enum ModSourceKind
{
    Unknown = 0,
    ModsDirectory = 1,
    SteamWorkshop = 2,
    DiskFallback = 3,
}

public enum DependencyOrigin
{
    Manifest = 0,
    ManifestLegacyString = 1,
    OptionalManifest = 2,
    PeAssemblyRef = 3,
}

public enum EdgeIssueKind
{
    Ok = 0,
    MissingTarget = 1,
    TargetDisabled = 2,
    TargetFailed = 3,
    TargetNotLoaded = 4,
    VersionTooLow = 5,
    VersionUnparseable = 6,
    CircularDependency = 7,
    ImplicitUndeclared = 8,
    ImplicitMissingTarget = 9,
    IdCaseMismatch = 10,
}

public enum ModFilterTab
{
    All = 0,
    AffectsGameplay = 1,
    DisabledOrAbnormal = 2,
    MissingOrConflict = 3,
}

public sealed record ModDependencySpec(
    string Id,
    string? MinVersion,
    bool IsOptional,
    DependencyOrigin Origin);

public sealed record PeAssemblyRefInfo(
    string AssemblyName,
    string Version,
    string SourceDllFile,
    bool IsBundledInModDir = false);

public sealed class PeScanResult
{
    public List<string> ScannedDllFiles { get; } = new();
    public List<string> LocalAssemblyNames { get; } = new();
    public List<PeAssemblyRefInfo> ExternalReferences { get; } = new();
    public List<string> Warnings { get; } = new();
}

public sealed class DiskManifestInfo
{
    public string ManifestFilePath { get; init; } = string.Empty;
    public string DirectoryPath { get; init; } = string.Empty;
    public ModSourceKind Source { get; init; } = ModSourceKind.DiskFallback;
    public string? Id { get; init; }
    public string? Name { get; init; }
    public string? Author { get; init; }
    public string? Description { get; init; }
    public string? Version { get; init; }
    public string? MinGameVersion { get; init; }
    public bool HasDll { get; init; }
    public bool HasPck { get; init; }
    public bool AffectsGameplay { get; init; } = true;
    public List<string> ExtraDlls { get; } = new();
    public List<string> ExtraPcks { get; } = new();
    public List<ModDependencySpec> Dependencies { get; } = new();
    public List<ModDependencySpec> OptionalDependencies { get; } = new();
    public List<string> ParseWarnings { get; } = new();
    public string? ParseError { get; init; }
}

public sealed class ModRecord
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Author { get; set; }
    public string? Description { get; set; }
    public string? Version { get; set; }
    public string? MinGameVersion { get; set; }
    public bool HasDll { get; set; }
    public bool HasPck { get; set; }
    public bool AffectsGameplay { get; set; } = true;
    public ModLoadStatus LoadStatus { get; set; } = ModLoadStatus.None;
    public ModSourceKind Source { get; set; } = ModSourceKind.Unknown;
    public string DirectoryPath { get; set; } = string.Empty;
    public string? ManifestFilePath { get; set; }
    public ulong? WorkshopId { get; set; }
    public bool? IsDisabledInSettings { get; set; }
    public bool FromEngine { get; set; }
    public bool FromDiskFallback { get; set; }
    public string? EngineCircularChain { get; set; }

    public List<string> ExtraDlls { get; } = new();
    public List<string> ExtraPcks { get; } = new();
    public List<ModDependencySpec> DeclaredDependencies { get; } = new();
    public List<ModDependencySpec> OptionalDependencies { get; } = new();
    public List<string> EngineErrors { get; } = new();
    public List<string> LoadedAssemblyNames { get; } = new();
    public List<string> LocalAssemblyNames { get; } = new();
    public List<string> ScannedDllFiles { get; } = new();
    public List<PeAssemblyRefInfo> PeExternalReferences { get; } = new();
    public List<string> PeScanWarnings { get; } = new();

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name! : (!string.IsNullOrWhiteSpace(Id) ? Id : "(unknown)");

    public bool HasPendingSettingsRestartChange =>
        IsDisabledInSettings.HasValue &&
        ((LoadStatus == ModLoadStatus.Loaded && IsDisabledInSettings.Value) ||
         (LoadStatus == ModLoadStatus.Disabled && !IsDisabledInSettings.Value));
}

public sealed class DependencyEdge
{
    public string SourceNodeKey { get; init; } = string.Empty;
    public string TargetId { get; init; } = string.Empty;
    public string? TargetNodeKey { get; set; }
    public string? TargetDisplayName { get; set; }
    public string? TargetVersion { get; set; }
    public ModLoadStatus? TargetStatus { get; set; }
    public string? MinVersion { get; init; }
    public bool IsOptional { get; init; }
    public DependencyOrigin Origin { get; init; }
    public bool VerifiedByPeRef { get; set; }
    public string? SourceDllFile { get; init; }
    public string? PeRefVersion { get; init; }
    public EdgeIssueKind Issue { get; set; } = EdgeIssueKind.Ok;
    public string IssueDetail { get; set; } = string.Empty;
    public bool IsOptionalHardPeRef { get; set; }
    public EdgeIssueKind? OptionalCounterpartIssue { get; set; }
    public bool IsBlockingIssue =>
        !IsOptional && Issue is EdgeIssueKind.MissingTarget
            or EdgeIssueKind.TargetDisabled
            or EdgeIssueKind.TargetFailed
            or EdgeIssueKind.TargetNotLoaded
            or EdgeIssueKind.VersionTooLow
            or EdgeIssueKind.VersionUnparseable
            or EdgeIssueKind.CircularDependency
            or EdgeIssueKind.IdCaseMismatch;

    public bool IsWarningIssue =>
        Issue is EdgeIssueKind.ImplicitUndeclared or EdgeIssueKind.ImplicitMissingTarget
        || (IsOptional && Issue != EdgeIssueKind.Ok);
}

public sealed record ReverseDependentInfo(
    string DependentNodeKey,
    string DependentId,
    string DependentDisplayName,
    ModLoadStatus DependentStatus,
    DependencyOrigin Origin,
    bool IsOptional,
    string? RequiredMinVersion);

public sealed class ModNodeAnalysis
{
    public string NodeKey { get; init; } = string.Empty;
    public ModRecord Record { get; init; } = new();
    public List<DependencyEdge> OutgoingEdges { get; } = new();
    public List<ReverseDependentInfo> ReverseDependents { get; } = new();
    public List<string> CycleChains { get; } = new();
    public List<string> TransitiveWarnings { get; } = new();

    public bool HasCycle => CycleChains.Count > 0 || !string.IsNullOrWhiteSpace(Record.EngineCircularChain);
    public bool HasMissingOrBrokenDep => OutgoingEdges.Exists(e => e.IsBlockingIssue);
    public bool HasImplicitPeWarning => OutgoingEdges.Exists(e => e.Issue is EdgeIssueKind.ImplicitUndeclared or EdgeIssueKind.ImplicitMissingTarget);
    public bool HasVersionIssue => OutgoingEdges.Exists(e => e.Issue is EdgeIssueKind.VersionTooLow or EdgeIssueKind.VersionUnparseable);
    public bool HasEngineErrors => Record.EngineErrors.Count > 0;
    public bool HasTransitiveWarning => TransitiveWarnings.Count > 0;

    public bool IsAbnormal =>
        Record.LoadStatus != ModLoadStatus.Loaded
        || HasEngineErrors
        || HasCycle
        || HasMissingOrBrokenDep
        || HasImplicitPeWarning
        || HasTransitiveWarning
        || Record.HasPendingSettingsRestartChange;

    public bool HasMissingOrConflict =>
        HasMissingOrBrokenDep
        || HasCycle
        || HasImplicitPeWarning
        || HasTransitiveWarning
        || Record.LoadStatus == ModLoadStatus.Failed
        || Record.LoadStatus == ModLoadStatus.DisabledDuplicate
        || HasEngineErrors;
}

public sealed class ModGraphSummary
{
    public int TotalDiscovered { get; init; }
    public int LoadedCount { get; init; }
    public int LoadedGameplayCount { get; init; }
    public int LoadedNonGameplayCount { get; init; }
    public int DisabledCount { get; init; }
    public int DisabledDuplicateCount { get; init; }
    public int FailedCount { get; init; }
    public int AddedAtRuntimeCount { get; init; }
    public int DiskOnlyCount { get; init; }
    public int NoneStateCount { get; init; }
    public int EngineErrorModCount { get; init; }
    public int MissingDependencyEdgeCount { get; init; }
    public int VersionMismatchEdgeCount { get; init; }
    public int CaseMismatchEdgeCount { get; init; }
    public int CycleNodeCount { get; init; }
    public int ImplicitPeEdgeCount { get; init; }
    public int AbnormalModCount { get; init; }
}

public sealed class ModGraphReport
{
    public DateTimeOffset GeneratedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public List<ModNodeAnalysis> Nodes { get; } = new();
    public Dictionary<string, ModNodeAnalysis> NodesByKey { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<ModNodeAnalysis>> NodesById { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ModGraphSummary Summary { get; set; } = new();
}

public sealed record TreeRowView(
    string RowId,
    string? NodeKey,
    string DisplayId,
    string DisplayName,
    string? Version,
    int Depth,
    string TreePrefix,
    bool HasChildren,
    bool IsExpanded,
    bool IsCycleMarker,
    bool IsMissingPlaceholder,
    ModLoadStatus? Status,
    bool? AffectsGameplay,
    DependencyEdge? IncomingEdge,
    ModNodeAnalysis? Analysis);
