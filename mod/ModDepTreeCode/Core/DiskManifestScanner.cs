using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ModDepTree.Core;

/// <summary>
/// Scans local mod directories and known mod folders for manifest JSON files,
/// recovering mods that failed JSON deserialization, lacked an id, or declared
/// optional/legacy dependency fields.
/// </summary>
public static class DiskManifestScanner
{
    private static readonly HashSet<string> SkippedSubdirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "localization",
        "loc",
        "assets",
        "images",
        "audio",
        "shaders",
        "scenes",
        ".godot",
        ".git",
        "bin",
        "obj",
        "node_modules",
    };

    private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json",
        "package-lock.json",
        "tsconfig.json",
        "jsconfig.json",
        "composer.json",
        "global.json",
        "launchSettings.json",
    };

    private static readonly string[] NonModExclusionKeys =
    {
        "devDependencies",
        "peerDependencies",
        "scripts",
        "compilerOptions",
        "private",
        "main",
        "exports",
    };

    private static readonly string[] Sts2StrongKeys =
    {
        "has_dll",
        "hasDll",
        "has_pck",
        "hasPck",
        "affects_gameplay",
        "affectsGameplay",
        "min_game_version",
        "minGameVersion",
        "extra_dlls",
        "extraDlls",
        "extra_pcks",
        "extraPcks",
        "optional_dependencies",
        "optionalDependencies",
        "soft_dependencies",
    };

    private static readonly string[] GenericManifestKeys =
    {
        "id",
        "name",
        "author",
        "description",
        "version",
    };

    public static List<DiskManifestInfo> ScanRootDirectory(string? rootDirectory, ModSourceKind source, int maxDepth = 4)
    {
        var results = new List<DiskManifestInfo>();
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
        {
            return results;
        }

        ScanRecursive(rootDirectory, source, 0, maxDepth, results);
        return results;
    }

    public static List<DiskManifestInfo> ScanSingleModDirectory(string? modDirectory, ModSourceKind source)
    {
        var results = new List<DiskManifestInfo>();
        if (string.IsNullOrWhiteSpace(modDirectory) || !Directory.Exists(modDirectory))
        {
            return results;
        }

        try
        {
            foreach (string jsonPath in Directory.EnumerateFiles(modDirectory, "*.json", SearchOption.TopDirectoryOnly))
            {
                DiskManifestInfo? parsed = TryParseManifestFile(jsonPath, source);
                if (parsed != null)
                {
                    results.Add(parsed);
                }
            }
        }
        catch
        {
            // Best-effort scan; never fail the analyzer.
        }

        return results;
    }

    private static void ScanRecursive(string dir, ModSourceKind source, int depth, int maxDepth, List<DiskManifestInfo> results)
    {
        try
        {
            foreach (string jsonPath in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
            {
                DiskManifestInfo? parsed = TryParseManifestFile(jsonPath, source);
                if (parsed != null)
                {
                    results.Add(parsed);
                }
            }

            if (depth >= maxDepth)
            {
                return;
            }

            foreach (string subDir in Directory.EnumerateDirectories(dir))
            {
                string folderName = Path.GetFileName(subDir);
                if (SkippedSubdirNames.Contains(folderName))
                {
                    continue;
                }
                ScanRecursive(subDir, source, depth + 1, maxDepth, results);
            }
        }
        catch
        {
            // Ignore unreadable directories.
        }
    }

    public static DiskManifestInfo? TryParseManifestFile(string jsonPath, ModSourceKind source)
    {
        string fileName = Path.GetFileName(jsonPath);
        if (SkippedFileNames.Contains(fileName))
        {
            return null;
        }

        string dirPath = Path.GetDirectoryName(jsonPath) ?? string.Empty;
        string fileStem = Path.GetFileNameWithoutExtension(jsonPath);
        string folderName = Path.GetFileName(dirPath);

        string rawText;
        try
        {
            rawText = ReadAllTextShared(jsonPath);
        }
        catch (Exception ex)
        {
            return new DiskManifestInfo
            {
                ManifestFilePath = Path.GetFullPath(jsonPath),
                DirectoryPath = Path.GetFullPath(dirPath),
                Source = source,
                Id = $"(unreadable:{fileStem})",
                Name = fileStem,
                ParseError = $"Failed to read manifest JSON: {ex.Message}",
            };
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawText, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            JsonElement root = doc.RootElement;
            if (!LooksLikeModManifest(root))
            {
                return null;
            }

            string? id = TryGetString(root, "id");
            string? name = TryGetString(root, "name");
            string? author = TryGetString(root, "author");
            string? description = TryGetString(root, "description");
            string? version = TryGetString(root, "version");
            string? minGameVersion = TryGetString(root, "min_game_version") ?? TryGetString(root, "minGameVersion");
            bool hasDll = TryGetBool(root, "has_dll") ?? TryGetBool(root, "hasDll") ?? false;
            bool hasPck = TryGetBool(root, "has_pck") ?? TryGetBool(root, "hasPck") ?? false;
            bool affectsGameplay = TryGetBool(root, "affects_gameplay") ?? TryGetBool(root, "affectsGameplay") ?? true;

            var info = new DiskManifestInfo
            {
                ManifestFilePath = Path.GetFullPath(jsonPath),
                DirectoryPath = Path.GetFullPath(dirPath),
                Source = source,
                Id = id,
                Name = name,
                Author = author,
                Description = description,
                Version = version,
                MinGameVersion = minGameVersion,
                HasDll = hasDll,
                HasPck = hasPck,
                AffectsGameplay = affectsGameplay,
                ParseError = string.IsNullOrWhiteSpace(id)
                    ? $"Manifest JSON '{fileName}' is missing required 'id' field."
                    : null,
            };

            ReadStringList(root, "extra_dlls", info.ExtraDlls);
            ReadStringList(root, "extraDlls", info.ExtraDlls);
            ReadStringList(root, "extra_pcks", info.ExtraPcks);
            ReadStringList(root, "extraPcks", info.ExtraPcks);

            ParseDependenciesProperty(root, "dependencies", isOptional: false, info.Dependencies, info.ParseWarnings);
            ParseDependenciesProperty(root, "optional_dependencies", isOptional: true, info.OptionalDependencies, info.ParseWarnings);
            ParseDependenciesProperty(root, "optionalDependencies", isOptional: true, info.OptionalDependencies, info.ParseWarnings);
            ParseDependenciesProperty(root, "soft_dependencies", isOptional: true, info.OptionalDependencies, info.ParseWarnings);

            return info;
        }
        catch (JsonException jex)
        {
            // Only surface broken JSON as a broken mod manifest if it strongly looks like one
            // (matches folder name, matches an adjacent .dll/.pck, or contains manifest keywords).
            bool adjacentPayload =
                File.Exists(Path.Combine(dirPath, fileStem + ".dll")) ||
                File.Exists(Path.Combine(dirPath, fileStem + ".pck")) ||
                string.Equals(fileStem, folderName, StringComparison.OrdinalIgnoreCase);
            bool hasKeyword =
                rawText.Contains("\"has_dll\"", StringComparison.OrdinalIgnoreCase) ||
                rawText.Contains("\"dependencies\"", StringComparison.OrdinalIgnoreCase) ||
                rawText.Contains("\"affects_gameplay\"", StringComparison.OrdinalIgnoreCase) ||
                rawText.Contains("\"min_game_version\"", StringComparison.OrdinalIgnoreCase);

            if (!adjacentPayload && !hasKeyword)
            {
                return null;
            }

            return new DiskManifestInfo
            {
                ManifestFilePath = Path.GetFullPath(jsonPath),
                DirectoryPath = Path.GetFullPath(dirPath),
                Source = source,
                Id = $"(broken-json:{fileStem})",
                Name = $"{fileStem} (JSON Error)",
                ParseError = $"Malformed manifest JSON '{fileName}': {jex.Message}",
            };
        }
    }

    private static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static bool LooksLikeModManifest(JsonElement root)
    {
        // Reject package.json / lock / tooling manifests whose "dependencies" is an object map.
        if (root.TryGetProperty("dependencies", out JsonElement depsProp))
        {
            if (depsProp.ValueKind != JsonValueKind.Array && depsProp.ValueKind != JsonValueKind.Null)
            {
                return false;
            }
        }

        bool hasStrongSts2Key = false;
        foreach (string key in Sts2StrongKeys)
        {
            if (root.TryGetProperty(key, out _))
            {
                hasStrongSts2Key = true;
                break;
            }
        }

        if (!hasStrongSts2Key && root.TryGetProperty("dependencies", out JsonElement depArr) && depArr.ValueKind == JsonValueKind.Array)
        {
            hasStrongSts2Key = true;
        }

        if (!hasStrongSts2Key)
        {
            foreach (string excl in NonModExclusionKeys)
            {
                if (root.TryGetProperty(excl, out _))
                {
                    return false;
                }
            }
        }

        if (hasStrongSts2Key)
        {
            return true;
        }

        bool hasStringId = root.TryGetProperty("id", out JsonElement idProp) && idProp.ValueKind == JsonValueKind.String;
        int genericHits = 0;
        foreach (string key in GenericManifestKeys)
        {
            if (root.TryGetProperty(key, out JsonElement p) && p.ValueKind == JsonValueKind.String)
            {
                genericHits++;
            }
        }

        // Standard mod manifest without explicit boolean flags still carries string "id" + at least one metadata string.
        return hasStringId && genericHits >= 2;
    }

    private static string? TryGetString(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    private static bool? TryGetBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement prop))
        {
            return null;
        }
        if (prop.ValueKind == JsonValueKind.True) return true;
        if (prop.ValueKind == JsonValueKind.False) return false;
        return null;
    }

    private static void ReadStringList(JsonElement root, string name, List<string> target)
    {
        if (!root.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? val = item.GetString();
                if (!string.IsNullOrWhiteSpace(val) && !target.Contains(val, StringComparer.OrdinalIgnoreCase))
                {
                    target.Add(val);
                }
            }
        }
    }

    private static void ParseDependenciesProperty(
        JsonElement root,
        string propertyName,
        bool isOptional,
        List<ModDependencySpec> target,
        List<string> warnings)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        bool warnedLegacy = false;
        foreach (JsonElement item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? depId = item.GetString();
                if (!string.IsNullOrWhiteSpace(depId))
                {
                    if (!isOptional && !warnedLegacy)
                    {
                        warnedLegacy = true;
                        warnings.Add("Manifest uses legacy string-array 'dependencies' format without 'min_version'.");
                    }
                    AddUniqueDependency(target, new ModDependencySpec(
                        depId.Trim(),
                        null,
                        isOptional,
                        isOptional ? DependencyOrigin.OptionalManifest : DependencyOrigin.ManifestLegacyString));
                }
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                string? depId = TryGetString(item, "id");
                string? minVer = TryGetString(item, "min_version") ?? TryGetString(item, "minVersion");
                bool optFlag = isOptional || (TryGetBool(item, "optional") ?? false);
                if (!string.IsNullOrWhiteSpace(depId))
                {
                    AddUniqueDependency(target, new ModDependencySpec(
                        depId.Trim(),
                        string.IsNullOrWhiteSpace(minVer) ? null : minVer.Trim(),
                        optFlag,
                        optFlag ? DependencyOrigin.OptionalManifest : DependencyOrigin.Manifest));
                }
            }
        }
    }

    private static void AddUniqueDependency(List<ModDependencySpec> list, ModDependencySpec spec)
    {
        int existingIndex = list.FindIndex(d => string.Equals(d.Id, spec.Id, StringComparison.Ordinal));
        if (existingIndex < 0)
        {
            list.Add(spec);
            return;
        }

        // Prefer the entry carrying a min_version if the existing one didn't have one.
        if (string.IsNullOrWhiteSpace(list[existingIndex].MinVersion) && !string.IsNullOrWhiteSpace(spec.MinVersion))
        {
            list[existingIndex] = spec;
        }
    }
}
