using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Orbit.Core;
using Windows.System.Power;
using Windows.UI.ViewManagement;

namespace Orbit.Windows.Platform;

/// <summary>Watches the Windows settings that decide whether the glass look can be shown.</summary>
internal sealed class VisualConditions : IDisposable
{
    private readonly UISettings _settings = new();
    private readonly Action _changed;

    /// <param name="changed">May be called on any thread.</param>
    public VisualConditions(Action changed)
    {
        _changed = changed;
        try
        {
            _settings.AdvancedEffectsEnabledChanged += OnEffects;
            PowerManager.EnergySaverStatusChanged += OnPower;
            SystemParameters.StaticPropertyChanged += OnParameter;
            SystemEvents.SessionSwitch += OnSession;
            RenderCapability.TierChanged += OnTier;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public GlassConditions Now() => new(
        Supported: Environment.OSVersion.Version.Build >= GlassPolicy.FirstBuild,
        HighContrast: SystemParameters.HighContrast,
        RemoteSession: NativeMethods.IsRemoteSession, // WPF's own property keeps its first answer.
        HardwareRendering: RenderCapability.Tier >> 16 > 0,
        EnergySaver: PowerManager.EnergySaverStatus == EnergySaverStatus.On,
        TransparencyEffects: _settings.AdvancedEffectsEnabled);

    private void OnEffects(UISettings sender, object args) => _changed();
    private void OnPower(object? sender, object args) => _changed();
    private void OnSession(object sender, SessionSwitchEventArgs e) => _changed();
    private void OnTier(object? sender, EventArgs e) => _changed();
    private void OnParameter(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) _changed();
    }

    public void Dispose()
    {
        _settings.AdvancedEffectsEnabledChanged -= OnEffects;
        PowerManager.EnergySaverStatusChanged -= OnPower;
        SystemParameters.StaticPropertyChanged -= OnParameter;
        SystemEvents.SessionSwitch -= OnSession;
        RenderCapability.TierChanged -= OnTier;
    }
}
