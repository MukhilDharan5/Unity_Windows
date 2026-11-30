# WPF 1.5.2 validation — 2026-11-16

Validated on Windows 10 LTSC build 19044, x64, using .NET 10.0.404 and
the self-contained .NET 10.0.15 runtime.

## Native window frames

Unity, Phone, Messages, call windows, and dialogs use
WindowStyle.SingleBorderWindow with no WindowChrome. Windows owns the title bar,
caption buttons, system menu, hit testing, dragging, resizing, and Snap behavior.
The custom caption controls, their styles and native subclasses, and their
reserved client-header spacing have been removed.

The content headers remain ordinary WPF controls below the native title bar.
The existing device engine, explicit once-only service startup, identity store,
and pairing protocol are unchanged by this release.

## Checks

- Release build: zero warnings and errors.
- 221 UI checks passed: all pages, wide and narrow sizes, light/dark themes,
  draft preservation, and pinned Send, Call, and End controls.
- Each main app window was checked for standard native window styles, absence
  of custom WPF caption buttons, and Windows-reported Minimize, Maximize, and
  Close button bounds and visibility through WM_GETTITLEBARINFOEX.
- All 14 communications UI checks passed through a simulated Android peer and
  real TLS. Native UI Automation exercised caption controls, theme changes,
  closing to the tray, reopening, accepting fresh authenticated connections,
  and exactly one service initialization.
- The draft fixture waits until loading completes before editing, and the
  automation fixture waits for Fluent's selectable ComboBox peers to be ready.
- The backend was unchanged; its last complete regression run passed 308 checks
  for version 1.5.1.

Client-content previews omit the OS-drawn frame. Native title bars are validated
through the real window handles and UI Automation, rather than inferred from
the client screenshots.

The live app was replaced through its normal Quit action. Its encrypted identity
and pairing file was verified byte for byte before and after restart.
Windows 11 hardware, physical mixed-DPI transitions, and cellular/audio hardware
acceptance checks remain separate from these Windows 10 checks.
