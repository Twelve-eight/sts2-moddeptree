using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;
using ModDepTree.Core;

namespace ModDepTree.Runtime;

/// <summary>
/// Collects live mod state from ModManager, SaveManager settings, and local disk manifest fallback,
/// then invokes the pure C# DepGraphAnalyzer (including static PE AssemblyRefs scanning).
/// Never loads any disabled or failed DLL into the runtime.
/// </summary>
internal static class ModSnapshotCollector
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);
    private static readonly object SyncLock = new();
    private static readonly Lazy<HashSet<string>> HostDirectoryDllNames = new(CollectHostDirectoryDllNames);

    private static ModGraphReport? _cachedReport;
    private static DateTimeOffset _cachedAtUtc = DateTimeOffset.MinValue;
    private static int _cachedEngineModCount = -1;

    public static void InvalidateCache()
    {
        lock (SyncLock)
        {
            _cachedReport = null;
            _cachedAtUtc = DateTimeOffset.MinValue;
            _cachedEngineModCount = -1;
        }
    }

    public static ModGraphReport GetReport(bool forceRefresh = false)
    {
        int currentEngineCount = SafeGetEngineModCount();
        lock (SyncLock)
        {
            if (!forceRefresh &&
                _cachedReport != null &&
                _cachedEngineModCount == currentEngineCount &&
                (DateTimeOffset.UtcNow - _cachedAtUtc) < CacheTtl)
            {
                return _cachedReport;
            }
        }

        ModGraphReport fresh = BuildFreshReport();
        lock (SyncLock)
        {
            _cachedReport = fresh;
            _cachedAtUtc = DateTimeOffset.UtcNow;
            _cachedEngineModCount = currentEngineCount;
        }
        return fresh;
    }

    private static HashSet<string> CollectHostDirectoryDllNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? hostDir = Path.GetDirectoryName(typeof(ModManager).Assembly.Location);
            if (!string.IsNullOrWhiteSpace(hostDir) && Directory.Exists(hostDir))
            {
                foreach (string dllPath in Directory.EnumerateFiles(hostDir, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    string stem = Path.GetFileNameWithoutExtension(dllPath);
                    if (!string.IsNullOrWhiteSpace(stem))
                    {
                        names.Add(stem);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ModDepLog.Warn($"Failed to enumerate host DLL directory (ignored): {ex.Message}");
        }
        return names;
    }

    private static int SafeGetEngineModCount()
    {
        try
        {
            return ModManager.Mods?.Count ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    private static ModGraphReport BuildFreshReport()
    {
        var engineRecords = new List<ModRecord>();
        var knownDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootDirs = new List<string>();

        ModSettings? settings = TryGetModSettings();
        Dictionary<string, string>? circularMap = TryGetCircularDependencies();

        IReadOnlyList<Mod> liveMods;
        try
        {
            liveMods = ModManager.Mods ?? Array.Empty<Mod>();
        }
        catch (Exception ex)
        {
            ModDepLog.Error($"Failed to read ModManager.Mods: {ex}");
            liveMods = Array.Empty<Mod>();
        }

        foreach (Mod mod in liveMods)
        {
            try
            {
                ModRecord rec = ConvertEngineMod(mod, settings, circularMap);
                engineRecords.Add(rec);
                if (!string.IsNullOrWhiteSpace(rec.DirectoryPath))
                {
                    knownDirs.Add(rec.DirectoryPath);
                }
            }
            catch (Exception ex)
            {
                ModDepLog.Warn($"Failed to snapshot mod '{mod?.manifest?.id ?? "<null>"}': {ex.Message}");
            }
        }

        // Disk fallback scan:
        // 1) <exeDir>/mods and <exeDir>/mods_STEAMTEST (recovers mods whose JSON failed or lacked id)
        // 2) Each known engine mod directory (recovers optional_dependencies / extra fields / raw manifest path)
        var diskManifests = new List<DiskManifestInfo>();
        var seenManifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void CollectDisk(IEnumerable<DiskManifestInfo> items)
        {
            foreach (DiskManifestInfo item in items)
            {
                string key = string.IsNullOrWhiteSpace(item.ManifestFilePath)
                    ? $"{item.DirectoryPath}|{item.Id}"
                    : item.ManifestFilePath;
                if (seenManifestPaths.Add(key))
                {
                    diskManifests.Add(item);
                }
            }
        }

        try
        {
            string exePath = OS.GetExecutablePath();
            string? exeDir = Path.GetDirectoryName(exePath);
            if (!string.IsNullOrWhiteSpace(exeDir))
            {
                string modsDir = Path.Combine(exeDir, "mods");
                string steamTestDir = Path.Combine(exeDir, "mods_STEAMTEST");
                rootDirs.Add(modsDir);
                rootDirs.Add(steamTestDir);
                CollectDisk(DiskManifestScanner.ScanRootDirectory(modsDir, ModSourceKind.ModsDirectory));
                CollectDisk(DiskManifestScanner.ScanRootDirectory(steamTestDir, ModSourceKind.SteamWorkshop));

                // W28e MDT-M2: Also scan Steam Workshop content root (<steamapps>/workshop/content/2868840)
                // so subscribed Workshop mods with malformed/id-less manifests rejected before ModManager.Mods still appear.
                var workshopRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string? commonDir = Path.GetDirectoryName(exeDir);
                string? steamappsDir = !string.IsNullOrWhiteSpace(commonDir) ? Path.GetDirectoryName(commonDir) : null;
                if (!string.IsNullOrWhiteSpace(steamappsDir))
                {
                    string wsCandidate = Path.Combine(steamappsDir, "workshop", "content", "2868840");
                    if (Directory.Exists(wsCandidate))
                        workshopRoots.Add(wsCandidate);
                }
                foreach (string dir in knownDirs)
                {
                    string? parent = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (!string.IsNullOrWhiteSpace(parent)
                        && string.Equals(Path.GetFileName(parent), "2868840", StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(parent))
                    {
                        workshopRoots.Add(parent);
                    }
                }
                foreach (string wsRoot in workshopRoots)
                {
                    rootDirs.Add(wsRoot);
                    CollectDisk(DiskManifestScanner.ScanRootDirectory(wsRoot, ModSourceKind.SteamWorkshop));
                }
            }
        }
        catch (Exception ex)
        {
            ModDepLog.Warn($"Disk fallback root scan failed (ignored): {ex.Message}");
        }

        foreach (string dir in knownDirs)
        {
            try
            {
                CollectDisk(DiskManifestScanner.ScanSingleModDirectory(dir, ModSourceKind.DiskFallback));
            }
            catch
            {
                // Ignore individual unreadable folders.
            }
        }

        return DepGraphAnalyzer.Analyze(
            engineRecords,
            diskManifests,
            peScanner: null,
            hostIgnoredAssemblies: HostDirectoryDllNames.Value,
            rootDirectories: rootDirs);
    }

    private static ModRecord ConvertEngineMod(
        Mod mod,
        ModSettings? settings,
        Dictionary<string, string>? circularMap)
    {
        ModManifest? manifest = mod.manifest;
        string id = manifest?.id ?? "(missing-id)";
        string dirPath = ResolveDirectoryPath(mod);

        bool? disabledInSettings = null;
        if (settings != null && manifest?.id != null)
        {
            try
            {
                disabledInSettings = settings.IsModDisabled(mod);
            }
            catch
            {
                disabledInSettings = null;
            }
        }

        string? circularChain = null;
        if (circularMap != null && manifest?.id != null)
        {
            circularMap.TryGetValue(manifest.id, out circularChain);
        }

        var rec = new ModRecord
        {
            Id = id,
            Name = manifest?.name,
            Author = manifest?.author,
            Description = manifest?.description,
            Version = manifest?.version ?? mod.version?.ToString(),
            MinGameVersion = manifest?.minGameVersion,
            HasDll = manifest?.hasDll ?? false,
            HasPck = manifest?.hasPck ?? false,
            AffectsGameplay = manifest?.affectsGameplay ?? true,
            LoadStatus = MapLoadState(mod.state),
            Source = MapSource(mod.modSource),
            DirectoryPath = dirPath,
            WorkshopId = mod.workshopId,
            IsDisabledInSettings = disabledInSettings,
            FromEngine = true,
            EngineCircularChain = circularChain,
        };

        if (manifest?.extraDlls != null)
        {
            foreach (string extra in manifest.extraDlls)
            {
                if (!string.IsNullOrWhiteSpace(extra))
                {
                    rec.ExtraDlls.Add(extra);
                }
            }
        }

        if (manifest?.extraPcks != null)
        {
            foreach (string extra in manifest.extraPcks)
            {
                if (!string.IsNullOrWhiteSpace(extra))
                {
                    rec.ExtraPcks.Add(extra);
                }
            }
        }

        if (manifest?.dependencies != null)
        {
            foreach (ModDependency dep in manifest.dependencies)
            {
                if (dep != null && !string.IsNullOrWhiteSpace(dep.id))
                {
                    rec.DeclaredDependencies.Add(new ModDependencySpec(
                        dep.id.Trim(),
                        string.IsNullOrWhiteSpace(dep.minVersion) ? null : dep.minVersion.Trim(),
                        IsOptional: false,
                        Origin: DependencyOrigin.Manifest));
                }
            }
        }

        if (mod.assemblies != null)
        {
            foreach (Assembly asm in mod.assemblies)
            {
                string? asmName = asm?.GetName().Name;
                if (!string.IsNullOrWhiteSpace(asmName) &&
                    !rec.LoadedAssemblyNames.Contains(asmName, StringComparer.OrdinalIgnoreCase))
                {
                    rec.LoadedAssemblyNames.Add(asmName);
                }
            }
        }

        if (mod.errors != null)
        {
            foreach (LocString locErr in mod.errors)
            {
                string text = FormatLocErrorSafe(locErr);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    rec.EngineErrors.Add(text);
                }
            }
        }

        return rec;
    }

    private static string ResolveDirectoryPath(Mod mod)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(mod.DiscoveredPath))
            {
                string dp = mod.DiscoveredPath;
                if (File.Exists(dp))
                {
                    return Path.GetDirectoryName(dp) ?? mod.path ?? string.Empty;
                }
                if (Directory.Exists(dp))
                {
                    return dp;
                }
            }
        }
        catch
        {
            // Fall back to mod.path
        }

        return mod.path ?? string.Empty;
    }

    private static string FormatLocErrorSafe(LocString? loc)
    {
        if (loc == null) return string.Empty;
        try
        {
            return loc.GetFormattedText();
        }
        catch
        {
            try
            {
                return loc.GetRawText();
            }
            catch
            {
                return loc.ToString() ?? string.Empty;
            }
        }
    }

    private static ModSettings? TryGetModSettings()
    {
        try
        {
            ModSettings? saveSettings = SaveManager.Instance?.SettingsSave?.ModSettings;
            if (saveSettings != null)
            {
                return saveSettings;
            }
        }
        catch
        {
            // Fallback to ModManager._settings
        }

        try
        {
            return ModManager._settings;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string>? TryGetCircularDependencies()
    {
        try
        {
            return ModManager._circularDependencies;
        }
        catch
        {
            return null;
        }
    }

    private static ModLoadStatus MapLoadState(ModLoadState state) => state switch
    {
        ModLoadState.None => ModLoadStatus.None,
        ModLoadState.Loaded => ModLoadStatus.Loaded,
        ModLoadState.Failed => ModLoadStatus.Failed,
        ModLoadState.Disabled => ModLoadStatus.Disabled,
        ModLoadState.DisabledDuplicate => ModLoadStatus.DisabledDuplicate,
        ModLoadState.AddedAtRuntime => ModLoadStatus.AddedAtRuntime,
        _ => ModLoadStatus.None,
    };

    private static ModSourceKind MapSource(ModSource source) => source switch
    {
        ModSource.ModsDirectory => ModSourceKind.ModsDirectory,
        ModSource.SteamWorkshop => ModSourceKind.SteamWorkshop,
        _ => ModSourceKind.Unknown,
    };
}
