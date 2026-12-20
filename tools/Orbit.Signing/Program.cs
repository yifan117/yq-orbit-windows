using System.Security.Cryptography;
using System.Text;
using Orbit.Core.Updates;

const string Usage = """
    orbit-signing new-key PRIVATE.pem
    orbit-signing sign PRIVATE.pem VERSION orbit-windows-setup.exe [MINIMUM-WINDOWS]
    orbit-signing verify PUBLIC-KEY VERSION orbit-windows-setup.exe
    """;

try
{
    return args switch
    {
        ["new-key", var path] => NewKey(path),
        ["sign", var key, var version, var installer] => Sign(key, version, installer, "10.0.19041"),
        ["sign", var key, var version, var installer, var windows] => Sign(key, version, installer, windows),
        ["verify", var key, var version, var installer] => Verify(key, version, installer),
        _ => Fail(Usage),
    };
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or UpdateException)
{
    return Fail(e.Message);
}

static int NewKey(string path)
{
    var passphrase = Ask("New passphrase (12 characters or more): ");
    if (passphrase.Length < 12) return Fail("That passphrase is too short. No key was made.");
    if (passphrase != Ask("Same passphrase again: ")) return Fail("The passphrases don't match. No key was made.");
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pem = key.ExportEncryptedPkcs8PrivateKeyPem(passphrase, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    // CreateNew, so an existing key can never be overwritten.
    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) file.Write(Encoding.ASCII.GetBytes(pem));
    Console.WriteLine("Public key, for UpdateKeys.cs:");
    Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    return 0;
}

static int Sign(string keyPath, string versionText, string installer, string windows)
{
    var version = Version(versionText);
    CheckName(installer);
    using var key = ECDsa.Create();
    key.ImportFromEncryptedPem(File.ReadAllText(keyPath), Ask("Passphrase: "));
    var (size, hash) = Measure(installer);
    var manifest = UpdateManifest.For(version, size, hash, windows).ToBytes();
    var signature = UpdateManifest.Sign(manifest, key);
    // Read it back the way Orbit will, so a manifest Orbit would refuse is never written.
    UpdateManifest.Verify(manifest, signature, [Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())]);
    var folder = Path.GetDirectoryName(Path.GetFullPath(installer))!;
    File.WriteAllBytes(Path.Combine(folder, UpdateManifest.FileName), manifest);
    File.WriteAllBytes(Path.Combine(folder, UpdateManifest.SignatureName), signature);
    Console.WriteLine($"Signed Orbit {version}: {size} bytes, SHA-256 {hash}");
    return 0;
}

static int Verify(string publicKey, string versionText, string installer)
{
    var version = Version(versionText);
    CheckName(installer);
    var folder = Path.GetDirectoryName(Path.GetFullPath(installer))!;
    var manifest = UpdateManifest.Verify(File.ReadAllBytes(Path.Combine(folder, UpdateManifest.FileName)),
        File.ReadAllBytes(Path.Combine(folder, UpdateManifest.SignatureName)), [publicKey]);
    if (manifest.Version != version.ToString()) return Fail($"The manifest is for {manifest.Version}, not {version}.");
    if (Measure(installer) != (manifest.Size, manifest.Sha256)) return Fail("The installer doesn't match its manifest.");
    Console.WriteLine($"Good: Orbit {manifest.Version}, Windows {manifest.MinimumWindows} or later.");
    return 0;
}

static SemVersion Version(string text) => SemVersion.TryParse(text, out var version) && version.ToString() == text
    ? version : throw new ArgumentException($"{text} isn't a version like 0.1.0-beta.2.");

static void CheckName(string installer)
{
    if (Path.GetFileName(installer) != UpdateManifest.InstallerName) throw new ArgumentException($"The installer must be named {UpdateManifest.InstallerName}.");
}

static (long Size, string Hash) Measure(string path)
{
    using var file = File.OpenRead(path);
    return (file.Length, Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant());
}

static string Ask(string prompt)
{
    Console.Error.Write(prompt);
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var text = new StringBuilder();
    while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
    {
        if (key.Key == ConsoleKey.Backspace) text.Length = Math.Max(0, text.Length - 1);
        else if (!char.IsControl(key.KeyChar)) text.Append(key.KeyChar);
    }
    Console.Error.WriteLine();
    return text.ToString();
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
