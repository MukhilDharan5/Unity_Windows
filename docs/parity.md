# Feature parity with Unity Linux

Unity for Windows (**1.6.0**, WPF default build) reaches feature parity across the Unity v1 wire protocol, companion apps, automation CLI/API, virtual devices, continuity, health/wellbeing, and security architecture while respecting Windows OS boundaries.

## Protocol and feature comparison

| Feature | Windows 1.6.0 behavior |
| --- | --- |
| Connection recovery (`_connection`) | Durable `connection-metadata.json` snapshots, monotonic revision, `ack` tracking, `network_changed` + `phone_update` confirmation, TLS fingerprint history up to 32 keys, 5-second NIC/BT monitor retiring dropped LAN links, CGNAT `100.64.0.0/10` + active subnet discovery |
| File transfers (`files`) | Unlimited file sizes, SHA-256 verification, 48 KiB LAN / 8 KiB Bluetooth chunking, no artificial 120s total transfer timeout, explicit file selection and retry |
| Gallery (`photos`) | Offset pagination (`Load more`), temporary disk-backed preview/video staging (`gallery-temporary`), WPF video viewer with cleanup, `metadata` inspection dialog, temporary clipboard copy, virtual drag-and-drop |
| Phone Apps & scrcpy (`apps`, `scrcpy`) | App launcher grid with cached 64×64 PNG icons, Android Desktop & Samsung DeX virtual display modes, `--flex-display` resizable windows, `--turn-screen-off`, multi-window session tracking, Start Menu shortcut pinning (`unityctl phone-app`) |
| Connected Devices (`peripherals`) | Bidirectional v2 peripherals: Windows Bluetooth + USB camera/storage + wired audio enumeration, Bluetooth scan/connect/headset mode, per-phone `BluetoothControlEnabled`, phone Bluetooth scan/connect/headset profile actions (`Media`, `Calls`, `LE Audio`) |
| App Continuity (`continuity`) | Tracks active foreground Windows app (plus Firefox active tab URL) across screen lock; displays interactive `"Continue ...?"` Windows toast with app/URL resolution and 60s TTL |
| Notifications & OTP | Interactive WinRT Toast notifications (HKCU AUMID with tray balloon fallback), regex OTP verification code extraction & local auto-copy without clipboard sync echo, remote removal sync (`removed: true`), `sms_id` dedup, pre-connect snapshot suppression, Open app & exact receipts |
| Phone Camera & Mic (`camera`, `microphone`) | LAN `input_hello` side channel + MSVC C++ COM DirectShow capture DLL (`UnityVirtualDevices.dll`) registered per-user in HKCU (`Unity Phone Camera`, `Unity Phone Microphone`) + optional WASAPI/VB-Cable monitor and UI preview/level meter |
| Health & WellBeing (`health`, `wellbeing`) | Persistent Windows daily foreground usage tracker (`wellbeing/*.json`), exact interval deduplication against phone intervals, `wellbeing/summary` sync, and Unity Health metrics/records page |
| Audio routing (`audio`) | Selectable `Automatic`, `Wi-Fi / LAN` (48 kHz stereo PCM), or `Bluetooth` (16 kHz mono PCM) in both directions + native Windows A2DP receiver |
| Screen sharing (`screen`) | Bidirectional JPEG capture, connected-display selection, explicit consent/per-phone unattended policy, screen input control, blank laptop display cover with hotkey `Ctrl+Alt+Shift+U` recovery |
| Media & Volume (`media`, `desktop_media`, `sound`) | Bidirectional players, 1024 px artwork pipeline, Windows SMTC Now Playing integration, phone `media_output` routing |
| Shell scripts (`shell`) | Bounded custom script execution (`<= 8192` chars, `1..120s`, `app`/`shizuku`), cancellation, UI console & `unityctl` support |
| Hotspot recovery (`hotspot_prompt`) | Monitors Windows internet connectivity loss and prompts over Bluetooth to enable phone hotspot (`samsung_routines / hotspot_on`) |
| Phone Authentication (`authentication`) | ECDSA P-256 (`unity-pam-enroll-v1` / `unity-pam-v1`) verification across `ConnectionMetadata` rotated pins, DPAPI credential storage, Settings UI & `unityctl auth-*` |
| Local API, AppBus & CLI | Opt-in same-user named pipe API with separate state, control, and `AppBus` grants (16 KiB / 16 inbox / 64 pending calls), complete `unityctl` subcommands |
| Phone & Messages apps | Standalone `UnityPhone.exe` and `UnityMessages.exe` WPF windows, drafts/SMS/contacts/call controls over Unity TLS |

## Windows OS boundaries (not faked or bypassed)

- **Virtual Camera & Microphone drivers**: `UnityVirtualDevices.dll` registers standard user-mode **DirectShow** capture filters under `HKCU\Software\Classes` (zero admin/WDK signing required), and phone mic audio can also route into any installed WASAPI virtual audio cable (e.g., VB-Cable). Kernel-mode WDK `.sys` AVStream drivers (required by UWP Frame Server Camera or system-wide default WASAPI capture endpoints) are not bundled.
- **Cellular HFP on unpackaged desktop**: Microsoft restricts `PhoneCallManager.RequestStoreAsync()` to packaged OEM/system capabilities and Windows 10 19044 lacks `CallsPhoneContract` v6 `AudioRoutingStatus`; Unity Phone uses Android's phone bridge for call control and Contacts/Calls UI rather than Linux oFono cellular HFP.
- **Extended virtual monitor**: Requires a third-party Windows virtual display driver installed separately; Unity discovers any active virtual monitor automatically in Display targets.
- **Windows Logon Credential Provider**: Phone P-256 fingerprint authentication is verified cleanly inside Unity and `unityctl auth-verify`; Unity does not modify HKLM Windows login security providers without an explicit system installer.
