using System.Security.Cryptography;
using System.Text.Json;

namespace Orbit.Core.Updates;

public enum CheckOutcome { UpToDate, Available, Offline, RateLimited, Failed }

/// <summary>Checks for updates and prepares verified ones. It decides what is safe. The app decides when to check and when to install.</summary>
public sealed class Updater
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    private readonly UpdateSource _source;
    private readonly IClock _clock;
    private readonly IReadOnlyList<string> _keys;
    private readonly string _statePath;
    private readonly string _folder;
    private readonly object _saving = new();
    private DateTimeOffset? _retryAt;
    private DateTimeOffset? _limitedUntil;

    public Updater(SemVersion current, UpdateSource source, IClock clock, IReadOnlyList<string> keys, string statePath, string folder)
    {
        (Current, _source, _clock, _keys, _statePath, _folder) = (current, source, clock, keys, statePath, folder);
        State = UpdateState.Load(statePath);
        // Show an update found before a restart without asking again. The saved text gets the same limits as a new reply.
        if (SemVersion.TryParse(State.AvailableVersion, out var version) && version > current && (current.IsPrerelease || !version.IsPrerelease))
            Available = new(version, ReleaseNotes.PlainText(State.AvailableNotes), State.AvailableInstaller);
    }

    public SemVersion Current { get; }
    public UpdateState State { get; }
    public AvailableUpdate? Available { get; private set; }
    public bool IsSkipped => Available is { } update && State.SkippedVersion == update.Version.ToString();
    /// <summary>Orbit should leave this version until the user asks for it.</summary>
    public bool IsHeld => Available is { } update && State.HeldVersion == update.Version.ToString();
    /// <summary>False until the owner's public key is built into the app.</summary>
    public bool CanVerify => _keys.Count > 0;

    /// <summary>How long until the next daily check is due. Zero means now.</summary>
    public TimeSpan UntilNextCheck()
    {
        var now = _clock.Now;
        var due = State.LastChecked is { } last && last <= now ? last + Interval : now; // A clock set back must not stop checks.
        foreach (var hold in new[] { _retryAt, _limitedUntil })
            if (hold > due) due = hold.Value;
        return due > now ? due - now : TimeSpan.Zero;
    }

    public async Task<CheckOutcome> CheckAsync(CancellationToken cancel)
    {
        // Keep to GitHub's limit even if the user presses the button again.
        if (_limitedUntil > _clock.Now) return CheckOutcome.RateLimited;
        _retryAt = _clock.Now + RetryAfterFailure; // Set first, so no kind of failure can repeat quickly.
        try
        {
            var found = ReleaseFeed.Newest(await _source.ReleasesAsync(cancel).ConfigureAwait(false), Current);
            Available = found;
            (State.AvailableVersion, State.AvailableNotes, State.AvailableInstaller) = (found?.Version.ToString(), found?.Notes, found?.HasInstaller ?? false);
            State.LastChecked = _clock.Now;
            (_retryAt, _limitedUntil) = (null, null);
            Save();
            return found is null ? CheckOutcome.UpToDate : CheckOutcome.Available;
        }
        catch (RateLimitedException e)
        {
            (_retryAt, _limitedUntil) = (null, e.Until);
            return CheckOutcome.RateLimited;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or UpdateException)
        {
            return e is HttpRequestException { StatusCode: null } ? CheckOutcome.Offline : CheckOutcome.Failed;
        }
    }

    public void Skip(bool skip)
    {
        State.SkippedVersion = skip ? Available?.Version.ToString() : null;
        Save();
    }

    /// <summary>Stops Orbit installing a version by itself, or with null allows it again. The user can always install it.</summary>
    public void Hold(SemVersion? version)
    {
        State.HeldVersion = version?.ToString();
        Save();
    }

    /// <summary>Downloads an update, and returns it only if the signature, version, size and hash are all right.</summary>
    /// <exception cref="UpdateException">It was refused.</exception>
    /// <exception cref="UpdateNotSavedException">This PC couldn't save it.</exception>
    /// <exception cref="HttpRequestException">It couldn't be downloaded.</exception>
    /// <exception cref="RateLimitedException">GitHub asked Orbit to wait.</exception>
    public async Task<PreparedUpdate> PrepareAsync(AvailableUpdate update, Version windows, IProgress<double>? progress, CancellationToken cancel)
    {
        if (!CanVerify) throw new UpdateException("This copy of Orbit can’t check who made an update. Download it from the release page.");
        if (_limitedUntil is { } limit && limit > _clock.Now) throw new RateLimitedException(limit);
        try { return await DownloadAsync(update, windows, progress, cancel).ConfigureAwait(false); }
        catch (RateLimitedException e)
        {
            _limitedUntil = e.Until;
            throw;
        }
    }

    private async Task<PreparedUpdate> DownloadAsync(AvailableUpdate update, Version windows, IProgress<double>? progress, CancellationToken cancel)
    {
        var bytes = await _source.AssetAsync(update.Version, UpdateManifest.FileName, UpdateManifest.MaxBytes, cancel).ConfigureAwait(false);
        var signature = await _source.AssetAsync(update.Version, UpdateManifest.SignatureName, UpdateManifest.MaxSignatureBytes, cancel).ConfigureAwait(false);
        var manifest = UpdateManifest.Verify(bytes, signature, _keys);
        var version = manifest.CheckAllowed(update.Version, Current, SemVersion.TryParse(State.HighestSigned, out var seen) ? seen : null, windows);
        State.HighestSigned = version.ToString();
        Save();

        CleanDownloads();
        string? folder = null;
        try
        {
            folder = UpdateFolder.CreateNew(_folder);
            var path = Path.Combine(folder, UpdateManifest.InstallerName);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                long done = 0;
                await _source.DownloadAsync(version, manifest.File, manifest.Size, async (chunk, token) =>
                {
                    hash.AppendData(chunk.Span);
                    await file.WriteAsync(chunk, token).ConfigureAwait(false);
                    progress?.Report((double)(done += chunk.Length) / manifest.Size);
                }, cancel).ConfigureAwait(false);
            }
            if (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() != manifest.Sha256)
                throw new UpdateException("The download doesn’t match what Orbit’s developer signed, so it was deleted.");
            return new PreparedUpdate(version, manifest, path);
        }
        catch (Exception e)
        {
            if (folder is not null) UpdateFolder.Delete(folder);
            if (e is IOException or UnauthorizedAccessException)
                throw new UpdateNotSavedException("Orbit couldn’t save the update. Check that your drive has enough space.", e);
            throw;
        }
    }

    /// <summary>Removes installers left from earlier updates.</summary>
    public void CleanDownloads() => UpdateFolder.Clean(_folder);

    private void Save()
    {
        // Being unable to remember a check must not stop it.
        // A check can finish while the user skips a version, so take turns with the file.
        try { lock (_saving) State.Save(_statePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
