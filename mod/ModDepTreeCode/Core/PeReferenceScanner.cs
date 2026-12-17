using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace ModDepTree.Core;

/// <summary>
/// Statically inspects .NET PE AssemblyReferences using System.Reflection.Metadata.PEReader.
/// Never loads any DLL into the runtime or AssemblyLoadContext (safe for disabled/broken mods).
/// </summary>
public static class PeReferenceScanner
{
    private static readonly HashSet<string> FilteredExactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "mscorlib",
        "netstandard",
        "System",
        "Microsoft",
        "WindowsBase",
        "PresentationCore",
        "PresentationFramework",
        "GodotSharp",
        "GodotSharpEditor",
        "GodotPlugins",
        "0Harmony",
        "HarmonyLib",
        "MonoMod",
        "Mono.Cecil",
        "sts2",
        // Host-shipped non-System libraries in Slay the Spire 2 data_sts2_*
        "Steamworks.NET",
        "SmartFormat",
        "SmartFormat.ZString",
        "Sentry",
        "Sentry.Godot",
        "JetBrains.Annotations",
        "SharpGen.Runtime",
        "SharpGen.Runtime.COM",
        "Vortice.DirectX",
        "Vortice.DXGI",
        "Vortice.Mathematics",
    };

    private static readonly string[] FilteredPrefixes =
    {
        "System.",
        "Microsoft.",
        "MonoMod.",
        "Mono.Cecil.",
        "GodotSharp.",
        "SmartFormat.",
        "Sentry.",
        "SharpGen.",
        "Vortice.",
    };

    public static bool IsSystemOrEngineAssembly(string? assemblyName, IReadOnlySet<string>? extraHostIgnored = null)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
        {
            return true;
        }

        string trimmed = assemblyName.Trim();
        if (FilteredExactNames.Contains(trimmed))
        {
            return true;
        }

        if (extraHostIgnored != null && extraHostIgnored.Contains(trimmed))
        {
            return true;
        }

        foreach (string prefix in FilteredPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads all AssemblyReferences (both filtered and non-filtered) from a single PE file.
    /// Useful for external audits and tests.
    /// </summary>
    public static (string? SelfAssemblyName, List<(string Name, string Version)> AllReferences, string? Warning) ReadSingleDllAssemblyReferences(string dllPath)
    {
        var refs = new List<(string Name, string Version)>();
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
        {
            return (null, refs, $"DLL file not found: {dllPath}");
        }

        try
        {
            using var stream = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                return (null, refs, null); // Native / unmanaged DLL
            }

            MetadataReader reader = peReader.GetMetadataReader();
            string selfName = reader.IsAssembly
                ? reader.GetString(reader.GetAssemblyDefinition().Name)
                : Path.GetFileNameWithoutExtension(dllPath);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AssemblyReferenceHandle handle in reader.AssemblyReferences)
            {
                AssemblyReference asmRef = reader.GetAssemblyReference(handle);
                string refName = reader.GetString(asmRef.Name);
                string refVersion = asmRef.Version.ToString();
                if (string.IsNullOrWhiteSpace(refName))
                {
                    continue;
                }
                string key = $"{refName}|{refVersion}";
                if (seen.Add(key))
                {
                    refs.Add((refName, refVersion));
                }
            }

            return (selfName, refs, null);
        }
        catch (Exception ex)
        {
            return (null, refs, $"PE scan failed for '{Path.GetFileName(dllPath)}': {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Scans main DLL, manifest extra_dlls, and optionally top-level *.dll files inside a mod directory.
    /// When a directory is shared by multiple mods or is a top-level mods root, pass
    /// <paramref name="scanTopLevelDirectoryDlls"/> = false so sibling mod DLLs are never cross-attributed.
    /// </summary>
    public static PeScanResult ScanModDirectory(
        string? directoryPath,
        string? modId,
        IEnumerable<string>? extraDlls,
        IReadOnlySet<string>? extraHostIgnored = null,
        bool scanTopLevelDirectoryDlls = true)
    {
        var result = new PeScanResult();
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return result;
        }

        var candidateDlls = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string candidatePath)
        {
            try
            {
                if (!File.Exists(candidatePath))
                {
                    return;
                }
                string full = Path.GetFullPath(candidatePath);
                if (seenPaths.Add(full))
                {
                    candidateDlls.Add(full);
                }
            }
            catch
            {
                // Ignore invalid path strings from malformed manifest entries.
            }
        }

        if (!string.IsNullOrWhiteSpace(modId))
        {
            AddCandidate(Path.Combine(directoryPath, modId + ".dll"));
        }

        if (extraDlls != null)
        {
            foreach (string extra in extraDlls)
            {
                if (string.IsNullOrWhiteSpace(extra))
                {
                    continue;
                }
                string name = extra.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? extra : extra + ".dll";
                AddCandidate(Path.Combine(directoryPath, name));
            }
        }

        if (scanTopLevelDirectoryDlls)
        {
            try
            {
                foreach (string dll in Directory.EnumerateFiles(directoryPath, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    AddCandidate(dll);
                }
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"Directory DLL enumeration failed: {ex.Message}");
            }
        }

        var rawPerDll = new List<(string FileName, string? SelfName, List<(string Name, string Version)> Refs)>();
        var localAsmSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string dllPath in candidateDlls)
        {
            string fileName = Path.GetFileName(dllPath);
            result.ScannedDllFiles.Add(fileName);

            var (selfName, allRefs, warning) = ReadSingleDllAssemblyReferences(dllPath);
            if (!string.IsNullOrWhiteSpace(warning))
            {
                result.Warnings.Add(warning);
            }

            if (!string.IsNullOrWhiteSpace(selfName))
            {
                if (localAsmSet.Add(selfName))
                {
                    result.LocalAssemblyNames.Add(selfName);
                }
            }

            rawPerDll.Add((fileName, selfName, allRefs));
        }

        var seenExternal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fileName, selfName, allRefs) in rawPerDll)
        {
            foreach (var (refName, refVersion) in allRefs)
            {
                if (IsSystemOrEngineAssembly(refName, extraHostIgnored))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(selfName) &&
                    string.Equals(refName, selfName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool bundled = localAsmSet.Contains(refName);
                string dedupeKey = $"{refName}|{fileName}";
                if (seenExternal.Add(dedupeKey))
                {
                    result.ExternalReferences.Add(new PeAssemblyRefInfo(refName, refVersion, fileName, bundled));
                }
            }
        }

        return result;
    }
}
