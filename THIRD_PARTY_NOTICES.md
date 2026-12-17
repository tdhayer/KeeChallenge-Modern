# Third-Party Notices

This repository and its release artifacts include third-party software components.
See `THIRD_PARTY_LICENSES.md` for explicit attribution and licensing references tied to bundled components.

## Included Third-Party Components

### 1) KeePass Reference Assembly

- Component: KeePass
- Upstream project: https://keepass.info/
- Upstream source: https://sourceforge.net/p/keepass/code/HEAD/tree/
- Bundled path in this repository: KeeChallenge/lib/KeePass.exe
- Observed file version in this repository: 2.61.0.0
- Purpose in this repository: compile-time reference for the plugin project and compatibility with KeePass 2.x

Licensing and notices:
- KeePass is distributed by its upstream author under its own license terms.
- Attribution details and license references for the bundled copy are recorded in `THIRD_PARTY_LICENSES.md`.

### 2) Yubico OTP HID protocol reference (no bundled code or binaries)

- Component: yubikey-manager (Yubico AB), used as the protocol reference only
- Upstream project: https://github.com/Yubico/yubikey-manager
- Reference files: `yubikit/core/otp.py` (published API documentation copy, BSD-2-Clause header, Copyright (c) 2020 Yubico AB) and `crates/yubikit/src/platform/hidapi.rs` (Apache-2.0, Copyright 2026 Yubico AB); repository license Apache-2.0
- Used by: `KeeChallenge/src/OtpHidProtocol.cs` and `KeeChallenge/src/HidOtpProvider.cs`, which implement the YubiKey OTP HID challenge-response transport following those sources
- Purpose: YubiKey HMAC-SHA1 challenge-response through Windows' own `hid.dll`, without bundled native libraries

No Yubico source files or binaries are redistributed. Attribution is given because the protocol constants and framing follow the reference implementation.

### Retired: Yubico native challenge-response libraries

Releases up to 2.0.9 bundled the end-of-life yubikey-personalization libraries (`libykpers-1-1.dll`, `libyubikey-0.dll`, `libjson-0.dll`, `libjson-c-2.dll`) in `32bit/` and `64bit/` folders. They are no longer part of this repository or its releases. Their notices remain available in the 2.0.9 release artifacts.

## Maintainer Update Checklist

When updating any bundled third-party binary:

1. Record upstream source URL and release identifier.
2. Verify applicable license terms for each binary.
3. Update this file with new version/provenance details.
4. Ensure required license/notice texts are included in releases if required by upstream terms.
5. Confirm release notes mention the dependency update.

## Attribution Scope

This file documents third-party components bundled directly in this repository.
It does not replace or override any upstream license terms.
