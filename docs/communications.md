# Unity Phone and Unity Messages on Windows

Version 1.3 adds two dedicated native WinUI 3 applications for Windows 10 build
19041+ and Windows 11, x64. Open **Unity Phone** or **Unity Messages** from the Start
menu after installation. Portable launchers are `UnityPhone.exe` and
`UnityMessages.exe` in `dist/Unity`. Keep the complete published folder together.

The apps share the installed Unity host, its existing DPAPI identity, and its
authenticated LAN/Bluetooth sessions. Their windows have independent lifetimes;
closing them keeps Unity's tray connection running. The Unity shell no longer
contains Calls or Messages tabs, inboxes, composers, dialers or call controls.
The tray can launch either dedicated app. No second network listener, Android
provider database, cloud service or separate pairing system was added.

## Android setup

1. Keep the existing Unity Android companion and pair **Windows separately from
   Linux** in its computer list, using the full Windows fingerprint from Unity
   Settings. The two operating systems can have the same Bluetooth address while
   having different Unity certificates.
2. Install the matching Android Unity Phone and Unity Messages apps. Make Phone
   the default dialer and Messages the default SMS app; grant the permissions you
   want to share. Enable each app's companion access and its feature in Unity.
3. Use the phone selector in either Windows app. The Android companion must carry
   the `call_control/phone` and `sms/messages` adapters supplied by those projects.
   Legacy direct SMS access is not a fallback.

## Phone

- Recents with details, duration, call type, SIM identity, redial and confirmed
  entry/all-history deletion.
- Contacts/favorites with search, pagination, alphabet search, contact cards,
  photos, multiple-number selection, calls, Messages launch and favorite changes.
- Account-aware editing on the phone, plus device-contact editing on Windows:
  structured names, labeled phone/email/address/organization/birthday/note/website
  fields, photo replacement/removal, and preservation of unknown field rows.
- Writable-source checks for delete/link/separation, exposed account groups and
  device-group creation, and native save-file vCard export. Postal addresses are
  selectable text; the app does not send them to an external map service.
- Keypad, SIM choice, speed dial 2–9 by right click, and phone settings.
- Separate call popup, caller photo, per-call duration, answer/decline/end,
  capability-checked hold/resume/swap/merge/split, conference participants,
  call-account selection, add-call, mute and post-dial confirmation.
- Press/release/cancel/keyboard DTMF, stopped on focus loss and popup closure.
  End-call controls remain pinned outside the popup's scrolling content.
- Exact Android endpoint selection. Android continues to enforce emergency,
  carrier, role, permission and account restrictions.

Phone's Binder-sized contact photos and vCards have a bounded larger reply budget
only for an outstanding recognized Phone request; ordinary Unity traffic retains
its normal text limit.

## Messages

- Conversation and history pagination, literal message search, contact lookup,
  recipient selection, dual-SIM sending and carrier sent/delivery/failure status.
- Shared read state, pins, archive, mute, and confirmed deletion on Android.
- Phone-owned versioned drafts, serialized/debounced writes, flush before changing
  recipient/device or closing, conflict preservation and explicit draft reload.
- A single nonce for an explicit submission, retained for uncertain retries.
  Sending never automatically replays on timeout, restart or reconnect. Unknown
  and failed submissions preserve local text and direct the user to the phone.
- Incoming messages render from Android's confirmed event and reconcile with the
  provider. Session/epoch replacement, revocation and disconnect clear private
  views and reject late replies. Calls launch the dedicated Phone app.
- Narrow-window conversation mode, native keyboard/accessibility controls,
  Ctrl+N, Ctrl+F, Enter to send and Shift+Enter for a newline.

Messages matches the source app's **SMS-only** scope. MMS, RCS and iMessage are not
implemented by either source or Windows client. Windows appearance follows Unity
Settings. Android appearance preferences are controlled separately in Phone.

## Bluetooth connection repair and limits

Unity's data connection is separate from A2DP media audio and HFP cellular audio.
On the tested Windows 10 laptop, Android/Unity data was connected while Windows
had no enabled audio-source service for the M35. Enabling **only that phone's**
standard Audio Source service created its A2DP endpoint, and a native audio
connection succeeded. No Bluetooth bond, registry link key, certificate, driver
package or firewall policy was replaced.

**Unity → Connectivity → Connect phone audio** now enumerates paired phones,
enables that phone's built-in Windows media profile if needed, waits for its real
media interface and opens the receiver. **Check phone profile** explains disabled
services. **Reconnect media audio** is opt-in; Disconnect turns it off. Automatic
recovery waits while Android reports a call. Unity re-advertises after radio
changes, and **Restart Unity Bluetooth** retries its listeners without unpairing.

The current Windows key passed an authenticated/encrypted Bluetooth probe.
The dual-boot Linux filesystem was not accessible from Windows, so its key was not
compared or modified. A future failure only after switching operating systems
still needs a fresh bond test in each OS; that is different from missing audio
services and from Unity's certificate pin.

**Desktop cellular HFP audio/microphone is not implemented.** The popup exposes
Android's actual call endpoints. Windows media reception does not supply a call
microphone. This remains a parity gap with the Linux computer-audio path, and full
physical Windows/Android feature parity is not claimed. Windows 11 hardware,
real cellular/conference calls and carrier SMS delivery require device acceptance
testing; this machine runs Windows 10 LTSC build 19044.

## Build and validation

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build.ps1 -Offline -Publish -SelfContained
powershell -ExecutionPolicy Bypass -File scripts/test.ps1 -Offline
powershell -ExecutionPolicy Bypass -File scripts/test.ps1 -Offline -CommunicationsUi
```

Native UI tests use an isolated identity and simulated Android peer over real TLS.
They disable Bluetooth advertising so test identities cannot compete with the
installed host's SDP registrations. They exercise contacts, keypad/settings,
messages, uncertain-send retry behavior, shell tab removal and disconnect clearing.
No real SMS, contact mutation or cellular call is submitted by this fixture.

Read-only identity check: `unityctl identity`. Launch-only IPC:
`unityctl launch-phone --device ID` and
`unityctl launch-messages --device ID --recipient NUMBER` while Unity is running.
These actions require no automation access grant and cannot execute remote controls.

Native API references: [Windows audio reception](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback),
[per-device Bluetooth services](https://learn.microsoft.com/en-us/windows/win32/api/bluetoothapis/nf-bluetoothapis-bluetoothsetservicestate),
[same-user named pipes](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.pipeoptions).
