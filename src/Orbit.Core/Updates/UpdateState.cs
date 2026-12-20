using System.Text.Json;

namespace Orbit.Core.Updates;

/// <summary>What Orbit remembers between checks, in updates.json beside the settings.</summary>
public sealed class UpdateState
{
    private const int MaxBytes = 128 * 1024;

    public DateTimeOffset? LastChecked { get; set; }
    public string? SkippedVersion { get; set; }
    /// <summary>The newest version seen with a good signature. Older signed updates are refused after this.</summary>
    public string? HighestSigned { get; set; }
    /// <summary>A version Orbit won't install by itself: the user said not to, it was refused, or its installer was already started once.</summary>
    public string? HeldVersion { get; set; }
    public string? AvailableVersion { get; set; }
    public string? AvailableNotes { get; set; }
    public bool AvailableInstaller { get; set; }

    public static UpdateState Load(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= MaxBytes) return JsonSerializer.Deserialize<UpdateState>(File.ReadAllBytes(path)) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new();
    }

    /// <summary>Writes atomically so a crash mid-save never leaves a truncated file.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(temp, path, overwrite: true);
    }
}
