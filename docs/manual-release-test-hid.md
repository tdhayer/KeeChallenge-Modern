# Manual Release Test - Direct HID Provider (3.0 candidate)

Status: maintainer reported all tests passed on 64-bit KeePass on 2026-12-17, except H4 (two YubiKeys), which is still pending. A 32-bit subset also passed. Local candidate only; nothing published.

## Maintainer-reported run - 2026-12-17

- Candidate supplied for the run: `KeeChallenge.dll`, SHA-256 `8244c64d3cd3c6b6822832d9f14cc402199568e4d47b8c131341c8d916255659`.
- Reported in chat: every test performed and passed, except H4, which was not run and is deferred to a later date. No failures reported.
- Environment: KeePass 2.62 portable (reported as "2.6.2"), 64-bit process confirmed in Task Manager; YubiKey 5 Series NFC, firmware 5.7.1; Slot 2.
- The maintainer confirmed running all the tests, including new database creation.
- 32-bit run, same DLL: the maintainer reported S2, S3, H1, H5 and H7 all passed on KeePass 2.61.1 forced to 32-bit (CLR 32-bit flag set on a test copy). S1 was observed by the assistant: 32-bit process confirmed, plugin settings menu present. Whether H1 covered both LT64 modes on 32-bit was not stated.
- Not covered: Slot 1; remaining x86 cells. Windows version not reported.

- Follow-up build with the KeePass version check (SHA-256 `922b04647bbf9097784241898474153780e4ff45aa2875b318f48947b271794b`): the maintainer reported the 2.62 smoke test fine. On KeePass 2.60, KeePass itself refused the plugin with a "cannot load" error, as intended. The full matrix was not repeated on this build.

These are maintainer-reported results, not assistant-observed. The x64 cells below record the overall "all passed" report; results were not given case by case.

This replaces the native-DLL cases of [manual-release-test.md](manual-release-test.md) (the 2.0.9 record, kept as evidence). Cases N1 and N2 there (renamed or modified native DLL) no longer apply: the plugin loads no bundled native code.

## Safe setup

1. Use a disposable portable KeePass 2.61 or later and copies of a database and its `.xml`, never the production vault. Back up the pair before each case; unlocking rotates the challenge.
2. Install **only** `KeeChallenge.dll` under `Plugins\`. For case U1, put the old 2.0.9 `32bit\` and `64bit\` folders back temporarily.
3. Keep secrets and passwords out of screenshots and notes.
4. Confirm process bitness in Task Manager; run every case on both x86 and x64 KeePass.

Candidate DLL SHA-256: ____________________

KeePass version / Windows version: ____________________

YubiKey model / firmware / slot / LT64 mode (no secrets): ____________________

## A. Smoke test and upgrade

| ID | Action | Expected result | x86 | x64 |
|---|---|---|---|---|
| S1 | Start KeePass, open Tools > Plugins. | KeeChallenge listed, no load warning. | Pass | Pass |
| S2 | Unlock an existing database created by 2.0.9. | Unlock after touch; no format change needed. | Pass | Pass |
| S3 | Lock and unlock, then restart KeePass and unlock. | Both succeed. | Pass | Pass |
| U1 | Start with the old `32bit\`/`64bit\` folders beside the DLL. | One informational message listing the folders; plugin still works. Delete them; the message stops. | Pending | Pass |
| U2 | Open a database rotated by the new build with 2.0.9 again (rollback). | Unlocks: sidecar format unchanged. | Pending | Pass |

## B. Device behavior

| ID | Action | Expected result | x86 | x64 |
|---|---|---|---|---|
| H1 | New disposable database, LT64 off and on, each matching the key's mode. | Create, save, close, reopen succeed. | Pass | Pass |
| H2 | Wrong key, or a slot not configured for challenge-response. | No unlock; message says the key rejected the challenge. | Pending | Pass |
| H3 | No key inserted; unlock; then cancel / insert and Retry / Recovery. | Prompt shows "No YubiKey was found..."; each choice behaves as labeled. | Pending | Pass |
| H4 | Two YubiKeys inserted; unlock. | Prompt says more than one is connected; removing one and Retry works. | Pending | Pending |
| H5 | Abort before touching, then retry at once with touch. | Abort returns immediately; retry asks for a fresh touch and succeeds. | Pass | Pass |
| H6 | Do not touch; let the countdown expire; retry. | Clean timeout; retry succeeds. | Pending | Pass |
| H7 | Unlock, then immediately lock and unlock again without lifting the finger quickly. | Second unlock waits about 2 s, then requires its own touch. It never succeeds without a touch. | Pass | Pass |
| H8 | Pull the key out while the dialog waits for touch. | Clear communication error; no hang or crash; reinsert and retry works. | Pending | Pass |
| H9 | Enable "Enter master key on secure desktop" in KeePass options; unlock. | Works the same on the secure desktop. | Pending | Pass |
| H10 | Recovery Mode with the known secret; then normal unlock. | Both succeed. | Pending | Pass |
| H11 | Optional: install other plugins (for example KeePassRPC, KPXC browser plugins); unlock. | No interference either way. | Pending | Pass |
| H12 | Optional: YubiKey Manager or Yubico Authenticator open at the same time. | Unlock still works, or a clear "could not be opened" message and Retry works after closing it. | Pending | Pass |

## C. Validation and metadata (unchanged from 2.0.9)

Run cases V1-V6 and N3 from [manual-release-test.md](manual-release-test.md).

## D. Automated gates

- [ ] `powershell -NoProfile -File .\scripts\test.ps1`: x86/x64 Debug/Release all PASS.
- [ ] Release ZIP contains exactly `KeeChallenge.dll`, the release notes, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `THIRD_PARTY_LICENSES.md` (enforced by `release.yml`).
- [ ] Remote CI on a pushed branch, only after the maintainer approves pushing.

## Results

Tester / date: repository maintainer / 2026-12-17 (reported in chat).

Failures and retests: none reported. Outstanding: H4 (two YubiKeys); x86 cells still marked Pending.
