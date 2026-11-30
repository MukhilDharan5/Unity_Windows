# Unity desktop — WPF

Version 1.5.2 uses the Windows native title bar for Unity, Phone, Messages,
call windows, and dialogs. Windows owns Minimize, Maximize/Restore, Close,
the window menu, dragging, resizing, and Snap behavior. Custom caption buttons,
caption hit testing, and reserved client-header space have been removed.
Services start explicitly once per application lifetime; theme changes and
closing/reopening windows do not restart or remove the network listener.

Unity, Unity Messages, and Unity Phone have a native .NET 10 WPF frontend.
The design follows the Linux apps with Windows typography, rounded opaque
surfaces, quiet navigation, adaptive panes, and native text editing.
The WPF project references the existing Core and Platform services directly.
One process owns the shared connection, tray icon, and three independent windows.
It does not load WinUI, Windows App SDK, Electron, or WebView.

## Build and run

From the repository root:

```powershell
./scripts/build-wpf.ps1 -Offline -Publish -SelfContained
./scripts/run.ps1 -Demo
# Or launch dist/UnityWpf/Unity.exe, UnityPhone.exe, UnityMessages.exe.
```

The self-contained x64 folder includes .NET. Keep the whole folder together.
Windows 10 build 19041+ and Windows 11 remain the supported OS targets.
The existing WinUI and Rust outputs are separate and remain available through
`scripts/run.ps1 -LegacyWinUI` and `scripts/run.ps1 -Native`.

The live app uses the existing %LOCALAPPDATA%/UnityWindows identity and settings.
Only one live frontend may own that identity. The normal singleton activates an
already running Unity host. Quit the previous frontend from its tray icon before
starting WPF to use the new interface. Pairing credentials are retained.
Demo mode uses separate state, synthetic data, and no network listeners.

## Interface and behavior

Unity retains Overview, Notifications, Files, Photos, Connectivity, Media,
Remote Control, Firefox, and Settings. Open Unity Phone and Unity Messages
from the Start menu, the Unity tray menu, or their individual executables.
Navigation collapses below 760 logical pixels in Unity and 700 in Phone.
Messages switches between inbox and conversation below 650 logical pixels.
The composer and essential call controls remain outside scrolling content.

The managed feature handlers preserve their existing commands, capabilities,
provider restrictions, SIMs, explicit file selections and retries, original-photo
clipboard/dragging, bidirectional text clipboard, media, audio, screen viewing,
screen approval, remote input, Bluetooth controls, Firefox, local collection,
local automation, startup, contact editing/groups/linking/vCards, calls/DTMF/
conference/audio endpoints, and paginated messages with versioned drafts.
An unconfirmed SMS retains text and its nonce; sending is never automatically
replayed. Quit waits for a message draft to save. Android remains authoritative.

Messages is SMS only. Windows cellular HFP audio is still not implemented;
Windows media reception does not supply a cellular call microphone.
Android permission, carrier, and hardware limitations remain unchanged.

## Validation

`scripts/test-wpf.ps1` builds and checks the actual WPF windows with isolated
sample data, saves PNG previews, then runs the existing backend tests.
It also verifies that both portable companion launchers share one host.
`-CommunicationsUi` adds a simulated Android peer over real TLS and Windows UI
Automation for contact/card/keypad/settings access, SMS draft and uncertain-send
retry handling, and clearing private views on disconnect.

UI previews are offscreen captures of actual WPF content. Raster scaling checks
do not substitute for a physical mixed-DPI monitor test. Real Android calls,
carrier SMS, Bluetooth audio, screen sharing, and Windows 11 need hardware
acceptance checks when the current development machine is Windows 10.

![Unity overview](wpf-previews/unity-overview-light.png)
![Messages](wpf-previews/messages-wide-light.png)
![Phone contact](wpf-previews/phone-contact-light.png)
![Compact keypad](wpf-previews/phone-keypad-compact-light.png)

See [recorded validation](wpf-validation.md) for the completed checks.

