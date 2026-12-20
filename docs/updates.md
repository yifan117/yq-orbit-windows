# Updates

How Orbit for Windows finds and installs updates, and what the owner does to publish one.

## What Orbit does

- **Checking** asks `api.github.com` for this repository's 30 newest releases. It happens when someone presses **Check now**, or once a day if they turn that on. Requests say only `Orbit-for-Windows`: no version, account, cookie or identifier. GitHub sees the IP address, as it does for any visitor.
- **Choosing** follows SemVer. People on a beta are offered newer betas and final releases. Everyone else is offered only final releases.
- **Portable copies** link to the release page. They never download anything themselves.
- **Installed copies** can download the installer and run it, either straight away or when Orbit quits. An installed copy is one running from the folder that Orbit's installer recorded for this user.

Automatic installs leave a version alone once the user skips it, cancels it or turns it down, or once it is refused or its installer has run. The user can still choose to install it. An automatic download that stops for any other reason waits a day.

**Installing stays off until a public key is built into the app.** Until then installed copies link to the release page too.

## Why an update can be trusted

Each release carries a small manifest with the version, file name, size, SHA-256 and minimum Windows version, and a separate ECDSA P-256 signature of it. Orbit checks the signature with the public key built into the copy already on the PC. Someone who takes over the GitHub account or a build can't make a valid one without the private key, which never goes to GitHub.

Orbit refuses an update if:

- the signature, size or SHA-256 is wrong, or the manifest is for another product or release
- it isn't newer than this copy, or is older than the newest signed update this PC has seen
- it needs a newer Windows
- a download address isn't HTTPS on one of GitHub's expected hosts, or a file is larger than the signed size
- the file changed after the download, or another file was put beside it. Orbit checks again, holds the file open while it starts, and starts it from its real location, so it can't be swapped in between
- Orbit is running as administrator, because other programs can write to the folders it uses

**What this doesn't cover:** someone who controls GitHub's replies can hide a new release. Someone who already runs programs as the same Windows user can change Orbit itself. A signature says who made a file, not that it has no mistakes.

## Set up the key (owner, once)

Only the owner does this, on their own PC. Nobody else, and no workflow or assistant, should hold the private key.

1. Make the key, somewhere outside any repository. Choose a long passphrase.

   ```powershell
   dotnet run --project tools/Orbit.Signing -- new-key D:\orbit-update-key.pem
   ```

2. Keep two copies of the file offline, and the passphrase in a password manager. **If both are lost, installed copies can't update themselves again** and people must download the next version by hand.
3. Put the public key it prints in `src/Orbit.Core/Updates/UpdateKeys.cs`, between the brackets in quotes, through a normal pull request. The public key isn't secret.
4. Release that version. Copies from before it have no key, so people install it by hand once. Later updates can install themselves.

## Publish an update (owner, each release)

1. Build the installer from the tagged commit and test it. Any code signing happens now, because it changes the file.
2. Sign it. This writes `orbit-windows-update.json` and `orbit-windows-update.json.sig` beside it.

   ```powershell
   dotnet run --project tools/Orbit.Signing -- sign D:\orbit-update-key.pem 0.1.0-beta.2 D:\release\orbit-windows-setup.exe
   ```

   If it needs a newer Windows than 10.0.19041, add that version at the end.
3. Check it against the public key in `UpdateKeys.cs`.

   ```powershell
   dotnet run --project tools/Orbit.Signing -- verify PUBLIC-KEY 0.1.0-beta.2 D:\release\orbit-windows-setup.exe
   ```

4. Make a **draft** release tagged `v` and the version. Attach `orbit-windows-setup.exe`, both manifest files and the ZIP, then publish it, marked as a prerelease if it is one. Orbit ignores drafts, so nobody sees a half-finished release.

Don't reuse a version or replace its files. To withdraw a bad release, publish a higher version: copies that saw the bad one will refuse anything older.

## Change the key

Orbit accepts any key in `UpdateKeys.cs`. Add the new one beside the old, release that signed with the **old** key, then sign later releases with the new key and remove the old one. If the private key may have been copied, remove the old key straight away and tell people to download the next version by hand.

## For developers

Tests make throwaway keys in memory and run a small HTTPS server on this PC, so they never contact GitHub. A debug build can use such a server too. See `UpdateTestServer.cs`, which release builds leave out.

The app starts the installer with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`, and adds `/RELAUNCH` when Orbit should open again afterwards. The installer waits for Orbit to finish, replaces the files and keeps the user's settings.
