# Bluetooth on Windows 11

Pair the phone and laptop in system Bluetooth settings. In Android Unity, save
Windows separately from Linux with its own TLS fingerprint and credential. Choose
the laptop's bonded Bluetooth entry and **Bluetooth + Wi-Fi / LAN**. A dual-boot
laptop uses the same hardware Bluetooth address; Unity distinguishes operating
systems by their certificate fingerprints.

Pairing saves a bond. The phone may show paired rather than continuously connected
until a profile is opened. Unity's RFCOMM connection and Windows' native phone-audio
receiver are active profiles. Use **Connectivity → Windows Bluetooth phone
connection → Connect phone audio** to open the native receiver. It can play phone
media through Windows and works without the Android app. Disconnect audio releases
that profile.

Unity re-advertises its three RFCOMM services after radio changes and retries failed
startup every 15 seconds. Android reconnects each computer/transport independently.
Changing radio state preserves pairings. Wi-Fi failure preserves Bluetooth.

The laptop's Realtek adapter and Windows Bluetooth services reported healthy. Its
Samsung M35 passed uncached service discovery, an authenticated/encrypted Object
Push connection (no file or OBEX request sent), and native Bluetooth audio. Its
Windows bond was valid during these tests; no bond reset or driver replacement
was needed.

If connections fail specifically after switching OS, the two OS bond keys can
differ despite both showing “paired.” That is separate from Unity's app pairing.
Avoid resetting all devices to diagnose one link. See
[Microsoft troubleshooting](https://support.microsoft.com/en-us/windows/hardware/bluetooth/troubleshoot-bluetooth-not-connecting-in-windows)
and [Windows' native Bluetooth audio API](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback).
