using System.Runtime.InteropServices;
using Orbit.Core.Devices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace Orbit.Windows.Platform;

/// <summary>
/// Devices Windows already knows are connected. The queries come from Windows' own helpers, which tell it not to search for
/// new devices, and only paired devices are asked for their level.
/// </summary>
internal sealed class WindowsDevices : IConnectedDevices
{
    private const string Container = "System.Devices.Aep.ContainerId", Paired = "System.Devices.Aep.IsPaired";
    private const string Connected = "System.Devices.Connected", BatteryLife = "System.Devices.BatteryLife", ThisPc = "System.Devices.LocalMachine";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(4);

    /// <summary>
    /// How long levels are kept. Asking a device uses a little of its battery, and each time Windows lists everything
    /// plugged in, it keeps about 0.1 MB of memory it never gives back.
    /// </summary>
    private const int LevelLastsMs = 60_000;
    private (List<ConnectedDevice> Devices, long At)? _pluggedIn;
    private readonly Dictionary<string, (int? Level, long At)> _levels = [];

    public DeviceReading Read() => ReadAsync().GetAwaiter().GetResult();

    private async Task<DeviceReading> ReadAsync()
    {
        if (_pluggedIn is not { } kept || Environment.TickCount64 - kept.At >= LevelLastsMs)
            _pluggedIn = kept = (await PluggedInAsync().ConfigureAwait(false), Environment.TickCount64);
        var found = kept.Devices.ToList();
        var bluetooth = await BluetoothOnAsync().ConfigureAwait(false);
        if (bluetooth)
        {
            var classic = FindAsync(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), [Container, Paired], DeviceInformationKind.AssociationEndpoint);
            var lowEnergy = FindAsync(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), [Container, Paired], DeviceInformationKind.AssociationEndpoint);
            foreach (var device in await classic.ConfigureAwait(false)) found.Add(Describe(device, null));
            var low = (await lowEnergy.ConfigureAwait(false)).ToList();
            var levels = await Task.WhenAll(low.Select(d => Is(d, Paired) ? LevelAsync(d.Id) : Task.FromResult<int?>(null))).ConfigureAwait(false);
            found.AddRange(low.Zip(levels, Describe));
            foreach (var gone in _levels.Keys.Except(low.Select(d => d.Id)).ToList()) _levels.Remove(gone);
        }
        return new DeviceReading(bluetooth, WindowsSystem.Battery(), ConnectedDevice.Merge(found));
    }

    /// <summary>Most things plugged into a PC are parts and hubs without a useful name, so only those with a level are listed.</summary>
    private static async Task<List<ConnectedDevice>> PluggedInAsync()
    {
        var all = await FindAsync("", [Connected, BatteryLife, ThisPc], DeviceInformationKind.DeviceContainer).ConfigureAwait(false);
        return [.. all.Where(d => Is(d, Connected) && !Is(d, ThisPc) && Percent(d) is not null)
            .Select(d => new ConnectedDevice(Key(d.Id), DeviceName.Clean(d.Name, "Device"), false, Percent(d)))];
    }

    private static ConnectedDevice Describe(DeviceInformation device, int? level) =>
        new(device.Properties.TryGetValue(Container, out var id) && id is Guid container ? Key(container.ToString()) : device.Id,
            DeviceName.Clean(device.Name, "Bluetooth device"), true, level);

    /// <summary>The same physical device has one container, written with or without brackets.</summary>
    private static string Key(string container) => Guid.TryParse(container, out var id) ? id.ToString() : container;

    private static bool Is(DeviceInformation device, string property) => device.Properties.TryGetValue(property, out var value) && value is true;

    private static int? Percent(DeviceInformation device) =>
        device.Properties.TryGetValue(BatteryLife, out var value) && value is byte or int or uint or short or ushort ? ConnectedDevice.Level(Convert.ToInt32(value)) : null;

    private static async Task<IReadOnlyList<DeviceInformation>> FindAsync(string filter, string[] properties, DeviceInformationKind kind) =>
        await DeviceInformation.FindAllAsync(filter, properties, kind).AsTask().WaitAsync(Patience).ConfigureAwait(false);

    private static async Task<bool> BluetoothOnAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask().WaitAsync(Patience).ConfigureAwait(false);
            if (adapter is null) return false;
            var radio = await adapter.GetRadioAsync().AsTask().WaitAsync(Patience).ConfigureAwait(false);
            return radio?.State == global::Windows.Devices.Radios.RadioState.On;
        }
        catch (Exception e) when (e is COMException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    private async Task<int?> LevelAsync(string id)
    {
        lock (_levels)
        {
            if (_levels.TryGetValue(id, out var kept) && Environment.TickCount64 - kept.At < LevelLastsMs) return kept.Level;
        }
        int? level;
        try { level = await AskAsync(id).WaitAsync(Patience).ConfigureAwait(false); }
        catch (Exception e) when (e is COMException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException or ArgumentException) { level = null; }
        lock (_levels) _levels[id] = (level, Environment.TickCount64);
        return level;
    }

    /// <summary>Reads the standard Bluetooth battery service of a device that is connected now.</summary>
    private static async Task<int?> AskAsync(string id)
    {
        using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask().ConfigureAwait(false);
        if (device?.ConnectionStatus != BluetoothConnectionStatus.Connected) return null; // Asking would connect it.
        var services = await device.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached).AsTask().ConfigureAwait(false);
        try
        {
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0) return null;
            var levels = await services.Services[0].GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached).AsTask().ConfigureAwait(false);
            if (levels.Status != GattCommunicationStatus.Success || levels.Characteristics.Count == 0) return null;
            var answer = await levels.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
            if (answer.Status != GattCommunicationStatus.Success || answer.Value is not { Length: >= 1 } value) return null;
            using var reader = global::Windows.Storage.Streams.DataReader.FromBuffer(value);
            return ConnectedDevice.Level(reader.ReadByte());
        }
        finally
        {
            foreach (var service in services.Services) service.Dispose();
        }
    }
}
