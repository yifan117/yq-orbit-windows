namespace Orbit.Core;

/// <summary>What Windows reports that decides whether the liquid glass look can be shown.</summary>
public readonly record struct GlassConditions(
    bool Supported, bool HighContrast, bool RemoteSession, bool HardwareRendering, bool EnergySaver, bool TransparencyEffects);

public enum GlassBlock { None, Unsupported, HighContrast, RemoteSession, SoftwareRendering, EnergySaver, TransparencyOff }

public static class GlassPolicy
{
    /// <summary>The documented way to draw blurred content from behind a desktop window arrived in this build (Windows 11).</summary>
    public const int FirstBuild = 22000;

    /// <summary>How much of the dark tint covers the blur. Text has to stay readable over a white window.</summary>
    public const byte TintAlpha = 0xD1;

    /// <summary>Why Orbit must look solid, most lasting reason first.</summary>
    public static GlassBlock Check(GlassConditions now) =>
        !now.Supported ? GlassBlock.Unsupported :
        now.HighContrast ? GlassBlock.HighContrast :
        now.RemoteSession ? GlassBlock.RemoteSession :
        !now.HardwareRendering ? GlassBlock.SoftwareRendering :
        now.EnergySaver ? GlassBlock.EnergySaver :
        !now.TransparencyEffects ? GlassBlock.TransparencyOff : GlassBlock.None;

    public static string Explain(GlassBlock block) => block switch
    {
        GlassBlock.None => "",
        GlassBlock.Unsupported => "Liquid glass needs Windows 11. Orbit looks solid on this PC.",
        GlassBlock.HighContrast => "Orbit looks solid while a contrast theme is on.",
        GlassBlock.RemoteSession => "Orbit looks solid over Remote Desktop.",
        GlassBlock.SoftwareRendering => "Orbit looks solid because graphics acceleration isn’t available.",
        GlassBlock.EnergySaver => "Orbit looks solid while energy saver is on.",
        _ => "Orbit looks solid because transparency effects are off in Windows Settings.",
    };
}
