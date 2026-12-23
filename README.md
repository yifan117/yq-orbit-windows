# Orbit for Windows by YQ Software Solutions

Music controls, a file shelf, Focus and break timers, Keep awake, AI usage and small text tools, in a panel at the top of your Windows desktop. It is the Windows edition of [Orbit for Mac](https://github.com/yifan117/yq-orbit).

## Download

**[Download Orbit 0.1.0 Beta 1](https://github.com/yifan117/yq-orbit-windows/releases/tag/v0.1.0-beta.1)** for Windows 10 version 2004 or later, on a 64-bit Intel or AMD PC. Unzip it and open `Orbit.exe`. You don't need to install .NET.

This beta isn't code signed, so Windows may warn you before opening it. Only continue if you downloaded it from the link above. Beta 1 can't check for updates, so look at the [releases page](https://github.com/yifan117/yq-orbit-windows/releases) for newer versions. Later versions can check from Settings.

From 0.1.0 Beta 2, releases also include a setup program, `orbit-windows-setup.exe`. It installs Orbit for your Windows account without admin rights, in `%LOCALAPPDATA%\Programs\Orbit`, and adds it to the Start menu. A desktop shortcut and opening at sign-in are optional. Run a newer one to update. It asks Orbit to close first and keeps your settings. To remove Orbit, go to **Installed apps** in Windows Settings, where you can also choose to delete your settings. The setup program isn't code signed either.

![The four steps of Orbit's setup program, with both extras turned off](docs/setup.png)

To remove a copy from the ZIP, turn off its startup setting if you use it, quit it and delete the folder you unzipped. To remove your settings too, delete `%APPDATA%\YQ Software Solutions\Orbit`.

## What it does

- **Music** controls the app Windows lists as playing, such as Spotify or a browser. Skip and seek work when that app supports them.
- **Shelf** holds up to 24 files between apps. Drop them in, then drag copies out. Your originals stay where they are.
- **Focus** runs focus and break timers, with presets and an optional automatic next timer.
- **Awake** stops your PC going to sleep on its own, for a set time or until you stop it. Choosing Sleep or closing the lid still works as usual.
- **AI usage** shows what is left of your ChatGPT and Claude allowances, and can estimate token costs from local logs.
- **Tools** has an app launcher, quick notes, a prompter, a stopwatch, snippets, clipboard history, app volume, world clocks, a math pad, text cleanup, dev tools, text comparison, a file converter, screenshots, text copied from the screen and an eyedropper. Search finds them by name or purpose, so *timezone* finds World clocks.

Orbit starts as a notch at the top of the screen. Click it to open. Drag it away and it becomes a pill you can leave anywhere. Drag it back to the top centre, or choose **Return to the top** in its menu, to dock it again.

Press **Ctrl+Alt+O** to open or close it from anywhere, or **Ctrl+Alt+K** to search Tools. Orbit hides while a full-screen app is running.

### Search, launcher and snippets

Type in the search box and press **Enter** to open the first match. The **Down** arrow moves to the rest. **Esc** goes back a step, then closes Orbit and returns you to the app you were using.

- **Launcher** holds up to 40 apps and shortcuts on this PC. Orbit opens exactly the file you picked and never runs what you type in search. It follows links and shortcuts first, and refuses any that lead to another computer, a script or a document. Shortcuts to websites, Store apps and links such as `steam:` work. A shortcut can still pass its own options to the app it opens.
- **Snippets** keeps up to 100 pieces of text, each with a short name. Type the name in search and press **Enter** to copy the text, then paste it yourself. Orbit doesn't type for you or watch your keyboard.
- **Edit tools and tabs** chooses what My tools shows, gives a tool its own tab and changes the order. All tools and search always include everything, and you can reset both lists.

![Finding World clocks by typing timezone, the launcher, and editing tabs](docs/quick-search.png)

### Notes, prompter and stopwatch

- **Quick notes** keeps one plain-text note of up to 50,000 characters. It saves within a second of a change, and again when you leave the page or quit.
- **Prompter** scrolls that note as a script while you read. **Space** reads or pauses, **Up** and **Down** move a line, **Left** and **Right** change the speed, and **Home** goes back to the top. It keeps going while you use another app and never takes the keyboard. With Windows' animation effects off, it turns a page at a time instead of scrolling.
- **Stopwatch** keeps up to 100 laps. It keeps counting while Orbit is closed and while your PC sleeps, and changing the PC's date or time doesn't affect it. If Windows restarts while it's running, it goes by the date and time until you next open Stopwatch, then counts as before.

![A note, the same note in Prompter, and a stopwatch with three laps](docs/notes-prompter-stopwatch.png)

### Convert & zip

Choose **Convert & zip** on the Shelf, or find it in Tools. It works with what's on the Shelf and saves new files beside the originals, or in a folder you choose. It never changes or replaces a file.

- **Images** can be saved as JPEG, PNG, TIFF or PDF, and as HEIC if this PC has the codec. It opens JPEG, PNG, GIF, BMP and TIFF, plus HEIC, AVIF and WebP where Windows can read them. Copies leave out camera, location and author details, use standard sRGB colours and are at most 8,192 pixels on the longest side. Only the first page or frame is saved. If a file was cut short, Orbit says part of the picture may be missing and marks the copy as incomplete. Images over 120 megapixels or 512 MB aren't converted.
- **ZIP** packs files and folders unchanged, so photos inside keep their details. Links inside folders are left out. If Orbit can't read a file it stops and says which one, instead of leaving it out. A ZIP can hold up to 50,000 files and folders, or 20 GB.

Everything happens on this PC. Files on other computers, and cloud files that aren't downloaded, are refused with a message. Orbit doesn't open ZIP files, as File Explorer already does, and it doesn't make GIFs from videos.

![Convert & zip, with a photo and three documents ready to pack](docs/images/convert-zip.png)

### Capture, copy text and eyedropper

These look at your screen only when you press their buttons. Orbit steps out of the way, takes a still picture of each display and lets you pick from it. **Esc** or a right-click cancels. The picker also closes if you lock the PC, a display changes, another window comes forward or you leave it for two minutes.

- **Capture** takes an area, a window or a whole display. Then copy it, save it as a PNG or add it to the Shelf, which saves it first. It saves in Pictures unless you choose another folder, and never replaces a file. A window is captured as it appears, so anything in front of it is included. Orbit doesn't record video.
- **Copy text** reads the words in an area with the text recognition built into Windows, and copies them. It needs a Windows language that includes recognition, and says so if there isn't one.
- **Eyedropper** copies the colour of any pixel as a hex code such as `#FF8229`, with a magnified view to aim with.

The arrow keys move the pointer one pixel, or ten with **Shift**, and **Enter** picks. For an area, press **Enter** at two opposite corners. Apps can block screenshots, and Orbit leaves their windows blank or missing. On an HDR display, colours are the standard ones Windows gives Orbit.

![Picking an area, the eyedropper's magnified view, and a capture ready to copy or save](docs/images/capture.png)

On Windows 11, **Liquid glass** in Settings blurs what is behind Orbit. It is off until you turn it on. Windows draws the blur, so Orbit never sees your screen. Orbit goes back to its solid look when transparency effects are off, or when you use a contrast theme, energy saver or Remote Desktop.

![Orbit's solid look above its liquid glass look, over light, dark and busy backgrounds](docs/images/liquid-glass.png)

The first time you open Orbit, a short guide shows where it lives, its shortcuts and the private features you can turn on. You can skip it, or see it again with **Show guide** in Settings.

![Orbit's three-step guide, with every private feature turned off](docs/first-run-guide.png)

## Updates

Choose **Check now** in Settings, or turn on daily checks. A small dot means there is a newer version, and **Review** shows what changed. You can skip a version.

Copies from the ZIP link to the release page. Installed copies are designed to update themselves, but this stays off until releases are signed with Orbit's update key. [How updates work](docs/updates.md) explains the checks.

## Privacy

Orbit has no account, analytics or server of its own. These features do nothing until you turn them on or use them:

- **Clipboard history** stays in memory, is cleared when you quit, and skips copies that password managers mark as private.
- **Screen tools** read the screen only when you use one. The picture is held only in memory unless you save or copy it. Discarding it or quitting clears it, and Orbit uploads nothing. If clipboard history or sync is on in Windows, it may keep pictures, text and colours you copy. A folder that syncs, such as Pictures in OneDrive, also syncs captures saved there.
- **Allowance checks** run the Codex or Claude Code program already on your PC, which contacts its own provider. Orbit never reads your sign-in details.
- **Daily update checks** ask GitHub for this app's list of releases. Orbit sends no version, account or identifier.
- **Local history** reads token counts from Codex and Claude Code logs on your PC. Nothing is uploaded.

Settings are stored in `%APPDATA%\YQ Software Solutions\Orbit`, including your pinned apps and snippets. **Snippets and your quick note are saved as plain text and aren't encrypted**, so don't keep passwords in them. If Orbit finds damaged settings, it keeps what it can read and moves the original to `settings.damaged.json`, then `settings.damaged-2.json` and so on, up to five.

The note has its own file there, `note.txt`. If that file is damaged, too long or changed by another app while Orbit is open, Orbit moves it to `note.kept.txt` before saving over it, then to `note.kept-2.txt` and so on, up to five. It never replaces one of these. Once there are five, Orbit tells you and stops saving over the note until you move or delete one. Until then, what you type is in `note.txt.tmp`.

## Code signing policy

**Current releases are not code signed.** We plan to apply to [SignPath Foundation](https://signpath.org/), which signs open-source software for free. It has not approved or reviewed Orbit. If Orbit is accepted, signed releases will use free code signing provided by [SignPath.io](https://signpath.io/), with a certificate by SignPath Foundation, and this section will say so.

- **Committer, reviewer and approver:** [yifan117](https://github.com/yifan117). Changes from anyone else need their review, and they will approve each signing request.
- **Builds:** signed releases will be built from this repository by [GitHub Actions](.github/workflows/package.yml).
- **Privacy:** this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. See [Privacy](#privacy) for the features that involve other programs.

## Build from source

You need Windows 10 version 2004 or later and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet test Orbit.sln
dotnet run --project src/Orbit.Windows
```

`Orbit.Core` holds the logic and has no user interface code, so it can be tested on its own. `Orbit.Windows` holds the panel and everything that talks to Windows.

Run `tools/package.ps1` to build the ZIP with .NET included. It is saved in `dist`. To build the setup program from the same files, run `installer/get-inno.ps1`, which unpacks a pinned copy of [Inno Setup](https://jrsoftware.org/isinfo.php) in `dist`, then `installer/build.ps1`. The [Package workflow](.github/workflows/package.yml) also installs, updates, repairs and removes Orbit on a clean computer, and goes through the first-run guide.

To draw every page with sample data, for reviewing a visual change, run a debug build with `--snapshots FOLDER`. Run `tools/make-icon.ps1` to redraw the app icon.

## Licence

[GPL-3.0-or-later](LICENSE). See [NOTICE](NOTICE.md) for origins and third-party components, and [TRADEMARKS](TRADEMARKS.md) for use of the Orbit name and artwork. Report security issues privately, as described in [SECURITY](SECURITY.md).
