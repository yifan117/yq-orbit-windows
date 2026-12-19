namespace Orbit.Core.Updates;

public static class UpdateKeys
{
    /// <summary>
    /// The public keys that may sign updates, as base64 SubjectPublicKeyInfo. docs/updates.md says how the owner makes one.
    /// While this is empty Orbit still checks for updates and links to the release page, but never downloads or runs one.
    /// </summary>
    public static IReadOnlyList<string> Production { get; } = [];
}
