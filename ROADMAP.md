# KeeChallenge-Modern Roadmap

Detailed design, decisions and test evidence are in the [provider and storage migration plan](docs/plans/native-yubikey-and-kdbx-migration.md).

## Now: 3.0

Replace the end-of-life Yubico native libraries with a direct Windows HID implementation. Database and `.xml` formats do not change.

- [x] Implementation and automated tests
- [x] Hardware testing with a YubiKey 5 Series NFC, Slot 2, on 64-bit and 32-bit KeePass
- [ ] Public beta, with results from older YubiKey models
- [ ] Two connected YubiKeys and Slot 1 on real hardware
- [ ] General release

After the general release, 2.x receives security fixes only, for six months.

## Next: metadata inside the database

Store KeeChallenge's metadata in the KDBX 4 file itself, so a database no longer depends on a separate `.xml` file. This ships in its own release after 3.0, and the `.xml` file keeps being written during the transition.

## Ongoing

- Keep GitHub Actions and the KeePass reference current.
- Retest with each new KeePass release.

## Not planned

- Linux, macOS, ARM64 or NFC support
- KeePass versions before 2.61

## Release rules

- Never move or reuse a published tag.
- Betas use tags like `v3.0.0-beta.1`. `VERSION` changes only with a general release, because it notifies every user.
- `scripts/verify-release.ps1` checks that the tag, plugin versions and release notes agree.
