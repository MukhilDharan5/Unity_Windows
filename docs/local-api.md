# Windows local automation

`unityctl.exe` installs beside Unity.exe. Keep Unity running and enable **Settings → Local automation API**. This grants same-Windows-user programs access to device status and snapshots. **Allow local automation controls** separately grants phone commands and file sending. Both start off. Disabling access blocks subsequent requests and persists across restart. Control applies to programs running as that Windows user; there is no per-application approval list.

```powershell
./unityctl.exe status
./unityctl.exe devices
./unityctl.exe snapshot DEVICE_ID
./unityctl.exe snapshot DEVICE_ID media
./unityctl.exe run DEVICE_ID find ring
./unityctl.exe run DEVICE_ID media pause '{"session":"PHONE_SESSION_ID"}'
./unityctl.exe send DEVICE_ID C:\Users\you\Documents\example.pdf
./unityctl.exe run DEVICE_ID scrcpy start '{"control":true}'
./unityctl.exe run DEVICE_ID scrcpy stop
./unityctl.exe run DEVICE_ID unlock unlock
```

Unlock reads the phone's locally saved DPAPI credential; do not put it in shell arguments. Screen/audio starts use the app's stream orchestration. Windows screen sharing retains local approval or its separate per-phone unattended permission. Feature opt-ins and Android permissions still apply. Interrupted operations are never replayed on a replacement connection.

Use `--state-dir PATH` with Unity and unityctl for an isolated instance. The pipe name derives from that absolute path. Requests are big-endian length-prefixed UTF-8 JSON, bounded by the 512 KiB wire-frame limit. One request is allowed per connection, with `PipeOptions.CurrentUserOnly`. There is no TCP endpoint. Concurrent clients and operation time are bounded.

Requests contain `version:1` and `method` (`status`, `devices`, `snapshot`, `run`, `send`). Snapshot takes `device` and optionally `feature`; binary media covers are omitted, leaving their content IDs. Use a feature filter for large states. Run adds `feature`, `action`, `data`; send adds an absolute `path`. Responses have `version:1`, `ok` and either `data` or `error`. Unknown versions/methods and pairing-approval attempts are rejected. Private keys and pairing/unlock secrets are never returned.

This is a Windows automation API, not the Linux D-Bus ABI. Unity remains a tray host; Quit closes its connections and API. The CLI does not install a service, alter startup, or grant itself control.
