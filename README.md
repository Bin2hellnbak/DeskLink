# DeskLink

A WinUI 3 tray app and one local Home Assistant integration. No broker, cloud account or manual IP entry.

## Install on Windows

**[Download DeskLink for Windows 11 x64](https://github.com/Bin2hellnbak/DeskLink/releases/latest/download/DeskLink-Setup-x64.exe)**

1. Run **DeskLink-Setup-x64.exe** while online and leave **Open DeskLink** selected. Setup downloads the required components automatically. The installer is unsigned, so Windows may show a warning. Check the [release checksum](https://github.com/Bin2hellnbak/DeskLink/releases/latest/download/DeskLink-Setup-x64.exe.sha256) before running it.
2. In DeskLink, click **Open HACS**, download the integration and restart Home Assistant. If you already installed the integration, skip this step. [Manual installation](#connect) is also available.
3. Click **Copy pairing key**, then **Devices & services**. Choose the discovered PC with the matching ID and paste the key. DeskLink shows **Connected to Home Assistant** after a successful authenticated state read. If Windows asks for network access, allow only your trusted private network.

Closing the window keeps DeskLink in the tray. Open it again from Start or the tray icon. You can reopen **Setup guide** at any time.

Setup includes .NET and the Windows App SDK. Optional CPU temperature monitoring and RGB control have separate requirements. DeskLink installs for your Windows account in `%LOCALAPPDATA%\Programs\DeskLink`, adds a Start menu shortcut and offers an optional desktop shortcut. Fresh installations start silently at sign-in. Existing pairing and startup preferences are preserved. Exit any older portable copy before installing.

DeskLink checks GitHub for stable Windows releases 30 seconds after starting and every 24 hours. Open DeskLink to see the result, disable automatic checks or check manually. Choose **Install update** and confirm to download and restart in the tray. No installation runs without confirmation. The installer checks every dependency against its expected SHA-256 and downloads only missing or changed component packs. The app and setup engine ship together in each release. Home Assistant and SimpleSyncRGB update separately.

DeskLink verifies the installer against the size and SHA-256 published in the release’s `DeskLink-update.json` over HTTPS. This trusts the repository and GitHub account. It does not provide an independent publisher signature. Update checks send the app version to GitHub. Pairing secrets and PC readings stay out of these requests.

To upgrade an older copy without the updater, run the latest installer once. To uninstall, go to **Settings → Apps → Installed apps → DeskLink → Uninstall**. This removes the installed app, shortcuts and its startup entry. Pairing and preferences remain under `%LOCALAPPDATA%\DeskLink` for reinstall. For complete removal, revoke access in DeskLink first, remove the Home Assistant entry, uninstall the app and delete that settings folder.

## Install with HACS

With [HACS](https://www.hacs.xyz/docs/use/) installed, [open DeskLink in HACS](https://my.home-assistant.io/redirect/hacs_repository/?owner=Bin2hellnbak&repository=DeskLink&category=integration). Confirm the custom repository, select **Download** and restart Home Assistant. This installs the Home Assistant integration only. Keep the Windows app running.

If the link does not open, go to **HACS → ⋮ → Custom repositories**. Add https://github.com/Bin2hellnbak/DeskLink as **Integration**, then search HACS for DeskLink and download it.

## Connect

1. Launch DeskLink on Windows. Left-click the tray icon to open the window. Closing hides it. Right-click for **Open app**, **Display profiles** (when available) and **Exit**. Exit stops DeskLink until you launch it again or sign in with startup enabled. Use **Start at sign-in** to choose Off, Standard or High priority.
2. If you installed with HACS, skip to step 3. For manual installation, remove any old DeskLink configuration entry before upgrading from version 1. Copy the custom_components/desklink folder into your Home Assistant configuration directory (or extract DeskLink-Home-Assistant.zip beside configuration.yaml) so the integration lives at custom_components/desklink/manifest.json. Restart Home Assistant. Zeroconf must be enabled (normally included in default_config).
3. Open **Settings → Devices & services** and choose the discovered DeskLink PC. Click **Copy pairing key** in the Windows app. Match the PC identifier and paste the key into Home Assistant. Treat it as a password. Replace the clipboard contents after pairing. **Revoke access** invalidates the key. Remove the entry and pair again to reconnect.
4. Expand **Commands**, **Sensors**, **RGB**, **Media** or **Display profiles** to choose what to share. Home Assistant adds or removes entities automatically. Removing an entity can clear custom names and IDs. Home Assistant history can retain past data.
5. **Media player** shares playback controls, session names, title, artist, album, artwork, position, duration, volume, shuffle and repeat. **Audio output** independently shares the list of playback devices and lets you change the default.

Use a trusted LAN. Both devices must share an IPv4 subnet with multicast enabled. If discovery fails, check guest isolation, VPNs and host firewalls. The Windows executable needs incoming mDNS (UDP 5353) and HTTPS (TCP 48526) on the trusted network. Scope firewall access to the local subnet and private profile. Never forward these ports to the Internet. DeskLink does not edit firewall policy. Network changes are checked every 30 seconds.

## Display profiles

With **Display profile** on, right-click the DeskLink tray icon, hover over **Display profiles** and click a saved layout. A checkmark shows the current layout. If no profile matches, none is checked. Turning the option off hides profiles in the tray and Home Assistant. You can still apply them in DeskLink or use local shortcuts.

Open DeskLink from the tray, expand **Display profiles** and use **Display settings** to arrange the screens in Windows. Select **Save current layout**, enter a name and repeat for other layouts. Select a saved profile to review each display. **Update** replaces it with your current Windows settings and keeps the name and shortcuts. You can also **Apply**, **Rename** or **Delete** a profile. Deleting a profile leaves the current display settings alone.

A profile stores the active monitors, primary position, arrangement, resolution, orientation, signal scaling, refresh rate, Windows display scale and supported HDR state in `%LOCALAPPDATA%\DeskLink\display-profiles.json`. Scale uses the standard per-display percentages in Windows Settings through undocumented DisplayConfig DPI requests. Custom system-wide scaling, accessibility text size, monitor power and input selection are excluded. HDR is saved when Windows 11 24H2 or later reports HDR support. Mirrored screens that share a Windows display source share its scale. Older profiles keep their original settings and leave unsaved fields unmanaged. Use **Update** to capture scale and HDR for them. Profiles survive sign-out and restart. Windows chooses the startup layout. DeskLink reads it on startup without forcing a switch.

Home Assistant adds **Display profile** to the PC. Use `select.select_option` with the saved name. Windows changes and switches from other clients update the selection. An unsaved layout has no selected option. The select is unavailable until there is a saved profile and a readable local display configuration. Only profile names and selection status go to Home Assistant.

### Logitech G HUB and shortcuts

Select the profile and click **Copy command**. For a launcher with separate fields, set the program to the installed DeskLink executable and use the arguments shown below. Keep the tray app running under the same Windows account.

```text
Program    %LOCALAPPDATA%\Programs\DeskLink\DeskLink.exe
Arguments  --display-profile "Work desk"
```

Use the absolute path from **Copy command** if your launcher does not expand environment variables. You can also create a Windows shortcut using the complete copied command as its target. Update shortcuts and automations after renaming a profile. The command forwards the name to the tray app through a per-user local pipe and exits silently. Exit codes are 0 for success, 1 for unavailable or rejected profiles, 2 for invalid arguments and 3 for a connection failure.

### Display recovery

Only locally saved profiles can be selected. DeskLink requires a connected target, validates both configurations with Windows and starts a temporary recovery process before applying a change. It checks the result against the saved layout and attempts to roll back on failure. If the tray app hangs or exits during a switch, the helper attempts recovery after 15 seconds. If the previous layout cannot be restored, DeskLink asks Windows for a usable fallback. DeskLink applies the layout first, then HDR and scale using the new display paths. It checks repeated Windows readings for agreement before confirming a change. Layout switches are temporary, but Windows can remember scale and HDR changes.

Windows can report an active output even if a monitor is powered off, has the wrong input selected or cannot show an image. Keep the intended display connected and powered on. If you change GPU ports or reinstall a driver, you may need to save a new layout.

## Play audio and pick a session

The main player uses the Windows device name. Existing entity IDs and custom names are preserved. To restore the default name after a manual rename, clear the custom name in Home Assistant.

- **Source** on the media player shows the current Windows media session. Pick an app to control it, or choose **Automatic** to follow Windows. If a pinned app closes, DeskLink resumes Automatic. Apps must expose a Windows media session to appear here. DeskLink uses registered Windows names, with a readable app or executable name as a fallback. Unidentified sessions appear as **Media player**. Duplicate names get a number such as **Firefox (2)**.
- **Audio output** is a separate select entity for speakers, headphones and other active playback devices. Both lists follow Windows changes. Existing output automations should use `select.select_option` on Audio output. For session changes use `media_player.select_source` on the media player.
- **Play media** opens the Home Assistant audio library. Use a local MP3 or WAV, or another supported file up to 32 MiB. During playback the session selector switches to DeskLink. You can pause, resume, stop or seek. After the track ends, Automatic resumes.
- **TTS** uses Home Assistant's Speak action. Choose your configured TTS provider and select the PC as the media player. Speech and audio sent with announce enabled use a separate player over the current output. A new announcement replaces any previous announcement.
- **Direct audio URLs** must match a trusted prefix in Home Assistant's `allowlist_external_urls`. Use a direct file address without redirects. Home Assistant fetches the file, then sends the bytes over the paired connection. DeskLink never opens the URL. Live radio, streaming playlists and DRM are unsupported.

Windows media and volume changes notify Home Assistant over a waiting HTTPS request. A heartbeat refreshes other readings about every 14 seconds while idle. Offline or older app versions use five-second polling. Updating both components is required for the new functions.

## Queue, groups and sound modes

Update both the Windows app and the HACS integration to 2.7 or newer.

- **Queue** uses the Home Assistant Play media action. Choose Replace to start over, Add to append, Next to insert after this track, or Play to start now and keep upcoming tracks. The first item starts immediately. Clear playlist removes the upcoming tracks and history while the current audio finishes. Stop ends the queue. Home Assistant keeps the queue in memory with up to 100 pending items and 100 previous items. It fetches the next file only when needed.
- **Play/Pause** on the phone widget sends one Windows keyboard media key in Automatic mode, even when Windows reports no session. A compatible app must be listening. Pinned apps and DeskLink queues keep their own playback controls.
- **Next and Previous** move through that queue. Previous restarts the first item and Next ends playback at the end of the queue. For other players, DeskLink uses Windows session controls. In Automatic mode it can also send the corresponding Windows media key if native skipping is unavailable. A pinned background session never falls back to a global key. App support varies.
- **Sound mode** affects only DeskLink audio. Standard plays at normal gain. Night lowers music and announcement volume. Speech focus lowers music while an announcement plays. These settings do not affect Windows master volume or third-party apps.
- **Join** two or more online DeskLink media players with the Home Assistant Join action, then use Play media. DeskLink buffers the file on each PC and coordinates playback with a shared start time. Joining during playback reloads the current file at the current position. Use Unjoin to disconnect a PC. Volume, output, sound mode and power remain per PC. Network latency, buffering and different sound hardware can produce audible differences. Groups and queues reset when Home Assistant restarts. Other apps' audio is never captured or rebroadcast.
- **Search media** looks up Home Assistant audio files by name where the installed Home Assistant version and media provider support native search. It defaults to the local media library. The results exclude video and image files.

## PC power controls

Under **Commands**, each of **Shutdown**, **Restart** and **Sleep** enables its own Home Assistant button even with Media player off. Shutdown also controls whether the player can shut down the PC. Turning it off preserves the player's turn-on automation. On upgrade, Shutdown and Audio output inherit the previous Media player setting. Restart, Sleep and Lock start off. **Lock** starts a short fade before locking the Windows session without closing apps or using the countdown. DeskLink waits at most 620 ms for the lights. A pending power countdown blocks Lock.

Set **Command delay (seconds)** to 1–300. **Test notification** previews the notification safely. Dismissing a real notification leaves the timer running. Use Cancel to stop it. Requests cannot extend an active timer. Exiting DeskLink, revoking pairing or disabling the requested command cancels it. Disabling Media player cancels shutdown requested through the player only. Windows can block shutdown or restart for unsaved work. Sleep depends on hardware support.

If Windows blocks notifications or DeskLink cannot post the warning, the request fails. Do Not Disturb can hide banners even when Windows accepts a notification. Check Notification Center or open DeskLink to cancel. DeskLink runs the timer itself and asks Windows to shut down without forcing apps to close.

Use the existing DeskLink media player. Turning it **off** requests a normal Windows shutdown through the paired API. DeskLink posts a Windows notification with **Cancel shutdown** and **Shut down now**. If neither is selected, DeskLink requests shutdown after 10 seconds. Dismissing the notification leaves the timer running. Windows can prompt for unsaved work. **Stop** still stops playback only. Anyone with the pairing key and local access can request shutdown when Shutdown is enabled. Protect the key and review any existing automation that turns off groups of players.

Turning it **on** while off sends a request inside Home Assistant. To handle it, open **Settings → Automations & scenes → Create automation**. Choose **Add trigger → Device**, select the DeskLink PC and choose **Device is requested to turn on**. Add your own action, such as Wake on LAN → Send magic packet, and save. Select the PC's network adapter MAC address in your action. DeskLink sends no wake packets.

Alternatively, use an event trigger with event type `desklink_turn_on_requested`. Filter on `entity_id` (your media player) or `device_id` (your DeskLink device). Choose one trigger method to avoid duplicate requests.

When the paired PC stops responding, the player shows **Off** and still accepts a turn-on request, even after Home Assistant restarts. It returns to idle or playback when DeskLink responds again. Sleep, signing out, closing DeskLink or a network outage can also look like Off. DeskLink runs at Windows sign-in, so the PC may be awake before the player comes back online. Authentication and certificate failures are treated as errors. Turning off the Windows Media player sharing toggle disables the entity and power controls.

## Custom commands

1. Open DeskLink → **Custom commands → Add command**.
2. Name the button, enter a trusted Windows Command Prompt line such as `notepad.exe` and switch on **Show in Home Assistant**. Commands start disabled.
3. Save and press the new button on your PC's Home Assistant device. You can also use it in an automation with `button.press`.

Only the PC can define or edit commands. DeskLink encrypts the list for the current Windows user. The paired client receives enabled names and opaque IDs. It cannot supply arguments or read command lines and output. A rename keeps the button ID. Disabling or deleting a command immediately blocks further presses. It does not stop an already launched program.

Commands run immediately, including while the session is locked, under your Windows account from your user folder. Use full paths in quotes for programs outside PATH. DeskLink refuses to start commands when the tray is elevated. A successful press means Command Prompt started. The program may still fail or require interaction. Repeated presses of the same button within one second are rejected and offline presses are never queued. Anyone with the pairing key can trigger enabled commands. Keep passwords out of command lines and enable only actions you trust.

## Optional high priority startup

Standard uses the Windows startup list. High priority uses a task at your own interactive logon with no added delay. Both launch silently. Windows may request administrator approval to create or remove the task. The tray app runs with normal privileges and CPU priority. No password is stored. Startup timing depends on Windows and the PC. This does not start the app before sign-in. Choose Standard or Off to remove the task before moving the executable.

## Updating the app and integration

For automatic entity discovery, install 2.22 or later on Windows and update DeskLink once in HACS. Restart Home Assistant after updating the integration. Either side can be updated first. Keep the existing config entry and pairing.

The PC advertises a catalogue ID with normal state updates. When it changes, Home Assistant retrieves the new definitions over the paired connection and caches them for offline startup. With integration 2.24.1 or later, future sensors, command buttons, numeric sliders and on/off switches using this format can arrive with a Windows app update alone. Only entities enabled on the PC are shared. Custom commands continue to use their existing local IDs. Specialised changes to media, lighting, selects or the protocol itself can still require a HACS update.

For contributors, add a sensor to `PcSensors.List` with its local reader. Register simple controls in `EntityCatalog` with a stable key, a local permission check and a handler. Adding a boolean reader declares a switch. The integration only uses fixed authenticated routes and strictly typed payloads. Descriptors cannot supply executable text or URLs. Keep the key, unit and domain stable to preserve automations and statistics.

## Entities

- CPU usage, physical memory usage and uptime. **Sensors** also offers 20 independent switches, off by default. Readings share the existing state request.
  - Hardware includes CPU temperature (hottest core, with package or die fallback), GPU temperature and GPU usage (first NVIDIA GPU via the installed NVML driver). Each sensor is optional. Missing providers report unknown. DeskLink does not install drivers or need administrator rights. Home Assistant integration 2.22.0 discovers all three without an update.
  - For CPU temperature only, install the official [PawnIO driver](https://pawnio.eu/) in default restricted mode, then run `%LocalAppData%\Programs\DeskLink\DeskLink-CPU-Setup.exe` as the Windows user who runs DeskLink. Both require administrator approval. DeskLink CPU runs independently at boot, samples every two seconds and shares a single read-only value with the installing account. Stale readings expire after eight seconds. Turning off the sensor stops sharing with Home Assistant. To stop collection, uninstall DeskLink CPU in Windows Settings. PawnIO is separate and may be shared by other apps. No Core Temp or tray monitor is needed.
  - The CPU helper uses unmodified [LibreHardwareMonitorLib 0.9.6](https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.6) under [MPL 2.0](https://www.mozilla.org/MPL/2.0/). [Corresponding source](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701) is available from the project.
  - Personalisation includes Windows accent colour (`#RRGGBB`), Windows theme and app theme. The accent is independent of PC RGB.
  - Session reports lock state and idle seconds. Storage and memory report used and available RAM, Windows drive usage and free space.
  - Network rates average Ethernet and Wi-Fi traffic in Mbit/s between polls. The first reading needs two samples. Virtual adapters can also count traffic.
  - Displays report the number of active desktop monitors, primary resolution and nominal refresh rate. Power sensors report the power source, battery status and battery percentage where available.
- **PC RGB** is provided by [SimpleSyncRGB](https://github.com/Bin2hellnbak/SimpleSyncRGB/releases/latest). Install it and start it alongside DeskLink, then enable **RGB → Control SimpleSyncRGB**. Use the new app to choose devices, colours, brightness and effects. The existing Home Assistant PC RGB light, pairing and saved settings carry over from DeskLink 2.22.3. Existing DeskLink Aura services remain compatible. iCUE may ask for permission for SimpleSyncRGB.
- Media player follows the active Windows system media session. Use **Audio output** to select an active Windows playback device, even while idle. DeskLink listens for Windows changes and refreshes periodically as a fallback. This changes the console and multimedia defaults, leaving the separate communications role alone. Apps pinned to a specific device may keep using it. Windows switching uses the undocumented IPolicyConfig interface. The volume slider, 5% steps and mute affect the default Windows multimedia output, including other apps, even when idle. Play, pause, stop, previous, next, seek, shuffle and repeat depend on the application. Track artwork is fetched on demand over authenticated HTTPS (JPEG or PNG up to 2 MiB). There is no streaming or application launching.

- Choose **Follow Windows accent colour** or **Follow monitor colour** from the existing **PC RGB** effect list with SimpleSyncRGB 1.5 and DeskLink 2.27 or later. Update DeskLink in HACS and restart Home Assistant. Keep your existing pairing and light. The previous accent switch is retired. Automations that used the switch can call `light.turn_on` with `effect: Follow Windows accent colour`, or select **Solid** to stop following. Disable **RGB → Follow effects** in DeskLink to keep both choices local.
- Monitor sync uses vendor drivers and a separate fast fade. SimpleSyncRGB processes the primary display locally. Home Assistant receives the mode, brightness and saved base colour. Screen images and sampled colours stay on the PC.
- **RGB effect fade time** is a Home Assistant number entity for SimpleSyncRGB 1.1 or newer. Update DeskLink and the HACS integration to 2.24, then restart Home Assistant. Change the duration in either app from 0 to 5 seconds in 0.05 s steps. Zero means instant. Disable **RGB → RGB effect fade time** in DeskLink to keep this setting local. SimpleSyncRGB saves the value, including when DeskLink is closed. Lock and suspend fade-outs are capped at 0.4 s.

### RGB dashboard card

Home Assistant uses fixed sections on the device page. To group the light and fade slider on a dashboard, add an **Entities** card titled **RGB**, turn off the header toggle and choose both entities from your PC. For the YAML editor, replace the example IDs below with your actual entity IDs. Existing installations can retain older IDs after a rename.

```yaml
type: entities
title: RGB
show_header_toggle: false
entities:
  - entity: light.my_pc_pc_rgb
    name: PC RGB
  - entity: number.my_pc_rgb_effect_fade_time
    name: RGB effect fade time
```

### Upgrading RGB

Install both apps before restarting Windows. Exit older DeskLink versions before starting SimpleSyncRGB to avoid competing drivers. The first SimpleSyncRGB launch copies only RGB preferences and device choices. Each app has its own sign-in setting and tray icon. DeskLink can exit without interrupting the lights. Turning sharing off removes the light from Home Assistant. For offline colour replay, leave both apps enabled at sign-in.

DeskLink passes the existing lighting requests over a Windows named pipe restricted to the same user and session. The connection carries lighting state and a short pre-lock fade request. It cannot start commands or configure devices. SimpleSyncRGB owns the lighting drivers and never receives Home Assistant credentials.

## Security and maintenance

Discovery advertises a certificate-derived identifier, protocol version and network endpoint. Treat discovery as untrusted. The pairing key includes the SHA-256 certificate pin and a random 192-bit bearer secret. Home Assistant verifies the certificate before transmitting the secret. Windows protects stored credentials with current-user DPAPI under %LOCALAPPDATA%/DeskLink. Protect Home Assistant configuration and backups. Any holder of the key on the LAN can read and control enabled features, including PC shutdown when Media player is enabled. Use Revoke access if compromised.

Only local IPv4 and loopback requests are accepted. The API permits GET /v1/state, GET /v1/entities, GET /v1/changes, GET /v1/media/clock, GET /v1/media/artwork?id=… and POST to /v1/actions/{key}, /v1/switches/{key}, /v1/commands/{shutdown,restart,sleep,lock}, /v1/commands/custom/{id}, /v1/audio/output, /v1/display/profile, /v1/light, /v1/icue, /v1/chroma, /v1/aura or /v1/media/{audio,announce,prepare,transport,mode,session,play,pause,play_pause,previous,next,stop,source,volume,mute,up,down,seek,shuffle,repeat,shutdown}. HTTPS requires TLS 1.2 or 1.3. Keep the bundled runtime current by rebuilding with a patched .NET 10 SDK. Quit the app before rebuilding.

    # From source, with .NET 10 SDK and Inno Setup 6.7.3 on PATH
    .\installer\build.ps1
    # For a portable build with the Windows App Runtime 2 installed
    dotnet publish -c Release -r win-x64 --self-contained true -o bin/Desktop
    dotnet run --project tests
    python tests/check_player.py
    python tests/check_queue.py
    python tests/check_audio.py  # requires aiohttp

The release workflow builds the small online installer with PowerShell 7 and reuses archives listed in the previous release’s `DeskLink-packs.json`. Keep referenced release assets available for fresh installs and repairs. Only changed packs are uploaded. A normal local build without `-Online` still creates a standalone offline installer.

Tests use port 48527. They use temporary credentials and simulated lighting settings. The Python checks use stand-ins for Home Assistant.

### Publishing Windows updates

Set the same new three-part version in `DeskLink.csproj` and `installer/release.txt`. Push the tested change to `main` with both files in the same commit. GitHub Actions builds the installer, verifies the component references and publishes the release automatically. A source-only push without a release file change leaves installed clients on their current version.

Check that the latest `DeskLink-update.json` lists the new version and the installer’s SHA-256. The installed app reads that file when you click **Check for updates**. Keep previous releases containing referenced packs. An app-only release still includes the installer, small metadata files and the Home Assistant archive.

For a local fresh install, reuse and repair test, run `./installer/build.ps1 -Online -TestPacks -Output bin/PackCheck` from PowerShell 7 with Inno Setup on PATH. Choose an empty output directory. The test installs into an isolated staging folder and removes it afterwards. The installer and release artifacts remain in the output directory.
