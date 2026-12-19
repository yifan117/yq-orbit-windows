using System.Diagnostics.CodeAnalysis;

namespace Orbit.Core.Updates;

/// <summary>A version that follows SemVer 2.0 exactly, so beta.10 comes after beta.9 and before the final release.</summary>
public sealed class SemVersion : IComparable<SemVersion>, IEquatable<SemVersion>
{
    private const int MaxLength = 64;
    private readonly string[] _core;
    private readonly string[] _prerelease;

    private SemVersion(string[] core, string[] prerelease)
    {
        _core = core;
        _prerelease = prerelease;
    }

    public bool IsPrerelease => _prerelease.Length > 0;

    /// <summary>Accepts only a strict version: no leading v, spaces, missing parts or leading zeros. Build details after + are dropped.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out SemVersion? version)
    {
        version = null;
        if (text is not { Length: > 0 and <= MaxLength }) return false;
        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            if (!text[(plus + 1)..].Split('.').All(IsIdentifier)) return false;
            text = text[..plus];
        }
        var dash = text.IndexOf('-');
        var core = (dash < 0 ? text : text[..dash]).Split('.');
        string[] prerelease = dash < 0 ? [] : text[(dash + 1)..].Split('.');
        if (core.Length != 3 || !core.All(IsNumber)) return false;
        if (!prerelease.All(p => IsIdentifier(p) && (!p.All(char.IsAsciiDigit) || IsNumber(p)))) return false;
        version = new SemVersion(core, prerelease);
        return true;
    }

    public int CompareTo(SemVersion? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < 3; i++)
        {
            var core = CompareNumbers(_core[i], other._core[i]);
            if (core != 0) return core;
        }
        // A final release comes after its own prereleases.
        if (!IsPrerelease || !other.IsPrerelease) return other.IsPrerelease.CompareTo(IsPrerelease);
        for (var i = 0; i < Math.Min(_prerelease.Length, other._prerelease.Length); i++)
        {
            var part = CompareIdentifiers(_prerelease[i], other._prerelease[i]);
            if (part != 0) return part;
        }
        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    private static int CompareIdentifiers(string a, string b)
    {
        var aIsNumber = a.All(char.IsAsciiDigit);
        var bIsNumber = b.All(char.IsAsciiDigit);
        if (aIsNumber && bIsNumber) return CompareNumbers(a, b);
        if (aIsNumber != bIsNumber) return aIsNumber ? -1 : 1;
        return Math.Sign(string.CompareOrdinal(a, b));
    }

    /// <summary>Neither has leading zeros, so the longer one is larger. This can't overflow.</summary>
    private static int CompareNumbers(string a, string b) =>
        a.Length != b.Length ? a.Length.CompareTo(b.Length) : Math.Sign(string.CompareOrdinal(a, b));

    private static bool IsNumber(string text) => text.Length > 0 && text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0');
    private static bool IsIdentifier(string text) => text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public bool Equals(SemVersion? other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => Equals(obj as SemVersion);
    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);
    public override string ToString() => string.Join('.', _core) + (IsPrerelease ? "-" + string.Join('.', _prerelease) : "");

    public static bool operator >(SemVersion a, SemVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(SemVersion a, SemVersion b) => a.CompareTo(b) < 0;
}
