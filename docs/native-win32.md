# Unity native Win32 desktop

The native desktop migration lives in `native/`: Rust owns the window, message
loop, menus, navigation, controls, tables, search, theme, DPI handling, file picker,
drag-and-drop, clipboard, and notification-area lifetime. Version 1.4.1 uses
opaque surfaces, restrained blue selection, and native controls. The current UI
follows the existing Linux layouts and Android call screens, with a quiet default
view and adaptive panes. See [the UI refresh and validation](ui-refresh.md) and
[connection fixes and validation](connection-stability.md).

[Light preview](native-preview.png) · [Dark preview](native-preview-dark.png)

Build from the repository root:

```powershell
./scripts/build-native.ps1 -Publish -SelfContained
./scripts/run.ps1 -Native -Demo
./scripts/run.ps1 -Native
```

The portable application is `dist/UnityNative/Unity.exe`. Keep its directory
together. It runs on Windows 10 build 19041+ and Windows 11 x64. Rust MSVC needs
the Windows SDK resource compiler and linker; MSYS2 UCRT64 needs Rust, GCC, and
windres. Pass `-RustBin` and `-CargoHome` when the tools are outside PATH. Cargo
uses the committed lockfile. `-Offline` uses already downloaded dependencies.
The engine build also requires the .NET 10 SDK. `-SelfContained` bundles its runtime.

## Migration boundary

This is a native frontend migration, **not yet a complete Rust rewrite**.
The Rust source now includes protocol-v1 HMAC/hello validation, Windows filename
validation, and experimental DPAPI identity-store compatibility. Those components
are not yet connected to the live frontend; the managed host remains authoritative.
`Unity.NativeHost.exe` retains the existing C# protocol, DPAPI identity, TLS 1.3,
dual transport, transfers, communications clients, and Windows media/capture/audio
services. It has no WinUI or Windows App SDK dependency. Rust owns a hidden child
and exchanges bounded, big-endian, length-prefixed JSON over inherited stdin/stdout.
No UI socket or named pipe is exposed. The separately consented local automation
API remains off by default. Backend errors are shown in the status bar.

Existing WinUI sources and builds are preserved. Native output is kept separately
to allow comparison and avoid replacing the installed application during development.
Both frontends use `%LOCALAPPDATA%/UnityWindows` by default; run only one real host
at a time. Use `--state-dir PATH` to isolate state (the network listener still uses
TCP 17161). `--demo` is fully disconnected, labels sample data, and starts no engine.

## Interface

The sidebar covers Overview, Notifications, Files, Photos, Connectivity, Media,
Remote Control, Firefox, Phone, Messages, and Settings. Below 760 logical pixels,
Sections opens the same navigation as a native menu. Phone and Messages launch
their dedicated windows.

Overview shows connection, battery, and two common actions. Share URL reveals its
field when needed. More contains Stop ringing, Copy fingerprint, and Device
details; Ctrl+F also reveals those details. Other pages keep extra actions under
More, and show row details only after selection. Settings separates General,
Features, and Advanced; pairing opens Advanced to expose the address and complete
fingerprint. Pending approvals stay visible in every settings section. Sensitive
grants and device removal retain their local confirmation.

Phone and Messages have dedicated adaptive Rust windows matching the existing
Linux and Android applications. The `UnityPhone.exe` and `UnityMessages.exe` launchers open
these windows against one shared backend. See [Rust companion applications](rust-companions.md).
Contacts search, favorites,
call controls, conversation search, shared drafts, pinning, muting and deletion
are exposed as native actions. Unconfirmed SMS submissions retain their text and
retry identity. The command inspector in
Tools also exposes the existing allowlisted Phone/Messages methods and protocol
feature actions using explicit JSON arguments. It is an advanced tool; it does
not yet replace polished forms for every contact, SIM, conference, and draft action.

Known migration gaps: gallery thumbnail grids and original-file dragging, in-app phone
screen rendering (scrcpy opens its own native viewer), artwork rendering,
automatic outgoing clipboard updates, complete Phone/Messages
forms and pagination, and full dark common-control chrome are not yet at WinUI
parity. Physical phone/audio/screen checks remain
necessary. Do not treat a successful preview as a device interoperability test.
The Photos page can display an individual validated preview in a native window.

`Ctrl+F`: search; `Ctrl+P`: pairing; `F5`: refresh; `Ctrl+Q`: quit.
Closing a live window keeps Unity in the tray. File → Exit stops the host.

## Validation

```powershell
./scripts/test-native.ps1
./scripts/test-native-engine.ps1
./scripts/test.ps1
```

Native checks cover bounded JSON framing, malformed/truncated/oversize frames,
Unicode, disconnected/sample models, permission state, actual Win32 creation and
navigation through all eleven pages, filtering, and theme switching. The existing
engine suite covers protocol, TLS, transfers, and service lifecycles.

Win32 implementation references: [common controls](https://learn.microsoft.com/en-us/windows/win32/controls/window-controls),
[list views](https://learn.microsoft.com/en-us/windows/win32/controls/list-view-controls-overview),
and [visual styles](https://learn.microsoft.com/en-us/windows/win32/controls/using-visual-styles).
