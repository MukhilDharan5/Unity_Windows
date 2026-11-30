# Connection stability, native desktop 1.4.1

Desktop media snapshots previously sent `artwork_id: null` when a Windows player
had no cover or its cover was still loading. Android's receiver treats the
presence of that field as an assertion of a valid SHA-256 hash, so the snapshot
raised an exception and closed the entire connection. Missing cover identities
are now omitted, and inline images are removed as needed to fit Android's
64,000-byte metadata limit. Full covers still travel separately. This contract is
defined by the [Android desktop media receiver](https://github.com/MukhilDharan5/Unity_Android/blob/main/app/src/main/java/org/unityconnect/companion/Media.kt).

The Windows host now sends `ready` and initial capabilities before publishing a
session to background services. Previously the publisher could write an event
before `ready`, or interleave bytes with its unguarded write. Replacement sessions
finish initialization before atomically replacing their predecessor. Disposal no
longer runs inside a retryable ConcurrentDictionary update callback.

The device view has a lifetime separate from individual transport generations.
Adding or losing Bluetooth while LAN remains connected preserves lists, message
history, selection and local text. Pending commands still belong to the original
session: replacement fails that work and never replays it on a different link.
Companion results also check the original session and Android process epoch.
The final disconnect immediately hides private state and ends the view lifetime.

Phone and Messages compare only state relevant to their own interface. Unrelated
battery, desktop media and collection updates no longer invalidate those windows.
The phone picker is rebuilt only when paired IDs or names change. Main-window
painting also follows visible summary changes. Table updates suppress intermediate
drawing and preserve the scroll position. Buttons and navigation use rounded,
solid surfaces; detail rows have more space and no enclosing legacy frame.

Native host diagnostics now go to `%LOCALAPPDATA%/UnityWindows/unity.log` instead
of discarded stderr. The file rotates after 512 KiB and retains one previous file.
It records connection stages and startup errors without message bodies, credentials
or media bytes. Superseded sessions cannot overwrite a healthy connection status.

Validation: 307 engine checks passed, including Android metadata compatibility,
real TLS sockets, gated handshake
publication, simultaneous LAN/Bluetooth, companion requests surviving secondary-link
changes, replacement cleanup, final disconnect and fresh reconnect. Native tests
pass across all 11 pages, light/dark themes, and dedicated companion windows.
The companion smoke test sends 50 unrelated snapshots and asserts no pending
window/picker repaint and no loss of history or local edits.

Physical Android, Bluetooth radio, Wi-Fi and screen-stream behavior require a
connected phone. The source-level and loopback checks do not establish that the
physical phone has reconnected. Keep Unity open on Android on the same LAN while
checking the desktop's connection status and bounded diagnostics.

References: [ConcurrentDictionary callback semantics](https://learn.microsoft.com/dotnet/api/system.collections.concurrent.concurrentdictionary-2.addorupdate),
[Win32 update regions](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-invalidaterect).
