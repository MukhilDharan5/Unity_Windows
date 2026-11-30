# Unity for Windows

Version **1.6.0** brings the **WPF desktop** default build to full feature parity with [Unity Linux](https://github.com/MukhilDharan5/Unity_Linux) across all core v1 protocol features while preserving OS security boundaries:
- Durable connection recovery (`_connection` metadata revisions, `ack`/`network_changed`, TLS fingerprint history, 5-second NIC/BT link health monitor, CGNAT `100.64.0.0/10` + active subnet discovery)
- Unlimited file transfers (LAN 48 KiB / BT 8 KiB chunks), Gallery offset pagination + `Load more`, metadata inspection, temporary video player (`gallery-temporary`), and temporary file copy
- Phone Apps (`Apps` tab), scrcpy Android Desktop & Samsung DeX virtual displays, resizable `--flex-display`, `--turn-screen-off`, multi-window tracking, PNG icon cache, and Windows Start Menu shortcuts (`unityctl phone-app`)
- Connected Devices (`Devices` tab / `peripherals` rev 2) across Windows Bluetooth/USB/wired audio and phone Bluetooth headset/profile controls
- Bidirectional App Continuity across Windows lock (`ContinuityService` + `AppResolver` + Firefox active tab URL), interactive WinRT Toast notifications (`ToastAlerts`), OTP regex auto-copy without clipboard echo, remote removal sync, and immutable receipts
- Phone Virtual Camera & Virtual Microphone (`PhoneInputService` + per-user HKCU DirectShow COM filter `UnityVirtualDevices.dll` + optional VB-Cable/WASAPI sink routing)
- Unity Health & WellBeing (`WellBeingPage` + `WellBeingTracker` deduplicating overlapping PC + phone screen-time intervals)
- Custom shell scripts (`shell`), selectable LAN/Bluetooth audio routing in both directions, Bluetooth hotspot loss prompt (`HotspotMonitor`), ECDSA P-256 phone biometric verification (`PhoneAuthService`), opt-in `AppBus`, and expanded `unityctl` commands

The **WPF desktop** is the default build. Unity, Unity Messages, and Unity
Phone use modern native controls, adaptive Linux-inspired layouts, opaque
light/dark surfaces, and one shared device engine. No browser or WebView is used.
Build with `scripts/build.ps1 -Publish -SelfContained` (or `scripts/build-wpf.ps1 -Publish -SelfContained`),
then launch `dist/UnityWpf/Unity.exe`, `UnityPhone.exe`, or `UnityMessages.exe`.
See [the WPF desktop guide](docs/wpf-desktop.md) and
[the redesign plan](docs/wpf-redesign-plan.md).
Version 1.5.2 uses the Windows native title bar for every app, with system-owned
caption buttons, resizing, and dragging. The connection lifecycle fixes from
1.5.1 remain in place. See [validation](docs/wpf-validation.md).
The earlier WinUI build remains available with `-LegacyWinUI`; the Rust build
remains available through `build-native.ps1`. The sections below describe those
earlier frontends and the shared device features.

The **1.4.1 Rust + Win32 desktop** is available in `native/` with a
portable build at `dist/UnityNative/Unity.exe`. The current UI follows the Unity
Linux layouts and Android call screens: a quiet Overview, vertical navigation,
adaptive Phone/Messages panes, and extra controls revealed only when needed.
See [UI previews and validation](docs/ui-refresh.md).
Build with `scripts/build-native.ps1 -Publish -SelfContained`, or preview with
`scripts/run.ps1 -Native -Demo`. The existing C# device engine runs headlessly;
this is not yet a complete Rust rewrite. See [native migration and remaining
parity work](docs/native-win32.md). Version 1.4.1 fixes desktop media snapshots
that made Android close the connection, handshake publication,
preserves live views during secondary-link reconnects, and removes repeated phone
picker rebuilding and unrelated window repaints. It adds rounded navigation and
buttons, roomier tables, and bounded native connection diagnostics. See
[connection stability and validation](docs/connection-stability.md).

Part of [Unity](https://github.com/MukhilDharan5/Unity). This is an independent repository. See [repository scope and dependencies](docs/repository.md) and the [Core / Basic / Advanced definitions](https://github.com/MukhilDharan5/Unity/blob/main/README.md#unity-core-basic-and-advanced). The current sources are combined builds; separate tier builds are not implemented.


Version **1.3.0** runs on **Windows 10 and Windows 11 x64** with pinned TLS 1.3.
It adds high-quality media covers in both directions, phone sessions in Windows
Now Playing, original photo/video dragging and file clipboard, explicit file
selection with retry, phone media-output selection, tray quick actions, optional
sign-in startup, and an opt-in same-user automation API with `unityctl`.
The exact Unity Linux icon is embedded in the executable, windows and tray.
See the [Windows guide](docs/guide.md), [Windows 10 transport](docs/windows10.md),
[local API](docs/local-api.md), and [feature parity audit](docs/parity.md).

Use the matching [Unity Android companion](https://github.com/MukhilDharan5/Unity_Android).
Keep its existing signing identity and pair Windows separately from Linux.
This Windows installer does not replace Android applications. **Unity Phone** and
**Unity Messages** now have dedicated native WinUI 3 Windows applications, launched
with `UnityPhone.exe` and `UnityMessages.exe`. Calls and Messages tabs have been
removed from the Unity shell. Unity retains pairing, transport and feature settings.
See [Phone and Messages for Windows](docs/communications.md) for setup, features,
validation and the remaining cellular Bluetooth audio limitation.

**Connectivity → Windows Bluetooth phone connection → Connect phone audio**
opens Windows' native Bluetooth audio receiver independently of the Android
companion. The Samsung M35 on this laptop passed authenticated RFCOMM and native
Bluetooth audio connection checks. See [Bluetooth diagnosis](docs/bluetooth.md).

Register Firefox with `./scripts/register-firefox.ps1` after publishing. Enable
both integration switches, then use the new **Firefox** page. The receiver uses
a same-user named pipe and keeps summaries only in memory. The extension's
current “Connect to Unity Linux” setting also enables this compatible Windows host.

A native **WinUI 3** port of Unity Linux, using the existing **Unity protocol v1** and the unmodified Unity Android companion. Everything specific to Windows lives in this directory. Linux and Android sources remain independent.

The interface uses fully opaque surfaces with rounded rectangular buttons, fields and navigation items, plus rounded cards, dialogs and media frames. A slightly lighter navigation pane and darker content pane run from top to bottom through the integrated title bar, with no title-bar band or divider. Each pane's title is centered within that pane. System/light/dark appearances, native file pickers, keyboard navigation and a notification-area icon are included. See [Windows appearance](docs/ui.md).

## Run

Requires **Windows 10 build 19041 or later, x64**, or Windows 11. Windows 10 uses Bouncy Castle 2.7.0 for TLS 1.3; Windows 11 uses Schannel. Both retain the same certificate fingerprint, pairing proof and protocol. There is no TLS 1.2 or plaintext fallback. No account or external service is required.

After building, open **`dist/Unity/Unity.exe`**. Keep the entire `dist/Unity` directory together. The self-contained publish includes .NET and the Windows App SDK; the smaller default publish requires the .NET 10 Desktop Runtime.

```powershell
cd Unity_Windows
./scripts/build.ps1 -Publish -SelfContained
./scripts/run.ps1
```

Building requires the .NET 10 SDK. NuGet restores the pinned Windows App SDK and audio dependencies. `-Offline` uses the current user's existing NuGet cache; normal builds use nuget.org. All project build caches and output stay here, under `.tools`, `bin`, `obj`, and `dist`.

To install the standalone build for your Windows account, run `./scripts/install.ps1 -Launch`. It copies and verifies the build under `%LOCALAPPDATA%/Programs/UnityWindows`, adds **Unity Phone Companion** to the Start menu and desktop, and registers an uninstaller in Windows Installed apps. Administrator access is not required. Pairings and received files remain in the separate per-user data directory. Installation does not enable automatic startup.

Open `Unity.slnx` in a current Visual Studio with .NET desktop/WinUI tooling, or use the PowerShell scripts. `-Configuration Debug` creates a debug build. The CLI build does not require Visual Studio.

## Pair the existing Android app

1. Connect the computer and phone to the same private Wi-Fi/LAN. Open Windows Unity → **Settings**.
2. Enter the displayed computer address and TCP port **17161** in Android Unity → **Settings → Computer connection**. Compare and enter the **complete SHA-256 certificate fingerprint from this computer**. Discovery replies are not identity proof.
3. Click **Discover** on Windows to open the 90-second pairing window, then **Save and connect** on Android. Review the phone name and identity in Windows and click **Approve**.
4. The phone reconnects with its saved credential. Enable desired features and permissions on Android. Windows **Permissions and capabilities** provides separate per-phone policy switches; remote lock and screen sharing start disabled.
5. For Bluetooth, bond the devices in Windows and Android Bluetooth settings first. Choose this computer in Android's Bluetooth computer picker. Select **Bluetooth + Wi-Fi / LAN** to keep both links connected. Both links use the same verified fingerprint and secret.

If Windows Firewall asks, allow Unity on your **private** network. Unity does not alter firewall rules, adapter power, OS Bluetooth trust, Android permissions, or Wi-Fi settings. If a managed firewall blocks the connection, allow inbound TCP 17161 on the private network; UDP 17162 is optional discovery. The Android companion currently uses manual address entry.

Windows has its own certificate and pairing store; verify its fingerprint and pair with it independently of an existing Linux installation. Existing companions retain the core features; companion 0.1.40 adds the multi-computer coordinator.

## Features

| Area | Windows behavior |
| --- | --- |
| Pairing and reconnect | Persistent identity, local approval, pinned TLS 1.3, device-bound HMAC-SHA256 challenge; Android reconnects automatically |
| LAN and Bluetooth | Simultaneous independent authenticated sessions; Bluetooth control preference, LAN bulk preference, fallback for new work; same three RFCOMM UUIDs as Linux |
| Overview | Actual connection, battery/power/time telemetry, network, find Ring/Stop, URLs and automatic bidirectional clipboard text sync |
| Notifications | Phone notification list, dismiss, actions and replies; native Windows notification-area alerts |
| Unity Messages | Dedicated WinUI app: inbox, paginated history/search, contact picker, SIMs, versioned drafts, pins/archive/mute, deletion and carrier status |
| Unity Phone | Dedicated WinUI app: contacts, favorites, editing/groups, recents, keypad, speed dial, call popup, conference/SIM/post-dial/audio controls through Android Unity Phone |
| Files | Native chooser and drag/drop, streaming in both directions, 64 MiB limit, SHA-256 verification, abort cleanup, no automatic opening |
| Folder browsing and photos | Android-granted folder tokens, small validated previews, verified original photo/video dragging and file clipboard |
| Media | Android MediaSessions plus Windows GSMTC players, phone sessions in Windows Now Playing, exact-session controls, track-bound seeking and negotiated 1024-pixel covers |
| Device volume | Windows Core Audio output and Android media volume/mute, current-output tokens, quiet received snapshots |
| Connectivity | Phone Mobile Hotspot switch, phone-reported connected Bluetooth devices and address-scoped disconnect switches through Samsung Routines; opt-in companion 0.1.35 reporting and Nearby devices permission. See [setup](https://github.com/MukhilDharan5/Unity_Linux/blob/main/docs/connectivity.md). |
| Audio routing | Windows to phone uses Wi-Fi / LAN stereo with local output muted. Phone to Windows uses Bluetooth mono. Each stream uses bounded PCM over a separate authenticated TLS connection. |
| Screen sharing | Windows Graphics Capture with connected-display selection and bounded JPEG streams in both directions; local approval or explicit per-phone unattended permission; optional black-screen mode |
| Phone control of Windows | Mouse, scroll, Unicode text, allowlisted keys/modifiers, sequence and session checks, only during an approved Windows screen share |
| Phone remote input | Android Unity IME text and accessibility tap/swipe with normalized coordinates |
| Locking, ringer, hotspot | Native Windows lock, Android device-admin lock, ringer/DND, phone-reviewed tethering-settings request; optional [Samsung Routines triggers](https://github.com/MukhilDharan5/Unity_Linux/blob/main/docs/samsung-routines.md) for hotspot on/off and a phone-configured Bluetooth disconnect with companion 0.1.34 |
| Background operation | Close to notification area, tray actions, optional sign-in startup and opt-in same-user CLI. Quit stops the host |

### Platform limits

- **Windows Bluetooth HFP cellular-call audio/control is not implemented.** Linux oFono/WirePlumber code cannot run on Windows. Live call controls require the optional Unity Phone app role on Android; ordinary dialing, contacts and history keep their own Android permissions. The app explains and disables unavailable HFP controls. Cellular audio stays on the phone or its OS-managed headset.
- Windows screen capture shares the **locally selected connected display** using Windows Graphics Capture after local confirmation. **Blank laptop display while sharing** covers local displays in black and keeps the phone view live. Ctrl+Alt+Shift+U, stop, disconnect, policy disable, unpair and exit restore them. This keeps the panel powered; physical panel power-off freezes capture or wakes the panel on this laptop. Phone-initiated startup requires the separate opt-in in Settings. Elevated-window input remains unavailable. See [screen sharing and audio](docs/screen-audio.md).
- Windows audio routing captures the shared-mode output and temporarily mutes its endpoint. Stopping the stream restores its mute setting. Audio outside the WASAPI loopback mix remains subject to the output driver and media app.
- Windows album covers use bounded native thumbnails; sources may omit covers. Full covers are hash-verified and delivered separately from metadata. Windows Now Playing exposes enabled phone sessions without playing audio locally.
- Alerts use WinRT interactive Toast notifications (per-user HKCU AUMID registration, button actions, OTP verification code copy, Continuity prompts, Hotspot offers, and tag-based remote dismissal) with notification-area balloon fallback. The host remains a user tray process; the optional local API, AppBus, and sign-in startup all start off.

## Data and security

**Settings → Local device data → Collect local device data** adds optional, consent-gated collection of this Windows PC's battery/power, network, media/audio, hardware and active-app usage. It starts off and polls every **5 seconds** after approval, saving a readable CSV at `%LOCALAPPDATA%/UnityWindows/local-collection.csv`. The CSV keeps the most recent **30 minutes** of samples and prunes older rows while Unity runs and when collection resumes. Turning it off stops collection and deletes the CSV. There is no upload, dashboard connection or phone sharing. Unsupported/denied fields are explicitly unavailable. See [local collection, sources and limits](docs/local-collection.md).

Runtime data is per Windows user, at `%LOCALAPPDATA%/UnityWindows`. `identity.dat` encrypts the certificate private key and phone credentials together using **DPAPI CurrentUser**. An unreadable store fails rather than silently generating a new identity. An imported private-key handle uses the Windows user key provider needed by Schannel; the persisted application identity remains DPAPI protected.

Received files go to `Received` inside that directory. Pending `.part` files are never offered as completed files. Windows reserved names, path separators, alternate data streams, trailing dots/spaces, invalid lengths and digest mismatches are rejected. Incoming links and files never open automatically. Clipboard text is applied automatically while enabled; see [clipboard setup and Android background limits](https://github.com/MukhilDharan5/Unity_Linux/blob/main/docs/clipboard-sync.md). Live phone state and previews clear after the final link disconnects. Operations and stream tokens remain bound to their original connection and transport; interrupted work is never replayed on a replacement link.

`unity.log` records bounded connection/operation diagnostics, not message bodies, file contents, secrets or screen/audio data. Keep `identity.dat` private; do not copy it to another Windows account. Unpairing revokes the credential and closes both links.

## Verification

```powershell
./scripts/test.ps1
./scripts/test.ps1 -AndroidInterop
./scripts/test.ps1 -ProbePlatform
```

The dependency-free test runner uses actual loopback TLS 1.3 sockets, independent framed peers, DPAPI, transfer verification, dual-link routing, replay checks and session-bound screen side streams. `-AndroidInterop` compiles **the actual, unmodified Android `Protocol.kt` and `PinnedTls.kt`** with `tests/AndroidPeer.kt`, using Android Studio's bundled JDK and Kotlin compiler plus the pinned org.json test jar. It verifies pairing, HMAC, pinning, Unicode command/result frames and file bytes in both directions. Android Studio is optional for ordinary builds and tests.

The standard suite passes **362 checks**, including **69 local-collection checks**, media cover ordering and revocation, local API and AppBus access grants, original-file correlation, feature lifecycles, connection recovery (`_connection`), unlimited file chunks, verification code extraction, interval-deduplicated WellBeing, ECDSA P-256 phone biometric verification, DirectShow virtual camera/microphone shared memory, Continuity, Hotspot recovery, audio queues and display restoration. `./scripts/test.ps1 -PythonInterop` adds three independent OpenSSL/TLS checks; `-ProbePhoneMedia` adds seven native Windows Now Playing checks. The WPF layout validation checks **248 layout and state assertions** across all 12 pages in Light and Dark themes. Android interoperability and native audio/display probes are separate options. See [validation and the physical-device checklist](docs/testing.md) and [feature parity](docs/parity.md).

Use `./scripts/run.ps1 -Demo` for an explicitly labeled, disconnected UI preview. It uses separate state and sample data; it never starts network listeners. `Unity.exe --state-dir C:\path\to\isolated-state` isolates manual tests from real pairing. Remote commands are disabled in preview mode.

## Source layout

| Directory | Responsibility |
| --- | --- |
| `src/Unity.Core` | Bounded v1 framing, identity/DPAPI, connection sync (`_connection`), TLS pairing/auth, AppBus, ECDSA P-256 phone auth, transfer quarantine |
| `src/Unity.Platform` | Windows RFCOMM, Core Audio/WASAPI, GSMTC, scrcpy virtual displays, peripherals, continuity, toast alerts, OTP extraction, WellBeing, DirectShow virtual input bridges |
| `src/Unity.Desktop` | Default WPF UI (Unity, Unity Phone, Unity Messages), Apps, Devices, WellBeing, Gallery, tray, and settings |
| `src/Unity.Cli` | `unityctl` CLI client for the opt-in same-user automation API and AppBus |
| `src/Unity.Windows` | Earlier WinUI 3 shell (`-LegacyWinUI`) |
| `native/virtual_devices` | MSVC C++ DirectShow COM capture filter (`UnityVirtualDevices.dll`) for Unity Phone Camera and Microphone |
| `tests` | Protocol/security/parity checks, WPF layout validation, and Kotlin Android protocol peer |
| `scripts` | Build, portable publish, virtual-device build, run and test entry points |

The compatibility reference is [Linux protocol v1](https://github.com/MukhilDharan5/Unity_Linux/blob/main/docs/protocol.md), [Bluetooth](https://github.com/MukhilDharan5/Unity_Linux/blob/main/docs/bluetooth.md), [media](https://github.com/MukhilDharan5/Unity_Linux/blob/main/docs/media-sync.md), and [device volume](https://github.com/MukhilDharan5/Unity_Linux/blob/main/docs/device-volume.md). Native API references: [WinUI 3](https://learn.microsoft.com/windows/apps/winui/winui3/), [self-contained deployment](https://learn.microsoft.com/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps), [RFCOMM server](https://github.com/microsoft/Windows-universal-samples/blob/main/Samples/BluetoothRfcommChat/cs/Scenario2_ChatServer.xaml.cs), [NAudio](https://github.com/naudio/NAudio).

## Relationship to other Unity projects

[Unity Android](https://github.com/MukhilDharan5/Unity_Android) is the phone connectivity companion for this Windows host. [Continuity Companion](https://github.com/MukhilDharan5/Unity_Continuity_Companion) supplies the optional Firefox extension; this repository owns the Windows native host. [Unity Linux](https://github.com/MukhilDharan5/Unity_Linux) is the sibling Linux desktop implementation with which this Windows 1.6.0 release achieves feature parity across the Unity v1 protocol. This repository also includes standalone WPF **Unity Phone** and **Unity Messages** windows backed by Android's companion bridges. See the [Unity hub](https://github.com/MukhilDharan5/Unity) for the project map.
