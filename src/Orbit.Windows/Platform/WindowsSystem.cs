using System.IO;
using System.Runtime.InteropServices;
using Orbit.Core.Devices;

namespace Orbit.Windows.Platform;

/// <summary>Processor, memory, drive, network and battery figures from documented Windows calls. None needs admin rights.</summary>
internal sealed partial class WindowsSystem : ISystemReader
{
    private IntPtr _query, _read, _written;
    private bool _opened;

    public SystemReading Read() => new(Environment.TickCount64, Cpu(), Memory(), Disk(), Space(), Network(), Battery());

    private static (ulong, ulong)? Cpu() =>
        GetSystemTimes(out var idle, out var kernel, out var user) ? (idle, kernel + user) : null; // Kernel time includes idle time.

    private static (ulong, ulong)? Memory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) && status.Total >= status.Available ? (status.Total - status.Available, status.Total) : null;
    }

    /// <summary>Space on the drive Windows is on, which is always in this PC.</summary>
    private static (ulong, ulong)? Space()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            return ((ulong)drive.TotalFreeSpace, (ulong)drive.TotalSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static BatteryState? Battery() =>
        GetSystemPowerStatus(out var power) ? BatteryState.From(power.Line, power.Flags, power.Percent, power.SecondsLeft) : null;

    /// <summary>Running totals from Windows' performance counters. The query stays open between reads but does nothing until asked.</summary>
    private Traffic? Disk()
    {
        if (!_opened)
        {
            _opened = true;
            if (PdhOpenQuery(null, 0, out _query) != 0) _query = 0;
            else if (PdhAddEnglishCounter(_query, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", 0, out _read) != 0
                || PdhAddEnglishCounter(_query, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", 0, out _written) != 0)
            {
                PdhCloseQuery(_query);
                _query = 0; // Counters are turned off or damaged on this PC.
            }
        }
        if (_query == 0 || PdhCollectQueryData(_query) != 0) return null;
        return Total(_read) is { } read && Total(_written) is { } written ? new Traffic(read, written) : null;
    }

    private static ulong? Total(IntPtr counter) =>
        PdhGetRawCounterValue(counter, out _, out var raw) == 0 && raw.Status is 0 or 1 && raw.First >= 0 ? (ulong)raw.First : null;

    /// <summary>Real network adapters that are connected. Virtual ones, such as a VPN's, would count the same bytes twice.</summary>
    private static unsafe Dictionary<ulong, Traffic>? Network()
    {
        const int up = 1;
        const byte hardware = 1, filter = 2;
        if (GetIfTable2(out var table) != 0) return null;
        try
        {
            var count = *(uint*)table;
            var rows = (Adapter*)(table + 8);
            var found = new Dictionary<ulong, Traffic>();
            for (var i = 0u; i < count; i++)
            {
                ref readonly var row = ref rows[i];
                if ((row.Flags & (hardware | filter)) == hardware && row.State == up) found[row.Luid] = new Traffic(row.InOctets, row.OutOctets);
            }
            return found;
        }
        finally { FreeMibTable(table); }
    }

    /// <summary>Numbers only, for a failed test.</summary>
    internal static unsafe string DescribeAdapters()
    {
        if (GetIfTable2(out var table) != 0) return "none";
        try
        {
            var rows = (Adapter*)(table + 8);
            var lines = new List<string>();
            for (var i = 0u; i < *(uint*)table; i++)
                if (rows[i].State == 1) lines.Add($"type {rows[i].Luid >> 48} flags {rows[i].Flags:x2} in {rows[i].InOctets} out {rows[i].OutOctets}");
            return string.Join("; ", lines);
        }
        finally { FreeMibTable(table); }
    }

    /// <summary>MIB_IF_ROW2, down to the last field used. The names and addresses in it are never read.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    internal struct Adapter
    {
        [FieldOffset(0)] public ulong Luid;
        [FieldOffset(1152)] public byte Flags;
        [FieldOffset(1156)] public int State;
        [FieldOffset(1208)] public ulong InOctets;
        [FieldOffset(1280)] public ulong OutOctets;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, ExtendedAvailable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Line, Flags, Percent, Saver;
        public uint SecondsLeft, SecondsFull;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawCounter
    {
        public uint Status, TimeLow, TimeHigh;
        public long First, Second;
        public uint Count;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out PowerStatus status);

    [LibraryImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetIfTable2(out IntPtr table);

    [LibraryImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void FreeMibTable(IntPtr table);

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [LibraryImport("pdh.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int PdhCollectQueryData(IntPtr query);

    [LibraryImport("pdh.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int PdhGetRawCounterValue(IntPtr counter, out uint type, out RawCounter value);

    [LibraryImport("pdh.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int PdhCloseQuery(IntPtr query);
}
