using System.Text.Json;

namespace Orbit.Core.Updates;

/// <summary>A newer version the user could move to. This only says it exists. Nothing here is trusted enough to run.</summary>
public sealed record AvailableUpdate(SemVersion Version, string Notes, bool HasInstaller)
{
    /// <summary>Built from the version, never taken from the reply, so a bad reply can't choose what opens.</summary>
    public string PageUrl => $"{UpdateSource.Repository}/releases/tag/v{Version}";
}

/// <summary>Reads GitHub's release list. Its releases/latest address leaves out prereleases, so Orbit picks for itself.</summary>
public static class ReleaseFeed
{
    /// <summary>The newest version after <paramref name="current"/>. People on a beta are offered betas, everyone else only final releases.</summary>
    /// <exception cref="JsonException">The reply isn't a release list.</exception>
    public static AvailableUpdate? Newest(ReadOnlyMemory<byte> json, SemVersion current)
    {
        try { return Read(json, current); }
        catch (InvalidOperationException e) { throw new JsonException("The release list has text that can't be read.", e); } // Broken Unicode escapes.
    }

    private static AvailableUpdate? Read(ReadOnlyMemory<byte> json, SemVersion current)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Expected a list of releases.");
        SemVersion? best = null;
        JsonElement found = default;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || Flag(release, "draft") != false || Flag(release, "prerelease") is not { } prerelease) continue;
            var tag = Text(release, "tag_name");
            if (tag is null || !tag.StartsWith('v') || !SemVersion.TryParse(tag[1..], out var version) || "v" + version != tag) continue;
            if ((prerelease || version.IsPrerelease) && !current.IsPrerelease) continue;
            if (!(version > current) || (best is not null && !(version > best))) continue;
            (best, found) = (version, release);
        }
        return best is null ? null : new(best, ReleaseNotes.PlainText(Text(found, "body")), HasInstaller(found));
    }

    private static bool HasInstaller(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return false;
        var names = assets.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object && Text(a, "state") == "uploaded")
            .Select(a => Text(a, "name")).ToHashSet();
        return names.Contains(UpdateManifest.InstallerName) && names.Contains(UpdateManifest.FileName) && names.Contains(UpdateManifest.SignatureName);
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
}
