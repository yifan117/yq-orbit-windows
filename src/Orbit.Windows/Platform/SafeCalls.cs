using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Orbit.Core.Files;

namespace Orbit.Windows.Platform;

/// <summary>
/// Makes new files that Windows deletes by itself unless they're finished, so a crash can't leave part of one behind.
/// The finished file is renamed through the handle that wrote it, so nothing can be swapped in between.
/// </summary>
internal partial class SafeCalls : FileCalls
{
    private const int Rename = 3, Disposition = 4;

    public override string? RealPath(SafeFileHandle file) => LaunchCheck.RealPath(file);

    public override FileStream Create(string path, bool downloaded)
    {
        const uint readWriteDelete = 0xC0010000, createNew = 1, normal = 0x80;
        var handle = CreateFile(FileGuard.Raw(path), readWriteDelete, 0, IntPtr.Zero, createNew, normal, IntPtr.Zero);
        if (handle.IsInvalid) throw Failed();
        if (downloaded) DownloadMark.Add(path); // Before the next line, which stops anything else being opened by name.
        // A drive that can't do this still gets the ordinary clean-up.
        return new Unfinished(handle, DeleteOnClose(handle, true));
    }

    public override void Finish(FileStream file, string path, string target)
    {
        var handle = file.SafeFileHandle;
        // A file still marked would vanish when it's closed. NTFS won't rename one, but another kind of drive might.
        if (!DeleteOnClose(handle, false) && file is Unfinished { Marked: true }) throw Failed();
        if (NameFile(handle, FileGuard.Raw(target))) return;
        var problem = Failed();
        DeleteOnClose(handle, true);
        throw problem;
    }

    private sealed class Unfinished(SafeFileHandle handle, bool marked) : FileStream(handle, FileAccess.ReadWrite)
    {
        public bool Marked => marked;
    }

    protected virtual unsafe bool DeleteOnClose(SafeFileHandle file, bool delete)
    {
        var flag = (byte)(delete ? 1 : 0);
        return SetFileInformationByHandle(file, Disposition, &flag, 1);
    }

    /// <summary>Fails if the name is taken, because the first field of the request, "replace", stays zero.</summary>
    protected virtual unsafe bool NameFile(SafeFileHandle file, string target)
    {
        // Flags, then the folder's handle, both zero, then the name's length in bytes and the name.
        var lengthAt = 2 * IntPtr.Size;
        var request = new byte[lengthAt + sizeof(int) + (target.Length + 1) * sizeof(char)];
        fixed (byte* start = request)
        {
            *(int*)(start + lengthAt) = target.Length * sizeof(char);
            target.AsSpan().CopyTo(new Span<char>(start + lengthAt + sizeof(int), target.Length));
            return SetFileInformationByHandle(file, Rename, start, request.Length);
        }
    }

    private static Exception Failed()
    {
        var code = Marshal.GetLastPInvokeError();
        var message = new Win32Exception(code).Message;
        return code == 5 ? new UnauthorizedAccessException(message) : new IOException(message, unchecked((int)0x80070000) | code);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint create, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, void* request, int length);
}
