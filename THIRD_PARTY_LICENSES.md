# Third-Party Attribution and Licensing References

This file records attribution details and license references for third-party components bundled in this repository.

## 1) KeePass Reference Assembly

- Component: KeePass
- Bundled file: `KeeChallenge/lib/KeePass.exe`
- Observed version: `2.61.0.0`
- Observed company metadata: `Dominik Reichl`
- Observed copyright metadata: `Copyright © 2003-2026 Dominik Reichl`
- Upstream project: https://keepass.info/
- Upstream source: https://sourceforge.net/p/keepass/code/HEAD/tree/
- License reference (authoritative): https://keepass.info/help/base/license.html

Notes:
- The bundled `KeePass.exe` is used as a compile-time reference for the plugin project.
- Upstream license terms govern this component.

## 2) Yubico OTP HID protocol reference

- Component: yubikey-manager (protocol reference only; nothing redistributed)
- Upstream project: https://github.com/Yubico/yubikey-manager
- Repository license: Apache License 2.0 (https://github.com/Yubico/yubikey-manager/blob/main/LICENSE)
- `crates/yubikit/src/platform/hidapi.rs`: Apache License 2.0, Copyright 2026 Yubico AB
- `yubikit/core/otp.py`, as published in Yubico's API documentation (https://developers.yubico.com/yubikey-manager/API_Documentation/_modules/yubikit/core/otp.html): BSD-2-Clause header, Copyright (c) 2020 Yubico AB

Notes:
- KeeChallenge's HID transport (`OtpHidProtocol.cs`, `HidOtpProvider.cs`) is an independent C# implementation that follows the protocol constants and framing of these sources. Both licenses are compatible with this project's GPL-3.0-or-later license.

## Distribution Policy

For every public release artifact, include at minimum:

1. `LICENSE`
2. `THIRD_PARTY_NOTICES.md`
3. `THIRD_PARTY_LICENSES.md`

When updating bundled third-party binaries, verify upstream license requirements and update this file together with `THIRD_PARTY_NOTICES.md`.
