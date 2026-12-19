using Orbit.Core;

namespace Orbit.Core.Tests;

internal sealed class TestClock(DateTimeOffset start) : IClock
{
    public DateTimeOffset Now { get; set; } = start;
    public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "orbit-tests-" + Guid.NewGuid().ToString("N"));
    public TempFolder() => Directory.CreateDirectory(Path);
    public string File(string relative, string contents)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, contents);
        return full;
    }
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}
