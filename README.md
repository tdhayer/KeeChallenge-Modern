[KeeChallenge-Modern](https://github.com/tdhayer/KeeChallenge-Modern/ "KeeChallenge-Modern Documentation")
=================

YubiKey challenge-response key provider for KeePass 2.x on Windows.

Download published builds from [Releases](https://github.com/tdhayer/KeeChallenge-Modern/releases/latest). See the [2.0.9 release notes](docs/releases/v2.0.9.md) for the latest changes.

## Fork Lineage
- This repository is an independently maintained fork of the original KeeChallenge project.
- Upstream/original repository: https://github.com/brush701/keechallenge
- Full credit to the original authors and contributors is preserved in source headers, license, and project history.
- This fork focuses on continuing maintenance, modernization, and release publishing when upstream releases are unavailable.

## Changes
v3.0.0-beta.1 (pre-release; see the [release notes](docs/releases/v3.0.0-beta.1.md))
* Replaced the end-of-life Yubico native libraries with a direct Windows HID implementation. The plugin is now a single DLL; the `32bit\` and `64bit\` folders are no longer used.
* On slots that require touch, one long touch can no longer approve two challenges in a row. Failures now explain why (for example two keys connected, or a slot not configured).
* Requires KeePass 2.61 or later.
* Native calls resolve from System32 only. Database and `.xml` formats are unchanged.

v2.0.9
* Signed update-feed verification using a pinned public key.
* Stricter secret input validation, clearer error messages, and improved clearing of temporary sensitive buffers.
* Improved cancellation and retry handling during YubiKey operations.
* Automated regression coverage for plugin loading, secret parsing, cryptography, and update authenticity.
* Updated GitHub Actions dependencies. See [release notes](docs/releases/v2.0.9.md) for installation and validation details.

v2.0.8
* Updated fork attribution while preserving KeePass plugin compatibility.

v2.0.6 / v2.0.7
* Superseded due to a plugin compatibility issue; use a current supported release.

v2.0.5
* P0 hardening completed: native DLL loading trust boundary strengthened with bundled-library integrity validation and safer directory loading APIs.
* Metadata parser hardening: explicit DTD prohibition, resolver disabled, document-size limits, and stricter encrypted payload validation.
* Validation and release hygiene: full post-P0 integration/recovery regression matrix completed and local test sandbox artifacts excluded from source control.

v2.0.4
* Plugin update-check fix: corrected `UpdateUrl` endpoint to a valid raw GitHub URL.
* Plugin version feed fix: aligned `VERSION` component name with plugin `AssemblyTitle` (`KeeChallenge`) for proper matching.
* Release metadata sync: bumped `VERSION` and assembly version fields to 2.0.4.

v2.0.3
* Release readiness pass: standardized source license headers to GPLv3 wording to match repository licensing.
* Platform support clarity: `OSXGuide.md` marked legacy/unsupported and linked as historical-only guidance.
* Compliance hardening: added `THIRD_PARTY_LICENSES.md` and ensured release ZIP includes license/notice documents.
* Security/docs correction: replaced inaccurate "TOTP secret" wording with challenge-response secret terminology.
* Build docs sync: aligned .NET SDK prerequisite guidance to 8.0+.

v2.0.2
* Privacy hardening for public release: rewritten commit identity to GitHub noreply address.
* Compliance/docs update: added `THIRD_PARTY_NOTICES.md` and linked it from dependencies.
* Release metadata sync: project `VERSION` and assembly version fields aligned to 2.0.2.

v2.0
* Security hardening: constant-time secret verification, AES/SHA factory API modernization, metadata validation gates, masked secret input in all dialogs, native interop buffer zeroing and handle safety.
* Architecture: `IChallengeResponseProvider` abstraction introduced; `YubiWrapper` implements it + `IDisposable`.
* Metadata format v2: new databases write a `<version>` element; legacy v1 files are read without modification.
* Build modernized: SDK-style project targeting .NET 4.8, builds with `dotnet build`. KeePass reference is repo-relative (no machine path required).
* Improved corrupt metadata handling: corrupt encrypted payloads now fail gracefully with "Incorrect response from YubiKey" instead of surfacing padding exceptions.
* Improved onboarding UX: LT64 mismatch is auto-detected and the user is prompted to switch challenge mode.

v1.5 (legacy)
* Thanks to Robert Claypool for his numerous contributions to clean up and improve KeeChallenge.
* Migrated to Github from Sourceforge.
* Changed recovery mode to better support variable length challenges.
* MD5 Checksum: `80A7EADA1C86332B3F91B75E4E8317F0`
* SHA1 Checksum: `06C3B96ED674E5617F0DAFF5101E23EF95AFF71C`

v1.4
* Added support for variable length challenges. To use it, a new composite master key must be created.

v1.3
* Added OSX support. Thanks to Markku Roponen for figuring this out!
* Updated Yubico libraries to v1.16.2 to support Yubikey Neo firmware 3.3.0

v1.2
* Bug fixes for dynamic 32/64 bit support
* Added button for recovery mode and fixed a bug

v1.1
* Added support for OpenURL function
* Persisted slot choice
* Provide support for 32 bit systems
* Fixed null reference error on cancellation

v1.0.2
* Added support for choosing Yubikey slot via Tools->KeeChallenge Settings. Default is slot 2
* Added plugin update checking
* Don't start the 15 second countdown until the Yubikey is inserted

v1.0.1
* Updated KeeEntry.cs and YubiWrapper.cs to properly initialize and clean up the native Yubico libraries

---

## Supported Platforms
Windows only, 32-bit and 64-bit KeePass processes. The plugin uses Windows' built-in HID support and needs no native libraries. YubiKey 5 Series over USB is tested; older models with HMAC-SHA1 challenge-response are expected to work but are untested.

Linux/macOS support existed in earlier releases via Mono and a `KeeChallenge.dll.config` dllmap. That path has not been maintained in v2.0 and is not tested.
The old macOS guide was removed in 3.0; it remains available in the [2.0.9 source](https://github.com/tdhayer/KeeChallenge-Modern/blob/v2.0.9/OSXGuide.md) for historical reference.

---

## Dependencies

- **KeePass 2.61 or later** - available as an installer or portable ZIP from https://keepass.info/download.html. Automated regression reference: 2.61. Maintainer-reported portable hardware testing: 2.62 on x86 and x64 hosts.
- **No native libraries.** KeeChallenge talks to the YubiKey through Windows' own `hid.dll`. Releases up to 2.0.9 needed the end-of-life Yubico `32bit/` and `64bit/` DLL folders; current builds do not use them.
- **YubiKey OTP interface enabled.** Challenge-response uses the key's OTP USB interface (enabled by default on YubiKey 5).
- **.NET Framework 4.8** - included in Windows 10 1903+ and Windows 11. Available from https://dotnet.microsoft.com/download/dotnet-framework/net48 for older systems.

For bundled third-party component provenance and notice guidance, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).

---

## Building from Source

### Prerequisites
- [.NET SDK](https://dotnet.microsoft.com/download) (8.0 or later; tested with 10.0)
- A copy of `KeePass.exe` placed at `KeeChallenge/lib/KeePass.exe` (copy from your KeePass install or portable ZIP)

### Build

```
dotnet build KeeChallenge/src/KeeChallenge.csproj -c Release
```

Output: `KeeChallenge/src/bin/Release/net48/KeeChallenge.dll`

No manual reference editing required - the project resolves `KeePass.exe` via the repo-relative path above.

### Validation

Run the automated regression matrix from Windows PowerShell:

```powershell
powershell -NoProfile -File .\scripts\test.ps1
```

The runner rebuilds and verifies x86/x64 processes in Debug and Release. Physical YubiKey validation is covered by the [manual release test](docs/manual-release-test-hid.md).

### Update Feed Signing (Maintainers)

The `VERSION` file is signed and validated by KeePass update checking via a pinned RSA public key.
After updating any `VERSION` component line, re-sign the file before committing:

```
powershell -ExecutionPolicy Bypass -File tools/sign-version-feed.ps1 -PrivateKeyPath <path-to-private-key-xml>
```

Keep the private key outside the repository.

---

## Installation

KeeChallenge-Modern works with both the **installed** and **portable** versions of KeePass.

Installing is a single file: `KeeChallenge.dll`.

### Option A - Installed KeePass (system-wide)

1. Close KeePass completely, including from the system tray.
2. Locate your KeePass install directory (typically `C:\Program Files\KeePass Password Safe 2\`).
3. Copy `KeeChallenge.dll` into its `Plugins\` subfolder (create it if needed; administrator rights are required here).

```
KeePass Password Safe 2\
  KeePass.exe
  Plugins\
    KeeChallenge.dll
```

### Option B - Portable KeePass (recommended for testing or no admin rights)

1. Download the **KeePass Portable ZIP** from https://keepass.info/download.html and extract it to any folder (e.g. `C:\Tools\KeePass\`).
2. Copy `KeeChallenge.dll` into the `Plugins\` subfolder of that extracted folder. Create `Plugins\` if it doesn't exist.
3. Launch `KeePass.exe` directly from the extracted folder. No installation or admin rights required.

```
KeePass\           <- extracted portable ZIP, run from here
  KeePass.exe
  Plugins\
    KeeChallenge.dll
```

### Upgrading from 2.0.9 or earlier

Close KeePass, replace `KeeChallenge.dll`, and delete the old `32bit\` and `64bit\` folders beside it; KeeChallenge shows a reminder at startup while they remain. Keep only one copy of `KeeChallenge.dll` under `Plugins\`. Your databases and `.xml` files are unchanged and open with either version.

> **Note:** KeePass stores your database's `.xml` metadata file (challenge, IV, encrypted secret) in the same directory as your `.kdbx` file. Make sure that location is writable.

---

## Using

KeeChallenge-Modern uses the **HMAC-SHA1 challenge-response** functionality built into the YubiKey.

### First-time setup

1. Configure your YubiKey slot 2 for HMAC-SHA1 challenge-response with Yubico's [YubiKey Manager](https://www.yubico.com/support/download/yubikey-manager/) (`ykman otp chalresp`). The older YubiKey Personalization Tool is end-of-life. Configuring a slot overwrites whatever it held.
   - Fixed 64-byte challenge is the default and recommended setting.
  - Variable-length (LT64) is supported - tick **Variable Length Challenge?** when creating the key or using Recovery Mode if you configure it on the key.
   - Requiring a button press is strongly recommended.
2. **Copy and securely store your secret.** You will need it to recover access if you lose your YubiKey. Store it in a second safe location (printed, separate password manager, etc.).
3. When setting your KeePass master key, select **"Yubikey challenge-response"** under Key Providers.
4. Enter the secret from your YubiKey when prompted, then touch your YubiKey to verify.

### How it works

Your YubiKey secret is never stored in plain text. On each database open:
1. A stored challenge is sent to the YubiKey.
2. The HMAC-SHA1 response is used as an AES-256 key to decrypt the stored secret.
3. The decrypted secret is verified against a SHA-256 hash before use.
4. A new random challenge is generated and saved for the next open.

All state is stored in an `.xml` file alongside your `.kdbx` database file.

### Recovery mode

If the `.xml` file is lost or corrupted, or if you lose your YubiKey, use **Recovery Mode**: enter your stored secret directly to regain access. You will then be prompted to reconfigure with a YubiKey.

> **Security note:** KeeChallenge-Modern is not intended as the sole authentication factor. Physical possession of your YubiKey is sufficient to open the database if no master password is set. Always use KeeChallenge-Modern **together with a strong master password**.

---

## Common Errors

**"The following plugin is incompatible with the current KeePass version..."**
KeeChallenge 3.0 needs KeePass 2.61 or later, so update KeePass first if yours is older. Otherwise, this occurs after a KeePass update when `KeePass.exe.config` is stale. The most reliable fix is a full KeePass uninstall/reinstall. Alternatively, download the KeePass portable ZIP and copy `KeePass.exe.config` from it into your install directory.

**YubiKey not detected / "Unable to connect to YubiKey"**
- The dialog states the reason. Connect only one YubiKey at a time.
- Check that the key's OTP interface is enabled (`ykman config usb --list`).
- Try removing and reinserting the YubiKey.
- The 15-second countdown starts once the YubiKey is detected; if no key is found within that window, use Recovery Mode or retry.

**Build error: "Could not locate the assembly KeePass"**
Place a copy of `KeePass.exe` at `KeeChallenge/lib/KeePass.exe` relative to the repository root. The project uses this repo-relative path - no system install path is hardcoded.
