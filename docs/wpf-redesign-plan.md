# Native WPF redesign

The Windows desktop uses WPF on the existing .NET 10 toolchain. Unity, Phone,
and Messages remain separate windows sharing one in-process UnityHost and
DesktopServices instance. The existing Rust and WinUI sources remain available
for comparison. No browser, WebView, Windows App SDK, or third-party UI toolkit
is required by the WPF frontend.

## Design

- Follow the Linux apps' navigation, conversation hierarchy, contact cards,
  grouped preferences, and focused call windows, using Windows typography,
  keyboard conventions, caption controls, and file dialogs.
- Use opaque light/dark surfaces, an 8-pixel spacing grid, restrained blue
  selection, rounded controls, neutral avatars, and green outgoing SMS bubbles.
- Unity uses a device sidebar and dedicated pages for Overview, Notifications,
  Files, Photos, Connectivity, Media, Remote Control, Firefox, and Settings.
- Messages uses a conversation list, fixed conversation header, scrollable
  history, and pinned composer. Phone uses Recents, Contacts, Favorites, Keypad,
  Settings, detailed contact cards, and a separate call popup.
- Navigation collapses on narrow windows; content wraps instead of clipping.
  Pane changes preserve drafts, loaded history, selection, and scroll position.

## Functionality contract

Port the existing managed feature handlers rather than replacing them with
sample actions. Preserve identity/pairing, TLS and dual transports, capability
checks, transfers and original-photo downloads, clipboard, media/audio,
screen sharing and input, Bluetooth controls, Firefox, local collection,
startup, local API, tray, contacts and provider restrictions, SIMs, call
capabilities/DTMF/audio endpoints, pagination, and versioned SMS drafts and
idempotent explicit submissions. Android remains authoritative. Existing
platform limitations such as Windows cellular HFP audio remain documented.

## Delivery sequence

1. Add a WPF project, shared styles, native window shell, and application lifetime.
2. Port the managed feature handlers and replace WinUI-specific platform glue
   with WPF equivalents. Keep the established core/platform services intact.
3. Build adaptive Unity, Messages, Phone, contact, keypad, and call layouts.
4. Add portable publishing and launchers, an isolated disconnected demo, and
   repeatable UI validation without touching a real phone or pairing store.
5. Build, run backend regression checks, exercise actual WPF windows and
   simulated communications, and capture light/dark/narrow previews. Record
   hardware-dependent validation separately from automated results.

## Acceptance

The delivered UI must be native WPF, expose the existing supported functions,
remain usable at narrow widths and 100–200% scaling, retain drafts across
resize/theme changes, support keyboard operation and high contrast, and keep
device/network work asynchronous. Windows 10 build 19041+ and Windows 11 x64
remain the target platforms. Verify the current machine and explicitly record
any Windows 11 or physical-device checks that could not be performed.
