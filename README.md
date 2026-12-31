# Spotify Radio Bridge

Play Spotify Desktop, your own music files, or imported YouTube and Plex playlists through the WKTT radio slot on supported Windows launchers. Use the same station in a vehicle, on a supported personal receiver, or on a portable radio you pick up or find in the world.

**[Download v1.9.7](https://github.com/Geovannisz/Spotify-Radio-Bridge/releases/tag/v1.9.7)** · [Quick setup](#install-or-update) · [Choose your music](#choose-your-music) · [Playback controls](#playback-controls) · [Troubleshooting](#troubleshooting)

| Download | Use it for |
| --- | --- |
| [Windows installer](https://github.com/Geovannisz/Spotify-Radio-Bridge/releases/download/v1.9.7/SpotifyRadioBridgeSetup-v1.9.7.exe) | Install, update, switch between Spotify and Local Radio, set up audio, or export diagnostics. |
| [Command Prompt ZIP](https://github.com/Geovannisz/Spotify-Radio-Bridge/releases/download/v1.9.7/SpotifyRadioBridgeCLI-v1.9.7.zip) | Install from CMD, import playlists, or prepare the official VISE installer. |

## Jaxe community mod

If **Mods > Spotify Radio** is already listed in Jaxe, close the game and click **Update** on that row. Keep **Mods** and **Spotify Radio** enabled, then use **Play**. Jaxe copies its cached package into `bin/mods` at launch and may replace files installed manually. The Jaxe catalog checks for the Spotify desktop app even when you intend to play local files. Multiplayer and benchmark mode skip this add-on.

Version 1.9.4 restored WKTT replacement on Jaxe 2026.12.23.3 with VISE 0.9.9 on Windows. When two ViceHook providers are loaded, the bridge prefers the one already loaded beside the mod and resolves all ten calls there. Otherwise it keeps the loader's imports. This does not change how other plugins select a provider. Wine and other ports have not been verified with this release.

Check `SpotifyRadioStartup.log` beside the loaded DLL for `trial entered`, `Replaced WKTT` and `source processes started`. The two numbers are the process ID and Windows uptime in milliseconds. To log detailed vehicle transitions, set `VehicleEntry=1` under `[Diagnostics]` in `SpotifyRadio.ini`.

## Windows runners using VISE

Close the game, click **Detect** and select the runner you actually use. Set **Game directory** to the folder containing `data.rpf`. On a clean recognized VISE runner, **Install** downloads the verified VISE 1.2.1 runtime and adds the radio to `plugins`. With an existing VISE installation, Setup can restore a missing ViceHook bridge for a matching official core. Disabled or conflicting loaders need manual review. Removing the radio leaves shared dependencies in place. Avoid installing the radio in both `mods` and `plugins`.

The [Windows VISE installer](https://github.com/letilav0/VISE/blob/v1.2.1/scripts/Install-VISE.cmd) and [Manager](https://github.com/letilav0/VISE/blob/v1.2.1/tools/vise-manager/src-tauri/src/runners.rs) supply the 74 Windows runner patterns in RunnerPatterns.txt. VODKA Continued uses mods beside vodka-continued.exe, including bin/mods. Run Update to migrate an existing root installation. Suspect 3 uses native/plugins beside its service DLL. Anachronic uses bin/plugins with VISE. For Coroq or Kelvaroq select the installed VISE-Hook bundle. Folder and filename detection cannot verify the game image, native bindings, VISE activation or audio stack. Check `vise.log` and the radio startup log for registration. Xbox Series 1.0.2.1 (1794606036) remains required. Wine/Proton playback is unverified. Native Linux ELF runners need a different plugin and audio backend.

## Finding the launcher

Use **Detect** in Setup or run `SpotifyRadio.cmd detect`. VODKA and Tequila can store the runtime path in `launcher-config.json` under `paths.larpExe` or `paths.larp_exe`. Select the directory containing the actual runner, not a folder containing only a launcher or setup program. The usual VODKA location is `%LOCALAPPDATA%\VODKA`. If multiple copies appear, select the one you use. Use **Game directory** separately for the folder containing `data.rpf`. Detection alone does not establish gameplay compatibility.

## Install or update

1. Close the game and its launcher. Wait for the radio helpers to exit.
2. Run **SpotifyRadioBridgeSetup-v1.9.7.exe**. Setup opens in English. Choose another language from the upper-right menu.
3. Review the directories detected by setup. Use **Browse** if either path is missing or points to a different installation.

   | Setup field | Directory to select |
   | --- | --- |
   | **Launcher directory** | The directory that contains your launcher files. Choose the directory above `bin` if the executable is inside it. See [Compatibility](#compatibility) for the Nerr and Vodka layouts. |
   | **Game Directory** | The directory that directly contains `data.rpf`. It can be on a separate drive from the launcher. |

4. Click **Install**, or **Update / Repair** if you already use the mod. Update keeps `SpotifyRadio.ini`, **User Music**, and imported libraries. Repair also reapplies the icon and label when an update has restored the supported stock files.
5. Choose **Use Spotify** or **Use Local Radio**. Start your launcher with mods enabled, load story mode or free roam, and tune to the station in the **WKTT** slot. In Jaxe, the setting is **System > Mods**. For the first test, use a vehicle with its radio turned on.

### Update the Windows installer

If your installer predates v1.9.0, download the latest installer manually once. From v1.9.0 onward, setup checks GitHub when you open it. You can also select **Check for updates**. Select **Get setup** and confirm to download and open a newer stable installer.

Setup verifies the download size, the SHA-256 checksum published alongside the release, and the installer version before opening the file. The previous installer stays available if the download fails or you cancel. The new installer uses the selected launcher and applies **Update / Repair** to an older managed installation after the game closes. If the game is still running, close it and press **Update / Repair** in the new window. Manual downloads and the CMD ZIP remain available on the release page.

Setup verifies the game resources it patches and stops if they belong to an unknown build or were changed by another tool. Use one radio replacement at a time.

## Choose your music

| Source | Setup | Playback |
| --- | --- | --- |
| **Spotify Radio** | Sign in to Spotify Desktop and pick a track or playlist once. Select **This computer** in Spotify. | Tuning in opens Spotify Desktop if needed and resumes the queue. |
| **Local Radio** | Choose **Use Local Radio** and select an existing library or open the default music folder. | MP3, WAV, FLAC, AAC, WMA and unprotected M4A or MP4 audio. Availability depends on the Windows codecs. |
| **YouTube library** | Import an authorized video or playlist with the [CLI](#youtube-and-plex-libraries). | Plays imported files from disk. |
| **Plex library** | Import a music playlist from your Plex Media Server with the [CLI](#youtube-and-plex-libraries). | Plays imported files from disk. |

Press **Ctrl+Shift+O** while the game is focused to switch sources without restarting. The panel choice applies to the current game session. Setup or the CLI changes the source for future sessions.

### Local Radio

Select **Choose music folder** to use your existing library in place. **Open music folder** opens that library or the default **User Music** directory. Enable **Include subfolders** to scan album directories. The station scans for changes during play and uses the filename when Windows supplies no track tags. [Supported Media Foundation formats](https://learn.microsoft.com/en-us/windows/win32/medfound/supported-media-formats-in-media-foundation)

- **File order** plays supported tracks in filename order. Turn on **Shuffle** in setup or in the radio panel for a shuffled library.
- **Playlist order** uses a UTF-8 `playlist.m3u8` at the root of the selected library. A valid custom playlist takes priority over shuffle. Paths can point to tracks inside included subfolders.

  ```text
  #EXTM3U
  Night Drive.flac
  Album/Sunday Morning.mp3
  ```

  In Notepad, save the file as **All files** with **UTF-8** encoding to keep the `.m3u8` extension.

- **ReplayGain** uses track-level tags in supported MP3 and FLAC files. Untagged files use bounded level adjustment.
- **Radio clock** can keep a file-based station advancing silently while you listen to another station or leave its range. Pausing the game or the player stops that clock. Set `Shuffle` and `RadioClock` under `[Radio]` in [the configuration file](config/SpotifyRadio.ini) to change their startup defaults.

### YouTube and Plex libraries

[Open the CLI](#install-from-command-prompt) and set `RADIO_LAUNCHER_DIR` as shown there. An import can run while the game is open, accepts up to 100 tracks, and replaces the library for that source after it finishes. Choose **YouTube library** or **Plex library** in the radio panel when the import is ready.

**YouTube.** Put [yt-dlp](https://github.com/yt-dlp/yt-dlp#installation) and [FFmpeg](https://ffmpeg.org/download.html) on `PATH`. Use a public video or playlist you are allowed to import. You can set `SPOTIFY_RADIO_YTDLP` or `SPOTIFY_RADIO_FFMPEG` to the full path of either executable.

```bat
SpotifyRadio.cmd import-youtube "%RADIO_LAUNCHER_DIR%" "https://www.youtube.com/watch?v=VIDEO_ID"
```

**Plex.** Use the origin of your Plex Media Server, a private token, and the numeric ID of a music playlist. FFmpeg is required if an imported track needs conversion. The command sends the token in a request header to the configured server. [Finding your Plex token](https://support.plex.tv/articles/204059436-finding-an-authentication-token-x-plex-token/)

```bat
set "SPOTIFY_RADIO_PLEX_URL=http://127.0.0.1:32400"
set "SPOTIFY_RADIO_PLEX_TOKEN=YOUR_PRIVATE_TOKEN"
SpotifyRadio.cmd import-plex "%RADIO_LAUNCHER_DIR%" "12345"
set "SPOTIFY_RADIO_PLEX_TOKEN="
```

Run the import again to refresh the library. With the game and launcher closed, run `source-youtube` or `source-plex` with the launcher directory to make that library the startup source.

## Playback controls

**Ctrl+Shift+O** opens the radio panel. Choose a source at the top. The center shows title, artist, track timing and playback controls. Use the bottom section to change radio volume, shuffle or the radio clock. It opens in English and offers the same 11 languages as setup. Spotify Desktop controls depend on what the media session exposes for the current track.

| Shortcut while the station plays | Action |
| --- | --- |
| Ctrl+Shift+Space | Play or pause |
| Ctrl+Shift+Left / Right | Previous or next track |
| Ctrl+Shift+Page Down / Page Up | Seek back or forward 10 seconds |
| Ctrl+Shift+Down / Up | Adjust the mod's output level |
| Ctrl+Shift+I | Show the current track and position when notifications are enabled |
| Ctrl+Shift+J | Toggle shuffle for file-based sources |
| Ctrl+Shift+K | Toggle the file-based radio clock |

In-game pop-ups are off by default, including after an upgrade. The radio wheel still displays station and track information. To restore control feedback and **Ctrl+Shift+I**, set `Notifications=1` under `[UI]` in `SpotifyRadio.ini` and restart the game. Set `StationNotifications` and `TrackNotifications` individually to 1 or 0 for automatic pop-ups.

### XInput controller shortcuts

With the game closed, open `SpotifyRadio.ini` in the active mods directory, shown by setup or `SpotifyRadio.cmd status`. Set `Enabled=1` under `[Controller]`. On an older install, copy the section from [the default configuration](config/SpotifyRadio.ini).

Hold **LB + RB**, then press **A** for play/pause, **D-pad left/right** to change tracks, **D-pad up/down** to change volume, **X** for track info, or **Y** for shuffle. Change each action or modifier in the INI using `A`, `B`, `X`, `Y`, `LB`, `RB`, `LS`, `RS`, `UP`, `DOWN`, `LEFT`, `RIGHT`, `START`, or `BACK`. Choose two distinct modifiers and use `OFF` to disable an action. `Slot` selects XInput pad `0`–`3`. The game also receives those presses.

## Receivers and audio

- **Vehicles.** Use the stock radio controls. When you get out, a car whose radio is still powered can keep playing nearby.
- **Personal receivers.** A supported on-foot player receiver can use the custom station.
- **Portable and scenario radios.** Tune a radio in your hands or approach an existing radio while on foot. Discovery works within about five metres. Once detected, the mod uses the receiver's power, tuning, volume, and position. You can keep hearing it from farther away according to the configured listening range.
- **Audio modes.** File-based sources play through the default Windows output with the mod's spatial mix. For Spotify, choose direct playback for one audio output or set up spatial playback for distance, stereo position, and automatic level matching.

| Spotify mode | Setup and behavior |
| --- | --- |
| **Direct** | In setup, select **Use Spotify's normal output**. In the Windows volume mixer, route Spotify to **Default** or your usual device. Use the Spotify or Windows volume control. |
| **Spatial** | Uses a verified silent secondary output and plays the processed signal on the main output. The mod adjusts loudness toward the level of an original station while respecting the receiver and panel volume. Spotify needs to supply an audible signal above mute. |

### Optional spatial audio setup

1. Close the game and launcher, then play a track in Spotify Desktop on **This computer**.
2. In setup, choose **Use Spotify**, clear **Use Spotify's normal output**, and select **Set up audio**. Use **Open volume mixer** to route Spotify alone to an alternate output you cannot hear, such as an unmonitored virtual cable. Virtual audio drivers are installed separately.
3. Click **Confirm and test** to play a short sample through your main output. Start the game and try switching between the custom and stock stations on the same receiver.

`SpotifyTargetRms` enables spatial Spotify's automatic levelling. `SpotifyGainDb` provides an optional trim of −12 to +12 dB. Settings live under `[Spatial]` and take effect at the next start. Spotify's own volume setting stays under your control.

When the game closes or you change source, the helper restores any Windows output assignment it changed. If the radio resumed a paused Spotify session, it returns that session to pause. If Spotify was playing and the game paused it, playback can resume. If Spotify is closed first, the helper can wait for it to reopen to finish route recovery.

## Compatibility

| Environment | Verification |
| --- | --- |
| **Jaxe on Windows 11 x64** | In-game tests on Jaxe **2026.12.12.2** covered Spotify playback, portable scenario radios, receiver volume, station switching, and level matching. The mod targets the Xbox Series **1.0.2.1** game image, build `1794606036`. |
| **VODKA 0.7.0** | Native loading and Spotify playback on an indoor portable radio were verified in-game on Windows 11 x64. Setup provides ViceHook when needed. |
| **Nerr** | Install, repair, and uninstall were tested against the runner directory layout. Live gameplay remains unverified. Setup uses the runner's existing ViceHook-compatible ASI bootstrap. |
| **VISE** | Optional. Jaxe handles its copy through **System > Mod menu**. The CLI can download, verify, and extract the [official VISE Windows installer](https://github.com/letilav0/VISE/releases/tag/v1.2.1) with `SpotifyRadio.cmd prepare-vise "."`. Install and Update automatically add the missing VISE bridge. On a clean recognized Windows VISE runner, Setup downloads and verifies the 1.2.1 runtime without optional menus. Existing conflicting or disabled loaders require manual review. Setup matches the installed core against the official Windows bundle, using the embedded 1.2.0 or 1.2.1 bridge offline or fetching the matching verified release. The shared bridge stays installed when removing the radio. |
| **Vice Mods VI** | The supported install paths are the launcher directories above. The [Vice Mods VI 0.3.3 release](https://vicemods6.com/download) has game launching and deployment disabled. |

For **VODKA**, select the directory containing `vodka.exe` and enable **Native mods** on the launcher's **Mods** page. Setup can read the game directory from VODKA's launcher settings and writes the mod only to the launcher's `mods` directory. This lets VODKA share game data with another launcher. The wheel can show the original WKTT artwork when the game archives are stock. [VODKA native mods](https://github.com/skuza-oss/vodka#mods)

For **Nerr**, select the directory containing `runtime\bin\larp.exe` and enable its [ASI bootstrap](https://kerosene.gg/docs/) first. On Jaxe, setup reuses a compatible ViceHook already present or supplies the bundled loader.

## Install from Command Prompt

Extract the **entire** CLI ZIP. Open the extracted directory in Explorer, type `cmd` in the address bar, and press Enter. Copy your launcher directory path from Explorer and substitute it in the first line below. Keep the quotes.

```bat
set "RADIO_LAUNCHER_DIR=PASTE_YOUR_LAUNCHER_DIRECTORY_HERE"
SpotifyRadio.cmd --help
SpotifyRadio.cmd status "%RADIO_LAUNCHER_DIR%"
SpotifyRadio.cmd install "%RADIO_LAUNCHER_DIR%"
```

Use `update` on an existing installation. If setup cannot locate the game resources, pass the directory that directly contains `data.rpf` as the second path, for example `SpotifyRadio.cmd install "%RADIO_LAUNCHER_DIR%" "D:\Your GTA VI Data Directory"`.

`status` prints the exact `mods` path. Keep the whole ZIP together. With the game and launcher closed, use the commands below from the same prompt.

| Action | Command |
| --- | --- |
| Choose a startup source | `SpotifyRadio.cmd source-local "%RADIO_LAUNCHER_DIR%"` (also `source-spotify`, `source-youtube`, and `source-plex`) |
| Use an existing music library | `SpotifyRadio.cmd music-folder "%RADIO_LAUNCHER_DIR%" "D:\Your Music Library"` (use `music-folder-default` to reset) |
| Include album folders | `SpotifyRadio.cmd subfolders-on "%RADIO_LAUNCHER_DIR%"` (use `subfolders-off` for the top level only) |
| Set Spotify output | `SpotifyRadio.cmd output-auto "%RADIO_LAUNCHER_DIR%"` (or `output-direct`) |
| Export a diagnostics report | `SpotifyRadio.cmd diagnose "%RADIO_LAUNCHER_DIR%" > radio-diagnostics.json` |
| Uninstall | `SpotifyRadio.cmd uninstall "%RADIO_LAUNCHER_DIR%"` |

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| The station is missing after a Jaxe update | Use **Update** on the Spotify Radio row for managed installations. For standalone installations, close Jaxe and run **Update / Repair**. Check **System > Mods**, make sure Advanced switches do not contain `JAXE_NO_MODS=1`, and try the **Series X** profile. |
| Spotify opens but stays paused | Sign in, queue a track or playlist, select **This computer**, and tune in again. |
| The wheel shows Spotify Radio but the receiver is silent | Turn on the receiver and raise its volume. For a scenario radio, approach within five metres first. In direct mode, check Spotify's output assignment in the Windows volume mixer. |
| Spotify stays assigned to a virtual cable after exit | If you made a manual assignment, set Spotify's output to **System default** and check the Windows mixer. If the mod still shows recovery pending, allow Spotify Desktop to reopen. |
| A music file is skipped | Try opening the file in Windows. Use an unprotected file. Windows N editions can require the Media Feature Pack for file playback. |
| Another station replacement takes over | Test with one replacement active. Jaxe's **Get Custom Radio** installs a separate VISE add-on. |
| Setup rejects a patched or unknown game resource | Use **Diagnostics** and include the setup error. If moving to a different game directory, uninstall the old managed installation before reinstalling. |

Use **Diagnostics** after reproducing a problem. Include your launcher version, console profile, source, receiver type, and steps. The generated report omits personal paths, track names, and device names.

## Uninstall

Close the game, wait for the helpers, and choose **Uninstall**. Setup keeps your music libraries. Installations that patched game resources restore the verified backups. Runtime-only VODKA installs remove the radio from that launcher. Revert any manual audio output assignment in Windows if needed.

## Build from source

Install Visual Studio 2022 Build Tools with Desktop C++ x64, a Windows SDK with `Windows.winmd`, .NET Framework 4.x, and Node.js x64. Run `build-all.cmd`. The EXE and CLI ZIP are written to `installer\dist`. The build checks the desktop bridge, playback panel, audio DSP and installer languages. [Installer verification](installer/README.md) exercises installation against disposable copies of the game resources.

The release includes `SHA256SUMS-v1.9.7.txt`. Compare it against `Get-FileHash -Algorithm SHA256 -LiteralPath .\SpotifyRadioBridgeSetup-v1.9.7.exe` in PowerShell, or point the command at the CLI ZIP.

## Credits and license

Forked from Alex Guale Muñoz's [LARP-SpotifyRadio](https://github.com/alexguale0508/LARP-SpotifyRadio), adapted for [Jaxe](https://github.com/JaxeMaster/Jaxe) and [ViceHook](https://github.com/0x000NULL/vicehook). [GPL-3.0-or-later](LICENSE).

The local library options and metadata refresh build on ideas in [LARP-SpotifyRadio v2.0.1](https://github.com/alexguale0508/LARP-SpotifyRadio/releases/tag/v2.0.1), including the work credited to Yannam-Builds and SardineCat. [Upstream credits](https://github.com/alexguale0508/LARP-SpotifyRadio/blob/v2.0.1/CREDITS.md)
