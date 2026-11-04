# Unity Windows: repository scope

Part of [Unity](https://github.com/MukhilDharan5/Unity). [Core](https://github.com/MukhilDharan5/Unity/blob/main/docs/core.md), [Basic](https://github.com/MukhilDharan5/Unity/blob/main/docs/basic.md) and [Advanced](https://github.com/MukhilDharan5/Unity/blob/main/docs/advanced.md) describe feature boundaries, not additional repositories.

## Ownership

The .NET solution, generic session host, Windows platform adapters, WinUI app, native browser host, packaging and tests live here.

Core comprises generic protocol, identity, connection and routing behavior. The existing `Unity.Core` project also contains feature orchestration. Everyday companion features are Basic. Capture/input, saved unlocking, display changes, experimental audio and detailed local collection are Advanced.

## Independent development

Build/publish with `scripts/build.ps1` from this repository. The project license and scrcpy third-party license are local. No parent LICENSE or Android tree is required for publishing. The optional Kotlin/Android interoperability test in `scripts/test.ps1` expects an adjacent `Unity_Android` checkout. The Firefox browser extension belongs to [Unity Continuity Companion](https://github.com/MukhilDharan5/Unity_Continuity_Companion), under `firefox-session-continuity/`.

The repository split preserves the current implementation and work in progress. It does not create tier-specific packages, enforce privilege isolation, change Android package identities/signers, or establish new physical-device/security validation. Keep protocol and IPC changes coordinated with the other affected repositories.

## Related repositories

| Repository | Purpose |
| --- | --- |
| [Unity](https://github.com/MukhilDharan5/Unity) | Documentation and tier definitions |
| [Unity Linux](https://github.com/MukhilDharan5/Unity_Linux) | Linux communication and platform app |
| [Unity Windows](https://github.com/MukhilDharan5/Unity_Windows) | Windows communication and platform app |
| [Unity Android](https://github.com/MukhilDharan5/Unity_Android) | Android connectivity companion |
| [Unity Phone](https://github.com/MukhilDharan5/Unity_Phone) | Android and Linux Phone apps |
| [Unity Messages](https://github.com/MukhilDharan5/Unity_Messages) | Android and Linux SMS apps |
| [Unity Continuity Companion](https://github.com/MukhilDharan5/Unity_Continuity_Companion) | Firefox extension and browser continuity |
