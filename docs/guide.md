# Unity Windows guide

[Unity's documentation hub](https://github.com/MukhilDharan5/Unity) defines Core, Basic and Advanced; this build combines those tiers. The [parity audit](parity.md) identifies Windows differences.

## Install and pair

Build with `scripts/build.ps1 -Publish -SelfContained`, then install with `scripts/install.ps1 -Launch`. The account-local installer verifies files with SHA-256 and creates Start menu/Desktop shortcuts and an Installed apps entry. Administrator access is unnecessary. The executable, windows and tray use Unity Linux's icon. Pairings stay in `%LOCALAPPDATA%/UnityWindows` across upgrades/uninstall.

In Unity Settings, copy the address, port and complete fingerprint. Enter them in Android's computer settings. Open **Discover** on Windows for a 90-second pairing window, connect Android and approve its identity. Pair Linux and Windows independently. Bond Bluetooth in the OS before using both transports. Permit the app on the appropriate private Windows Firewall network when prompted.

## Files and photos

Choose or drop local files to populate **Files → Send to device**, including while disconnected. Choose the destination phone, then click **Send selected files**. Failures retain unsent files for deliberate retry. Changing the destination during a batch stops remaining sends. Each file has a 64 MiB cap and stays on its original authenticated connection.

In Photos, click a photo to open its original in a small viewer. **Actual size** displays it at full resolution. Closing the viewer releases the image from Unity, and viewing leaves no file in Received. Drag the thumbnail to File Explorer or another app that accepts Windows virtual files. The drag starts immediately, and Unity downloads and verifies the original when the destination requests it after release. For destinations that accept only existing paths, use **Copy original file** and paste it. **Download original** and **Copy original file** save verified files in Received.

## Media and audio

Media lists native Windows and phone players separately. Controls target that session; seeks carry its track. Negotiated covers have a 1024-pixel/192 KiB budget and SHA-256 identity; gallery previews keep their smaller bounds. Slow native thumbnails do not block metadata.

Enabled phone sessions appear in Windows Now Playing without playing/capturing local audio. Its controls target that phone session. Disconnect/revocation removes those native players; they are excluded from Windows-native discovery.

**Play on phone** and **Play phone on Windows** start separate consented PCM streams. Select Automatic, Wi-Fi stereo or Bluetooth mono first. WASAPI mirrors Windows output without silencing it or creating a virtual device. Phone apps may forbid capture. Native Bluetooth phone audio is a separate A2DP receiver; cellular HFP audio is unavailable.

Under **Phone media output**, Refresh outputs, choose a route, then click **Use output**. Opening, receiving a snapshot or changing the picker does not request a route change. Shizuku authorization and Android routing support are required; call audio uses separate routes.

## Remote control and background use

Use scrcpy after enabling Android/Shizuku access. Saved PIN/password unlock is DPAPI-encrypted per paired phone. Windows sharing selects an already connected display and asks locally unless its per-phone unattended grant is enabled. Blank-screen mode covers local displays while capture stays live; it does not power panels off. Ctrl+Alt+Shift+U restores the display.

Closing Unity keeps the tray host running. Its menu provides pairing, files, find phone, scrcpy, media, connectivity and settings. **Start when I sign in** is optional and installation leaves it off. Quit stops the host. [Local automation](local-api.md) requires its own opt-in.

Launch **Unity Phone** or **Unity Messages** from the Start menu (portable: `UnityPhone.exe` / `UnityMessages.exe`). The Unity shell has no Calls or Messages tab. Android permissions, carrier delivery, emergency calling and OEM restrictions still apply. See [communication apps](communications.md) for the dedicated clients and their remaining audio limits.
