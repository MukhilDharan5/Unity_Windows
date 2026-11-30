# Windows 10 support

Unity 1.2 targets Windows 10 build 19041 or later and Windows 11, x64. The 13 November 2026 checks ran on Windows 10 build 19044 with the project-local .NET SDK 10.0.404. Self-contained installation includes the .NET runtime and Windows App SDK; it does not require a system-wide SDK.

Windows 10 Schannel does not implement TLS 1.3. Lowering the minimum OS alone would leave phone connections broken. Unity instead uses pinned [Bouncy Castle Cryptography 2.7.0](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0) on Windows 10. Windows 11 retains Schannel. See Microsoft's [Schannel protocol support](https://learn.microsoft.com/windows/win32/secauthn/protocols-in-tls-ssl--schannel-ssp-).

Both paths accept only TLS 1.3 and present the existing DPAPI-protected certificate. Android still verifies its full SHA-256 fingerprint and proves the pairing secret. LAN, Bluetooth control, scrcpy, PCM and screen streams all use this transport factory. Upgrading preserves the certificate and phone trust. There is no TLS 1.2 or plaintext fallback.

The managed adapter uses Bouncy Castle's nonblocking API with async I/O, a bounded four-block plaintext queue, a bounded ordered ciphertext queue, serialized protocol access, 16 KiB writes and cancellation that closes the original transport. It does not change system ciphers or Schannel registry settings. The private key is used in process memory for the managed handshake; the persisted identity remains DPAPI CurrentUser protected. The library license ships in `third-party/BouncyCastle`.

`scripts/test.ps1` exercises actual TLS 1.3 sockets on Windows 10. `-PythonInterop` uses an independent Python/OpenSSL client to verify the certificate, HMAC proof, multi-record Unicode traffic and TLS 1.2 rejection. It requires Python with TLS 1.3 support. This does not replace physical Android/Bluetooth testing or a cryptographic audit.

Build with `scripts/build.ps1 -Publish -SelfContained`, then run `scripts/install.ps1 -Launch`. Scripts prefer `.tools/sdk/dotnet.exe` when present, otherwise the installed .NET 10 SDK. `NuGet.Config` explicitly selects nuget.org. If PowerShell blocks scripts, invoke a single script with `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1 -Publish -SelfContained`; this does not change machine execution policy.
