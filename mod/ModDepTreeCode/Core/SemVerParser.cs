using System;
using System.Collections.Generic;
using System.Globalization;

namespace ModDepTree.Core;

public sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public int? Revision { get; }
    public IReadOnlyList<string> Prerelease { get; }
    public string? Metadata { get; }
    public bool IsStrictThreePart { get; }
    /// <summary>
    /// True when the version conforms strictly to the host SemanticVersion parser
    /// (3 numeric segments, optional lowercase 'v' prefix only).
    /// </summary>
    public bool IsHostStrictSemVer { get; }

    public SemVer(
        int major,
        int minor,
        int patch,
        int? revision = null,
        IReadOnlyList<string>? prerelease = null,
        string? metadata = null,
        bool isStrictThreePart = true,
        bool isHostStrictSemVer = true)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Revision = revision;
        Prerelease = prerelease ?? Array.Empty<string>();
        Metadata = metadata;
        IsStrictThreePart = isStrictThreePart;
        IsHostStrictSemVer = isHostStrictSemVer;
    }

    public static bool TryParse(string? raw, out SemVer? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string s = raw.Trim();
        bool hadUppercaseV = false;
        if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V'))
        {
            hadUppercaseV = s[0] == 'V';
            s = s[1..];
        }

        if (s.Length == 0)
        {
            return false;
        }

        string? metadata = null;
        int plusIndex = s.IndexOf('+');
        if (plusIndex >= 0)
        {
            metadata = s[(plusIndex + 1)..];
            if (metadata.Length == 0)
            {
                return false;
            }
            s = s[..plusIndex];
        }

        string[] prereleaseParts = Array.Empty<string>();
        int dashIndex = s.IndexOf('-');
        if (dashIndex >= 0)
        {
            string pre = s[(dashIndex + 1)..];
            if (string.IsNullOrWhiteSpace(pre))
            {
                return false;
            }
            prereleaseParts = pre.Split('.');
            foreach (string part in prereleaseParts)
            {
                if (part.Length == 0)
                {
                    return false;
                }
            }
            s = s[..dashIndex];
        }

        string[] core = s.Split('.');
        if (core.Length < 2 || core.Length > 4)
        {
            return false;
        }

        if (!TryParseNonNegativeInt(core[0], out int major) ||
            !TryParseNonNegativeInt(core[1], out int minor))
        {
            return false;
        }

        int patch = 0;
        int? revision = null;
        if (core.Length >= 3 && !TryParseNonNegativeInt(core[2], out patch))
        {
            return false;
        }
        if (core.Length == 4)
        {
            if (!TryParseNonNegativeInt(core[3], out int rev))
            {
                return false;
            }
            revision = rev;
        }

        bool isThreePart = core.Length == 3;
        bool isHostStrict = isThreePart && !hadUppercaseV;
        result = new SemVer(major, minor, patch, revision, prereleaseParts, metadata, isThreePart, isHostStrict);
        return true;
    }

    private static bool TryParseNonNegativeInt(string part, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(part))
        {
            return false;
        }
        for (int i = 0; i < part.Length; i++)
        {
            if (part[i] < '0' || part[i] > '9')
            {
                return false;
            }
        }
        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public int CompareTo(SemVer? other)
    {
        if (other is null)
        {
            return 1;
        }

        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;
        cmp = (Revision ?? 0).CompareTo(other.Revision ?? 0);
        if (cmp != 0) return cmp;

        bool thisHasPre = Prerelease.Count > 0;
        bool otherHasPre = other.Prerelease.Count > 0;
        if (!thisHasPre && !otherHasPre) return 0;
        if (!thisHasPre) return 1;
        if (!otherHasPre) return -1;

        int minLen = Math.Min(Prerelease.Count, other.Prerelease.Count);
        for (int i = 0; i < minLen; i++)
        {
            string a = Prerelease[i];
            string b = other.Prerelease[i];
            bool aNum = TryParseNonNegativeInt(a, out int ai);
            bool bNum = TryParseNonNegativeInt(b, out int bi);
            if (aNum && bNum)
            {
                cmp = ai.CompareTo(bi);
            }
            else if (aNum)
            {
                cmp = -1;
            }
            else if (bNum)
            {
                cmp = 1;
            }
            else
            {
                cmp = string.CompareOrdinal(a, b);
            }

            if (cmp != 0)
            {
                return cmp;
            }
        }

        return Prerelease.Count.CompareTo(other.Prerelease.Count);
    }

    public bool Equals(SemVer? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemVer other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Revision ?? 0, Prerelease.Count);

    public override string ToString()
    {
        string core = Revision.HasValue ? $"{Major}.{Minor}.{Patch}.{Revision.Value}" : $"{Major}.{Minor}.{Patch}";
        if (Prerelease.Count > 0)
        {
            core += "-" + string.Join(".", Prerelease);
        }
        if (!string.IsNullOrEmpty(Metadata))
        {
            core += "+" + Metadata;
        }
        return core;
    }
}
