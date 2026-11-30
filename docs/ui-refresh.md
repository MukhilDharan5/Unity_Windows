# Native Windows UI refresh

Unity, Unity Messages, and Unity Phone use the existing Rust/Win32 frontend and
the existing shared headless device engine. Rendering, lists, text editing,
menus, dialogs, and window management are native. There is no HTML, browser
runtime, WebView, or new UI networking layer.

Custom surfaces, selection, initial badges, message bubbles, and dial keys use
pixel-aligned rectangles. This avoids aliased circular/rounded GDI edges at
fractional display scaling. Windows retains its own native window-frame shapes.

## Simple defaults

Unity's Overview shows connection, battery, and common actions. Device details
and less-used actions remain available under More. Sharing a link reveals its
input only when requested. Settings separates General, Features, and Advanced;
all previous settings remain accessible, and pending pairing requests remain
visible. Row details appear after selection. Routine transport diagnostics,
item counts, and DPI percentages no longer occupy the main screen.

Messages uses neutral avatars, a focused conversation, green outgoing bubbles,
grouped dates, and a bottom composer. Draft and conversation management live in
the ellipsis menu. Search filters locally immediately and requests results from
the phone after 350 ms. Refresh and pagination remain in the search menu.
SIM selection appears when multiple subscriptions are available.

Phone keeps Recents, Contacts, Favorites, and Keypad. Narrow windows show a list
or detail pane with Back navigation. Dial keys adapt to width and height; the
call view uses a charcoal surface. Answer, end, and hold follow Android's actual
capabilities. The existing call commands and audio ownership are unchanged.

## Adaptive and accessible controls

Unity collapses navigation below 760 logical pixels. Phone and Messages switch
to one pane below 650 logical pixels. Minimum outer window sizes are 500 × 560
and 380 × 500 logical pixels respectively. Content reflows across per-monitor
DPI changes. All page actions remain accessible through visible controls or
native overflow menus.

Navigation, contacts, and conversations use native owner-drawn list boxes with
keyboard selection, scrolling, and accessible item text. Editors retain native
selection, caret, IME, and clipboard behavior. Icon buttons retain descriptive
native names. High contrast uses system colors. Back/Escape, resizing, and theme
changes preserve editor text and loaded history.

## Previews

All preview data is synthetic; demo mode starts no backend or listener.

![Unity](native-preview.png)
![Messages](rust-messages.png)
![Compact Messages](messages-compact.png)
![Compact keypad](phone-keypad-compact.png)
![Compact call screen](phone-call-compact.png)
![General settings](settings-general.png)

## Validation

- Rust: 19 unit tests passed; the pre-existing identity compatibility test remains
  ignored because it requires a separately prepared managed identity fixture.
- Native UI smoke: all eleven page models, 33 Unity layouts, 64 companion
  layouts, simulated 96/120/144/192 DPI, multiple SIMs, light/dark themes, quiet
  snapshots, pagination, draft preservation, uncertain submissions, and complete
  settings access passed.
- Existing backend regression suite: 307 checks passed.
- Packaged frontend/engine: 18 checks passed against isolated state with
  listeners off, including shared launchers and clean shutdown.

Simulated DPI checks validate application layout; they do not replace a physical
multi-monitor test. Actual Android calls, carrier SMS, Bluetooth audio, and
screen sharing still require connected hardware. This UI change does not fill
the previously documented Windows backend or migration gaps.
