# Windows 1.1 companion parity

Windows includes pairing, notifications/actions, SMS, phone-role call controls,
clipboard, transfers, photos/videos, folder browsing, URLs, media controls, device
volume, hotspot and Samsung routines, remote input, screen capture and locking.

New in 1.1:

- scrcpy 5.0.1, controlled or view-only, with the same server bundled in Android.
  Video/control have separate one-use channels bound to the original authenticated
  connection. The release includes the checksum-pinned upstream viewer and license.
- Saved phone unlock in Remote Control. The existing PIN or printable ASCII
  password is protected with Windows DPAPI for the current user and paired phone.
  Only an explicit unlock/share action sends it; Android tries once while locked.
  Unpairing deletes the saved credential.
- Phone-to-Windows PCM playback and Windows-to-phone WASAPI capture. Automatic,
  Wi-Fi stereo and Bluetooth mono are selectable. Android consent and app capture
  restrictions apply. The separate native A2DP receiver works without Unity Android.
- Encrypted network-address updates, dual-stack IPv4/IPv6 listening and
  campus/shared-LAN addresses. Plaintext discovery starts off.
- A connected Windows display selector, with input mapped to that display.
  An already active virtual display supplied by an installed driver can be selected.
- Per-phone opt-in to start Windows viewing/control without another Windows
  confirmation. It starts off, also requires screen-sharing permission, and is
  removed on unpair.
- Firefox Session Continuity with a same-user named pipe, bounded in-memory
  summaries, exact-profile restore, and clearing on disable/disconnect. Full form
  data stays in Firefox. Register with `scripts/register-firefox.ps1` and enable
  both integration switches.
- Bluetooth advertising recovery and native phone-audio connection controls.

## Remaining OS-specific gaps

Full parity is not claimed. These need additional Windows components:

- Creating a virtual monitor, true phone-as-primary display handoff, and physical
  panel power-off while capture stays live. Windows shares existing displays and
  can cover local displays in black. An Android extended-display request receives
  an explicit error rather than silently mirroring the primary screen.
- Linux PAM login/sudo fingerprint approval. A Windows credential-provider/Hello
  integration is not included; no Windows login policy is changed.
- Linux oFono cellular HFP audio/control while keeping the phone's normal dialer.
  Windows still uses Android's optional Unity Phone role for live call controls.
- The Linux public D-Bus API/CLI/systemd service. Windows runs as a user tray app.
- Separate high-resolution artwork updates and native Windows album artwork.

## Validation

The Windows suite has 225 checks for framing, TLS, permissions, independent links,
files, PCM, display lifecycle, scrcpy token isolation, unlock encryption and Firefox
boundaries. The real upstream viewer also passes 8 checks with synthetic H.264 in
both view-only and controlled modes. Phone scrcpy/Shizuku and Unity PCM playback
still need end-to-end physical validation.

On this Realtek-equipped Windows 11 laptop, uncached Samsung M35 service discovery,
an encrypted/authenticated RFCOMM connection, and Windows' native Bluetooth audio
connection all succeeded. No file or message was sent by those checks.
