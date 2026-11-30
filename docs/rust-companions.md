# Unity Phone and Unity Messages for Windows

The dedicated Phone and Messages frontends are written in Rust and Win32. Their
split-pane design follows the existing Unity Linux and Android apps:
a quiet sidebar, clear selections and initial badges, a focused detail area, and an
inline composer. Windows retains its native title bar and window controls.
The UI uses opaque surfaces and native controls without a browser or WebView.

![Unity Phone](rust-phone.png)
![Unity Messages](rust-messages.png)

## Run

```powershell
./scripts/build-native.ps1 -Publish -SelfContained
./dist/UnityNative/UnityPhone.exe
./dist/UnityNative/UnityMessages.exe
```

Both applications also open from Unity's Device menu, sidebar, or notification-area
menu. Phone and Messages have separate windows and share the existing headless
C# backend. Opening the second app activates the running Unity instance instead
of creating another network listener. Closing a companion hides its window and
retains its editor state. Quit Unity from the notification area to stop the host.
Unsaved text and an active SMS submission are checked before quitting.

For an explicitly disconnected preview, append `--demo` to either executable.
Preview contacts and conversations are synthetic; device commands are disabled.

## Phone

Use Recents, Contacts, Favorites, or the keypad. Search loads contacts through
the existing Android API after a short debounce; the search ellipsis menu contains
Refresh and Load more. Load more uses the returned pagination offset. Calls
use the chosen phone SIM. While a call is active, answer, end, mute, and
hold/resume controls use the Android call state. Select a contact and use
Message to open it in Unity Messages. Contact editing opens the phone's account
editor. Initials are used for contact badges. Narrow windows show one pane with
Back navigation. The keypad adapts to width and height; calls use a charcoal
surface and keep essential controls visible. Answer is shown only for an
answerable call. SIM selection is shown when multiple subscriptions are available.

Android Unity Phone still owns contacts, calls, permissions, and audio routing.
The Windows frontend does not add a Bluetooth hands-free microphone or call
recording. The same companion-access setup as the existing Windows build applies.

## Messages

Choose a conversation or use New message, enter a phone number, and Open
recipient. SMS bubbles are green for outgoing messages and neutral for incoming
messages. Search, conversation/history pagination, SIM selection, shared draft
loading/saving, pinning, archiving, muting, read state, and confirmed deletion use
the existing Unity Messages backend. Earlier messages and conversation actions
are in the conversation ellipsis menu, along with Save draft and Reload shared
draft. Refresh, Load more, and the archive filter live in the search ellipsis
menu. The composer stays at the bottom and grows to accommodate text. Dates are
grouped and carrier status follows the provider; repeated per-message times are
omitted. The SIM field appears only for multiple subscriptions.

Enter sends from the message editor; Shift+Enter inserts a newline. Ctrl+N starts
a new message and Ctrl+F focuses search. Changing conversations or phones checks
for unsaved text. Hiding the window keeps the text in memory; Save draft writes
the shared draft to Android. Delayed draft replies cannot replace newer edits.
Uncertain submissions retain text and the existing backend's retry identity.
Sending is always an explicit action and is never retried automatically.

This remains SMS through Android. MMS, RCS, iMessage, attachments, and group MMS
are not added by the visual redesign. Sent/delivered status depends on Android
and the mobile carrier.

## Validation

`scripts/test-native.ps1` creates the actual native windows at the current DPI,
captures light and dark previews, and checks the shared request queue, keypad,
uncertain submissions, and late draft replies using an isolated local queue.
It checks 64 companion layouts at 100–200% DPI, with and without multiple SIMs,
and verifies Back, resizing, and theme changes preserve drafts and history.
`scripts/test-native-engine.ps1` checks the packaged frontend/backend connection
with isolated state and no network listeners. Physical phone call/SMS checks
remain a separate validation step.

Design references: the adjacent Unity Messages Linux conversation/compact
screenshots and Unity Phone Android keypad/in-call screenshots. See
[UI refresh](ui-refresh.md) for compact Windows previews and validation limits.
