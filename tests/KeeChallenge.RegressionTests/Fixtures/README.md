# Golden compatibility fixtures

These files are a compatibility contract. Every KeeChallenge build must unlock every
database here through KeePass's own key-provider path. **Do not regenerate them** to make
a failing test pass; a failure means the build would lock out existing users.

The secrets below are **test values only**. They protect nothing.

| Fixture | Sidecar format | LT64 | Master password | Secret (hex) |
|---|---|---|---|---|
| `v2.0.9-lt64-off` | 2.0.9 | off | none | `00112233445566778899AABBCCDDEEFF00112233` |
| `v2.0.9-lt64-on` | 2.0.9 | on | none | `0123456789ABCDEF0123456789ABCDEF01234567` |
| `v2.0.9-lt64-off-with-password` | 2.0.9 | off | `fixture-master-pw` | `F0E1D2C3B4A5968778695A4B3C2D1E0FF0E1D2C3` |
| `v1.5-format-lt64-on` | 1.5 (no `<version>`) | on | none | `DEADBEEFCAFEBABE0011223344556677DEADBEEF` |
| `v1.0-format` | pre-1.5 (no `<version>`, no `<lt64>`) | off | none | `13579BDF2468ACE013579BDF2468ACE013579BDF` |

Each database contains one entry titled `Fixture <name>`.

## Provenance

- Generated 2026-12-16 by `generate-fixtures.ps1` against the unmodified KeeChallenge
  2.0.9 build (commit `7ed4eb4`) and KeePass 2.61.
- Sidecars were written by the plugin's own `EncryptAndSave`, so they are exactly what
  2.0.9 writes apart from the random challenge and IV.
- The 1.x-format sidecars are 2.0.9 sidecars with the elements removed that 1.x did not
  write. The 1.5 writer (tag `1.5`) is otherwise identical. They were **not** produced by
  a 1.x binary; a sidecar from a real 1.x installation would be a stronger fixture.
- Databases are KDBX 4.0 with KeePass 2.61 defaults. The composite key is the one KeePass
  builds for a key provider. The tests open them through `KeyUtil.CreateKey`, which
  confirms this.

## Not yet covered

- A KDBX 3.1 database (needed before Workstream B).
- A sidecar from a real 1.x installation.
