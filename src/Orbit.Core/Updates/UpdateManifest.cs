using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.Core.Updates;

/// <summary>An update was refused. The message is safe to show.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>This PC couldn't keep the download, such as when the drive is full. The message is shown to the user.</summary>
public sealed class UpdateNotSavedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Describes one installer. It is published beside a detached ECDSA P-256 signature made with the owner's private key,
/// so a hash from the same page as the file is never mistaken for proof of who made it.
/// </summary>
public sealed record UpdateManifest(
    int Format, string Product, string Version, string File, long Size, string Sha256, string MinimumWindows)
{
    public const string FileName = "orbit-windows-update.json";
    public const string SignatureName = "orbit-windows-update.json.sig";
    public const string InstallerName = "orbit-windows-setup.exe";
    public const string ProductName = "orbit-windows-x64";
    public const int MaxBytes = 16 * 1024;
    public const int MaxSignatureBytes = 256;
    public const long MaxInstallerBytes = 300L * 1024 * 1024;

    /// <summary>Signed along with the manifest, so a signature made for anything else can't be reused here.</summary>
    private static readonly byte[] Purpose = Encoding.ASCII.GetBytes("Orbit for Windows update manifest 1\n");

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        MaxDepth = 4,
    };

    public static UpdateManifest For(SemVersion version, long size, string sha256, string minimumWindows) =>
        new(1, ProductName, version.ToString(), InstallerName, size, sha256, minimumWindows);

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Options);

    public static byte[] Sign(byte[] manifest, ECDsa key) =>
        Encoding.ASCII.GetBytes(Convert.ToBase64String(key.SignData([.. Purpose, .. manifest], HashAlgorithmName.SHA256)));

    /// <summary>Checks the signature over the exact bytes first, and only then reads them.</summary>
    /// <param name="keys">Public keys as base64 SubjectPublicKeyInfo. More than one lets a key be replaced.</param>
    public static UpdateManifest Verify(byte[] manifest, byte[] signature, IReadOnlyCollection<string> keys)
    {
        if (manifest.Length is 0 or > MaxBytes || signature.Length is 0 or > MaxSignatureBytes || !IsSigned(manifest, signature, keys))
            throw new UpdateException("This update isn’t signed by Orbit’s developer, so it wasn’t installed.");
        try
        {
            var read = JsonSerializer.Deserialize<UpdateManifest>(manifest, Options);
            if (read is { Format: 1, Product: ProductName, File: InstallerName, Size: > 0 and <= MaxInstallerBytes, Version: not null }
                && read.Sha256 is { Length: 64 } hash && hash.All(char.IsAsciiHexDigitLower)
                && ReadWindowsVersion(read.MinimumWindows) is not null)
                return read;
        }
        catch (JsonException) { }
        throw new UpdateException("This version of Orbit can’t read the update. Download it from the release page.");
    }

    private static bool IsSigned(byte[] manifest, byte[] signature, IReadOnlyCollection<string> keys)
    {
        byte[] raw;
        try { raw = Convert.FromBase64String(Encoding.ASCII.GetString(signature).Trim()); }
        catch (FormatException) { return false; }
        if (raw.Length != 64) return false;
        byte[] data = [.. Purpose, .. manifest];
        return keys.Any(key =>
        {
            using var ecdsa = ReadKey(key);
            return ecdsa is not null && ecdsa.VerifyData(data, raw, HashAlgorithmName.SHA256);
        });
    }

    /// <summary>Null unless the text is a P-256 public key.</summary>
    public static ECDsa? ReadKey(string key)
    {
        var ecdsa = ECDsa.Create();
        try
        {
            var bytes = Convert.FromBase64String(key);
            ecdsa.ImportSubjectPublicKeyInfo(bytes, out var read);
            if (read == bytes.Length && ecdsa.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value) return ecdsa;
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { }
        ecdsa.Dispose();
        return null;
    }

    /// <summary>Refuses an update that isn't the one offered, isn't newer, replays an older offer or needs a newer Windows.</summary>
    /// <param name="highestSeen">The newest version ever seen with a good signature on this PC.</param>
    public SemVersion CheckAllowed(SemVersion offered, SemVersion current, SemVersion? highestSeen, Version windows)
    {
        if (!SemVersion.TryParse(Version, out var version) || version.ToString() != Version || !version.Equals(offered))
            throw new UpdateException("The update doesn’t match its release, so it wasn’t installed.");
        if (!(version > current)) throw new UpdateException("That version isn’t newer than the one you have.");
        if (highestSeen is not null && version < highestSeen)
            throw new UpdateException("A newer update has already been offered, so this older one wasn’t installed.");
        if (windows < ReadWindowsVersion(MinimumWindows)) throw new UpdateException($"Orbit {version} needs a newer version of Windows.");
        return version;
    }

    private static Version? ReadWindowsVersion(string? text) =>
        text?.Split('.') is { Length: 3 } parts && parts.All(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            ? System.Version.Parse(text) : null;
}
