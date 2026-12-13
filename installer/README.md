# Spotify Radio Installer

Run the versioned Spotify Radio Bridge installer and select the launcher directory, or extract the CLI ZIP and run `SpotifyRadio.cmd --help`. See the [main README](../README.md) for installation, updates and audio setup.

## Components

- `src/Setup.cs` implements the Windows Forms interface. It extracts the private Node.js runtime and the mod payload to a temporary folder and runs `Install.mjs`.
- `src/ReleaseUpdater.cs` checks the stable GitHub release, verifies the installer and opens the next setup version.
- `src/Locales.json` contains the translations. English is the default on every launch. Diagnostic details and command-line output use English.
- `src/AudioCheck.cpp` inspects Windows outputs and previews Spotify audio.
- `src/audio-setup.mjs` exports audio and playback diagnostics without track names, personal paths or device names.
- `Build.ps1` builds the x64 installer and the CLI ZIP with the same mod files, Node.js and audio checker. Setup reuses the existing loader or installs the hash-verified ViceHook 0.3.2 script loader with its upstream notices.

## Verify

Run `build-all.cmd` first. In PowerShell, replace `PASTE_YOUR_GTA_VI_DATA_FOLDER_HERE` with the full path of the folder that directly contains `data.rpf`.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Verify.ps1 -GameFolder "PASTE_YOUR_GTA_VI_DATA_FOLDER_HERE"
```

The verification uses copies of the game resources. It checks installation and removal, migration from `mods` to `bin\mods`, preservation of settings and other mods, and the guard against changes while Jaxe is running.

## Publish an update

Use a stable tag in the form `vMAJOR.MINOR.PATCH`. Match the tag to the assembly version in `Setup.cs`, the installer manifest, and the CLI version in `Install.mjs`. Keep the assembly name `SpotifyRadioBridgeSetup`. Upload `SpotifyRadioBridgeSetup-vMAJOR.MINOR.PATCH.exe` and a `SHA256SUMS-vMAJOR.MINOR.PATCH.txt` containing its SHA-256 and exact filename. Verify both files before making the release the latest stable version. The updater follows the repository’s public latest release link over HTTPS and verifies that both downloads originate from this repository’s GitHub asset storage. [GitHub release assets](https://docs.github.com/en/repositories/releasing-projects-on-github/linking-to-releases)
