# DeskLink

A WinUI 3 tray app and one local Home Assistant integration. No broker, cloud account or manual IP entry.

## Install on Windows

Download **DeskLink-Setup-x64.exe** from [GitHub Releases](https://github.com/Bin2hellnbak/DeskLink/releases/latest). Run it on Windows 11 x64, then open **DeskLink** from Start. The installer is unsigned. Compare its SHA-256 with the release checksum before running it.

The installer includes .NET and the Windows App SDK. It installs for your Windows account in `%LOCALAPPDATA%\Programs\DeskLink`, adds a Start menu shortcut and offers an optional desktop shortcut. Fresh installations start silently at sign-in. Existing pairing and startup preferences are preserved. Exit any older portable copy before installing.

For updates, run the next installer. To uninstall, go to **Settings → Apps → Installed apps → DeskLink → Uninstall**. This removes the installed app, shortcuts and its startup entry. Pairing and preferences remain under `%LOCALAPPDATA%\DeskLink` for reinstall. For complete removal, revoke access in DeskLink first, remove the Home Assistant entry, uninstall the app and delete that settings folder.

## Install with HACS

With [HACS](https://www.hacs.xyz/docs/use/) installed, [open DeskLink in HACS](https://my.home-assistant.io/redirect/hacs_repository/?owner=Bin2hellnbak&repository=DeskLink&category=integration). Confirm the custom repository, select **Download** and restart Home Assistant. This installs the Home Assistant integration only. Keep the Windows app running.

If the link does not open, go to **HACS → ⋮ → Custom repositories**. Add https://github.com/Bin2hellnbak/DeskLink as **Integration**, then search HACS for DeskLink and download it.

## Connect

1. Launch DeskLink on Windows. Left-click the tray icon to open the window. Closing hides it. Right-click for **Open app** or **Exit**. Exit stops DeskLink until you launch it again or sign in with startup enabled. Use **Start at sign-in** to choose Off, Standard or High priority.
2. If you installed with HACS, skip to step 3. For manual installation, remove any old DeskLink configuration entry before upgrading from version 1. Copy the custom_components/desklink folder into your Home Assistant configuration directory (or extract DeskLink-Home-Assistant.zip beside configuration.yaml) so the integration lives at custom_components/desklink/manifest.json. Restart Home Assistant. Zeroconf must be enabled (normally included in default_config).
3. Open **Settings → Devices & services** and choose the discovered DeskLink PC. Click **Copy pairing key** in the Windows app. Match the PC identifier and paste the key into Home Assistant. Treat it as a password. Replace the clipboard contents after pairing. **Revoke access** invalidates the key. Remove the entry and pair again to reconnect.
4. Expand **Commands**, **Sensors**, **RGB**, **Media** or **Display profiles** to choose what to share. Home Assistant adds or removes entities automatically. Removing an entity can clear custom names and IDs. Home Assistant history can retain past data.
5. **Media player** shares playback controls, session names, title, artist, album, artwork, position, duration, volume, shuffle and repeat. **Audio output** independently shares the list of playback devices and lets you change the default.

Use a trusted LAN. Both devices must share an IPv4 subnet with multicast enabled. If discovery fails, check guest isolation, VPNs and host firewalls. The Windows executable needs incoming mDNS (UDP 5353) and HTTPS (TCP 48526) on the trusted network. Scope firewall access to the local subnet and private profile. Never forward these ports to the Internet. DeskLink does not edit firewall policy. Network changes are checked every 30 seconds.

## Display profiles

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

The PC advertises a catalogue ID with normal state updates. When it changes, Home Assistant retrieves the new definitions over the paired connection and caches them for offline startup. Future sensors, command buttons and on/off switches using this format can arrive with a Windows app update alone. Only entities enabled on the PC are shared. Custom commands continue to use their existing local IDs. Specialised changes to media, lighting, selects or the protocol itself can still require a HACS update.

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
- **PC RGB** controls Windows Dynamic Lighting and optional vendor lighting systems together. Enable Windows Dynamic Lighting, Corsair iCUE, Razer Chroma and ASUS Aura in the tray app as needed. Colour, brightness and power go to all available targets. If one fails, the others still receive the command. The colour comes from the first active target in order of iCUE, Chroma, Aura and Windows. **Vendor profile** releases the SDK overrides and leaves Windows unchanged. On upgrade the original Dynamic Lighting entity ID is retained. Update automations targeting the removed iCUE and Chroma entities to use PC RGB.
  - After setting PC RGB, open **RGB → Devices** under each vendor. Select which devices follow the light. **Refresh devices** reconnects a changed setup. Aura discovery can briefly restore Armoury Crate lighting. DeskLink stores the selections on this PC and keeps one Home Assistant light.
  - Leave iCUE running, turn Device Memory Mode off for each device, enable the software SDK and approve DeskLink when prompted. DeskLink saves the latest Corsair colour, brightness and on/off state locally. It restores those settings at sign-in even if iCUE starts later, and when devices reconnect. Choose Vendor profile or disable Corsair in DeskLink to clear the override. If upgrading from a version that never saved your colour, set PC RGB once to save it. The installer includes the x64 redistributable from [Corsair iCUE SDK 4.0.84](https://github.com/CorsairOfficial/cue-sdk/releases/tag/v4.0.84).
  - Enable Chroma Apps and allow DeskLink in Razer software. DeskLink uses the [Razer Chroma REST SDK](https://assets.razerzone.com/dev_portal/REST/html/index.html) on localhost only. Its heartbeat runs while DeskLink controls Chroma. No pairing key or PC metadata is sent to Chroma. DeskLink remembers the last command and reconnects after a lost heartbeat. It does not start or stop Synapse. Set PC RGB once after upgrading to save a Chroma colour.
  - **ASUS Aura** supports one or more SDK devices. Enable the devices in Armoury Crate → Aura Sync and select **Static → Single** for motherboard and GPU fallback. Enable ASUS Aura in DeskLink and set PC RGB. The latest colour is saved locally and reapplied on startup. No iCUE ASUS plugin is needed.
  - **Optional direct ASUS control**. Install `DeskLink-Aura-Setup.exe` from the same release as DeskLink, approve the administrator prompt under your own account and restart DeskLink. The ASUS row shows **Direct · Motherboard + GPU** when connected. The separate Windows service runs as LocalSystem and loads the machine-installed 32-bit ASUS Aura SDK on demand. The local named pipe is restricted to the installing account and SYSTEM. After a fixed handshake, the service reports a bounded inventory and accepts 14-byte frames with RGB, wave phase, brightness and a device selection bitmap. The tray app and HTTPS listener still run as your regular user. The service starts with Windows but only connects to Aura when requested. Remove **DeskLink Aura** separately from Installed apps to return to static effects.
  - Direct mode in 2.20 supports up to 64 Aura devices with 1–2,048 LEDs each. Update both Windows installers for device selection. It waits for iCUE when Corsair sync is active, caches the LEDs and sends colours using the [ASUS Aura SDK](https://www.asus.com/microsite/aurareadydevportal/tutorial_python.html). SDK discovery can take several seconds and briefly contend with RAM monitoring. A single motherboard, a single GPU, strips, peripherals and other controllable Aura SDK devices can participate. Memory and motherboard strips start deselected. An active device gets one black frame when deselected. Selecting none releases Aura control. The SDK may take control of other Aura effects while connected. **Vendor profile** releases the connection. If direct mode is unavailable, DeskLink uses the existing local LightingService static effect interface (tested with 3.11.08). This slower fallback depends on the undocumented LastScript.xml format and restores the previous effect on release if it hasn't changed.
- **Windows Dynamic Lighting** in DeskLink controls whether PC RGB can read and change Windows lighting settings. Turn this switch off to leave those settings alone. The choice persists after restarting. Click the label to open Windows Settings. With the switch enabled, PC RGB power toggles the Windows feature. Off may return LEDs to firmware control. Brightness maps to 0–100. RGB selects solid colour and disables accent sync. Commands update corresponding settings across saved device profiles. The adapter uses undocumented HKCU Software/Microsoft/Lighting values and broadcasts WM_SETTINGCHANGE. Reported values describe Windows settings. Physical output depends on drivers and app overrides. Restore accent sync or effects in Windows Settings.
- Media player follows the active Windows system media session. Use **Audio output** to select an active Windows playback device, even while idle. DeskLink listens for Windows changes and refreshes periodically as a fallback. This changes the console and multimedia defaults, leaving the separate communications role alone. Apps pinned to a specific device may keep using it. Windows switching uses the undocumented IPolicyConfig interface. The volume slider, 5% steps and mute affect the default Windows multimedia output, including other apps, even when idle. Play, pause, stop, previous, next, seek, shuffle and repeat depend on the application. Track artwork is fetched on demand over authenticated HTTPS (JPEG or PNG up to 2 MiB). There is no streaming or application launching.

### Lighting fades

DeskLink blends PC RGB changes over 750 ms on iCUE, Razer and direct Aura. Colour, power, brightness and rainbow effects transition locally. If you change the target during a fade, the next fade starts from the current frame. Saved colours and effects fade up from black when the driver connects. The desktop app stores only the final target. Selecting Vendor profile fades out the DeskLink layer before the vendor takes over.

Update both Windows installers for full ASUS wave blending. The static ASUS fallback and Windows Dynamic Lighting settings apply the final setting directly. Vendor apps and firmware control their own startup colours.

### Rainbow effects

Select **Rainbow cycle** for one shared colour that shifts through the spectrum every 18 seconds. **Rainbow wave** moves a gradient across each device in six seconds. Brightness and power preserve the effect. Pick a colour or **Solid** to stop it. Effects run locally on the PC and resume after reconnects. Update the Windows app and HACS integration together.

iCUE uses the reported LED positions, Chroma uses its device grids and direct Aura follows the SDK LED order. Single-zone devices cannot show a spatial gradient. For ASUS wave support upgrade the optional DeskLink Aura service too. The older direct service shows a uniform cycle. Static Aura fallback holds one colour. Windows Dynamic Lighting settings are not animated.

When Windows locks or suspends, DeskLink fades its active iCUE, Chroma and Aura lights to black without changing saved settings. Windows reports a manual lock after it occurs, so a vendor may switch to its onboard profile before the fade finishes. Configure onboard lock lighting as black where available. While locked, DeskLink keeps its active lights dark and saves changes from Home Assistant for unlock. On wake it reopens the case, refreshes iCUE devices and starts a fresh Aura session before fading back to the latest requested state once Windows is unlocked. A light that was off stays off. Firmware lighting during sleep, Windows Dynamic Lighting preferences and vendor-managed profiles remain under their own control.

For the **Lian Li O11 Dynamic Razer Edition** (1532:0F13), DeskLink keeps one direct connection to all 64 LEDs for Solid, Rainbow cycle, Rainbow wave and Off. Switching effects does not restart Chroma. DeskLink holds one local Chroma session to keep Synapse from periodically overriding the case. Heartbeats carry no colours. The USB writer sleeps between solid colour changes and checks for lost control every five seconds. Selecting Vendor profile releases the case. The wave travels down the 24 front LEDs and continues from front to back along both 20-LED underside strips. DeskLink scales each pixel to your chosen brightness. This sends temporary colour frames only and does not save a Synapse profile. The tray shows **O11D** during direct control. Other Razer devices can use Chroma concurrently. The layout follows the [O11D physical LED map](https://gitlab.com/signalrgb/signal-plugins/-/blob/master/Plugins/Razer/Razer_LianLi_Case.js).

### Startup and offline colours

Update both the Windows app and the HACS integration, restart Home Assistant and connect once with PC RGB enabled. While the PC is unreachable, PC RGB shows off until you set a new preference. Changes to colour, brightness and power are saved in Home Assistant across restarts. The latest request is sent to enabled lighting targets on reconnect. This does not wake the PC. A pairing or certificate error still requires attention.

**Device compatibility**

- Corsair uses SDK device IDs, names and physical LED coordinates. A controller can expose several fans as one device. Switching it off removes DeskLink's colour layer. With Aura enabled, motherboard and GPU entries in iCUE are reserved for Aura. With iCUE enabled, Aura memory and Corsair-labelled devices are skipped. Razer-labelled devices are reserved for Chroma when enabled. Vendor aliases can still overlap. Disable duplicates manually and leave Windows Dynamic Lighting off when it competes for control.
- Chroma uses the local SDK catalogue and [model-specific effects](https://assets.razerzone.com/dev_portal/REST/html/md__r_e_s_t_external_09_device_specific.html) when a model ID and dimensions are available. Otherwise devices on a shared channel have one switch. If model detection fails, generic channels can appear even without attached hardware. Identical models can share a switch. The O11D reserves generic Chroma Link traffic to protect its custom wave. Other Chroma Link hardware needs a separate model endpoint to work alongside it.
- Direct Aura uses [SDK LED order and matrix dimensions](https://www.asus.com/microsite/aurareadydevportal/interface_aura_service_lib_1_1_i_aura_sync_device.html). Identical names and types are numbered in discovery order. Recheck switches after reordering identical devices. The slower fallback only covers motherboard and GPU, and won't override custom selections.

At startup DeskLink waits up to 20 seconds for Home Assistant before restoring local vendor colours. For a dark startup, set Armoury Crate’s Aura Sync static colour to black. ASUS uses its own saved effect before DeskLink takes control and when you release control. Earlier firmware lighting is independent of Windows.

## Security and maintenance

Discovery advertises a certificate-derived identifier, protocol version and network endpoint. Treat discovery as untrusted. The pairing key includes the SHA-256 certificate pin and a random 192-bit bearer secret. Home Assistant verifies the certificate before transmitting the secret. Windows protects stored credentials with current-user DPAPI under %LOCALAPPDATA%/DeskLink. Protect Home Assistant configuration and backups. Any holder of the key on the LAN can read and control enabled features, including PC shutdown when Media player is enabled. Use Revoke access if compromised.

Only local IPv4 and loopback requests are accepted. The API permits GET /v1/state, GET /v1/entities, GET /v1/changes, GET /v1/media/clock, GET /v1/media/artwork?id=… and POST to /v1/actions/{key}, /v1/switches/{key}, /v1/commands/{shutdown,restart,sleep,lock}, /v1/commands/custom/{id}, /v1/audio/output, /v1/display/profile, /v1/light, /v1/icue, /v1/chroma, /v1/aura or /v1/media/{audio,announce,prepare,transport,mode,session,play,pause,play_pause,previous,next,stop,source,volume,mute,up,down,seek,shuffle,repeat,shutdown}. HTTPS requires TLS 1.2 or 1.3. Keep the bundled runtime current by rebuilding with a patched .NET 10 SDK. Quit the app before rebuilding.

    # From source, with .NET 10 SDK and Inno Setup 6.7.3 on PATH
    .\installer\build.ps1
    # For a portable build with the Windows App Runtime 2 installed
    .\installer\icue.ps1
    dotnet publish -c Release -r win-x64 --self-contained true -o bin/Desktop
    dotnet run --project tests
    python tests/check_player.py
    python tests/check_queue.py
    python tests/check_audio.py  # requires aiohttp

Tests use port 48527. They use temporary credentials and isolated lighting settings. The Python checks use stand-ins for Home Assistant.
