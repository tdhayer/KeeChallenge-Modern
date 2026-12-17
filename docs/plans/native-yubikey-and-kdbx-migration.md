# YubiKey provider and KDBX metadata migration plan

**Status:** design reviewed 2026-12-16; Workstream B design resolved; all decisions recorded in [Decisions](#decisions); phase 1 in progress (see [Progress](#progress))  
**Scope:** replace the end-of-life YubiKey Personalization dependency and move KeeChallenge metadata from a sidecar XML file into KDBX 4 databases.

## Goals

- Replace dependence on the end-of-life `ykpers` / `libyubikey` native library family with a supported route to YubiKey HMAC-SHA1 challenge-response.
- Preserve existing KeeChallenge databases, recovery behavior, cancellation, and x86/x64 support.
- Store KeeChallenge metadata with supported KDBX 4 databases so it follows the database when moved or synchronized.
- Provide a safe migration and downgrade path; do not strand users whose database is opened by an older plugin or another KeePass-compatible application.
- Keep each release buildable, testable, and reversible until the new paths are proven on real hardware and representative KeePass clients.
- Do not weaken any existing security property. Where a change would, it is listed as an explicit decision rather than made implicitly.

## Guiding rules

These apply to both workstreams and override convenience.

1. **Fail closed.** Malformed, oversized, unknown-version, or inconsistent metadata is rejected and routed to an explicit recovery path. It is never partially used.
2. **No metadata write before a confirmed outcome.** Nothing on disk is changed during `GetKey`. Writes are staged in memory and committed only after KeePass confirms the open or save succeeded.
3. **Never overwrite a possibly-good copy with an unconfirmed one.** When two copies disagree, neither is modified until one has been proven by a successful open.
4. **One lockout-capable change per release.** The provider swap and the storage change ship in separate releases.
5. **No private KeePass APIs.** No reflection into non-public members; they change without notice.
6. **The plaintext secret never outlives `GetKey`.** Anything needed later is derived and encrypted inside `GetKey`, and only the encrypted form is retained.

## Current implementation

- The plugin targets .NET Framework 4.8 and references KeePass through `KeeChallenge/lib/KeePass.exe` (2.61).
- `YubiWrapper` calls the bundled Windows libraries `libykpers-1-1.dll`, `libyubikey-0.dll`, and JSON dependencies. The plugin pins their SHA-256 hashes at runtime and controls native DLL loading.
- `IChallengeResponseProvider` exists, but it is not yet a usable seam: `KeyEntry.cs:162` constructs `new YubiWrapper()` directly, and `YubiSlot` and `yubiRespLen` are defined in `YubiWrapper.cs` and referenced from `KeeChallenge.cs` and `KeyEntry.cs`.
- Challenge, encrypted secret, IV, verification hash, and the `lt64` setting are stored beside the `.kdbx` in an XML sidecar. The YubiKey slot is a global user setting.
- **Every successful unlock rotates the challenge** and rewrites the sidecar inside `GetKey` (`KeeChallenge.cs:501`), before KeePass has confirmed the database opened.
- **A master-key change writes the sidecar immediately** (`KeeChallenge.cs:442`), before the database itself is saved. If the save is abandoned, the sidecar and database disagree.
- **A failed sidecar write blocks unlock** even though the secret was decrypted correctly (`KeeChallenge.cs:501-508`). Read-only locations cannot be opened.
- The path match is case-sensitive: a file named `.KDBX` is rejected (`KeeChallenge.cs:91`).
- The regression suite is a reflection-driven console app covering parsing, HMAC modes, decryption, the update feed, and plugin loading. It has no database-level tests.

## Verified facts (KeePass 2.61)

Established by a headless script against the bundled `KeePass.exe` on 2026-12-16. KeePass 2.61 is the support baseline; re-verify on each newer KeePass release before shipping.

| Question | Finding |
|---|---|
| Can the provider read `PublicCustomData` during `GetKey`? | Not through a public API. `KeyProviderQueryContext` exposes only `DatabaseIOInfo`, `DatabasePath`, `CreatingNewKey`, and `IsOnSecureDesktop`. `KdbxFile.HeaderOnly` and `LoadHeader` are non-public. |
| Is there a public decoder for the field's payload? | Yes: `VariantDictionary.Deserialize(byte[])` and `Serialize` are public. |
| Where is the field stored? | In the plaintext outer header; the payload was found unencrypted at a fixed offset. |
| When is header tampering detected? | Only at open, after `GetKey` has returned ("The file header is corrupted"). The plugin always consumes the metadata before it is authenticated. |
| Does adding the field change the file version? | No. 2.61 writes a new AES-KDF/AES database with no custom data as KDBX 4.0 already. |
| Does the field survive open and plain save? | Yes. `Modified` is false after a save. |
| Which hooks exist? | `FileCreated`, `FileOpened`, `FileSavingPre`, `FileSaving` (`Database`, `SaveAs`, `Copy`, `Cancel`), `FileSaved` (`Success`, `Database`), `FileClosed`, `MasterKeyChanged` (`Database`). |
| What does Synchronize do to the field? | `MergeIn` with `Synchronize` or `OverwriteExisting` **replaced the target's value with the source's**. `KeepExisting` and `CreateNewUuids` kept the target's. |
| Can the plugin recover the secret later from KeePass? | No. `KcpCustomKey` holds the provider output, hashed unless `DirectKey` is set. Do not set `DirectKey`. |

Still to verify: opening and saving a real KDBX 3.1 file.

## Threat model

State these in `SECURITY.md` when Workstream B ships.

- **Metadata is public and unauthenticated at the time it is used.** This is true of the sidecar today and remains true in the header. KeePass's header hash and HMAC are checked only after the provider returns. The plugin must therefore treat every field as attacker-controlled input.
- **What an attacker with write access to the file can do:** deny service (corrupt or swap metadata), and cause the YubiKey to answer an attacker-chosen challenge. They cannot read the response, and a wrong response fails the verification check. They cannot obtain the secret without the YubiKey or the recovery secret.
- **What an attacker with read access gets:** the encrypted secret, IV, challenge, and `SHA-256(secret)`. The secret is a 20-byte value enforced by `SecretInputParser`; the verifier is safe only while that secret is random. An authenticated record format is deferred to a later schema version (decision 4).
- **The plaintext secret** exists only inside `GetKey` and the recovery and creation dialogs, and is cleared on every path.
- **Out of scope:** malware in the KeePass process, a compromised YubiKey, and an attacker who holds both the file and the recovery secret.

## Workstream A: replace the native YubiKey libraries

### Step 0: create the provider seam (ships in 2.x, no behavior change)

- Move `YubiSlot` and the response-length constant out of `YubiWrapper.cs` into provider-neutral files.
- Replace `new YubiWrapper()` in `KeyEntry` with an injected factory; default factory returns the current provider.
- Make the regression suite drive `KeyEntry` and the provider flow through a fake provider.
- Fix the case-sensitive `.kdbx` match.

### Options to prototype

**Working preference: option 2 (direct HID).** Prototype it first. Prototype option 1 only if option 2 fails the gate; option 3 is the last fallback. The final selection is still made on gate evidence.

1. **Yubico .NET SDK (`Yubico.YubiKey`)**
   - Version 1.18.2 lists .NET Framework 4.7.2 support.
   - Actual dependency graph from a local restore: `Yubico.Core`, `Yubico.NativeShims` (native, per-architecture, win-x86/x64/arm64), `Microsoft.Extensions.Logging.Abstractions`, `Logging.Console`, `Configuration.Json`, `Options.ConfigurationExtensions` (all 10.0.15), `Microsoft.Bcl.AsyncInterfaces`, `Microsoft.Bcl.HashCode`, `System.Memory` 4.6.3, `System.Formats.Asn1`, `System.Formats.Cbor`, `System.Security.Principal.Windows`, `CommunityToolkit.Diagnostics`, plus their transitive packages.
   - This does not remove native code; it replaces the EOL native stack with a Yubico-maintained one.
   - Main risk is hosting inside KeePass: a plugin cannot supply binding redirects, shares one AppDomain with other plugins that ship their own `System.Memory` and `Microsoft.Bcl.*`, and the native shim may be resolved relative to the KeePass directory rather than the plugin directory.

2. **Direct Windows HID implementation**
   - The OTP HID feature-report frame protocol is publicly documented by Yubico and implemented in their open-source libraries. Implement from the documentation; do not reverse-engineer.
   - Zero managed dependencies and no native binaries beyond Windows' own `hid.dll` and `setupapi.dll`.
   - KeeChallenge owns device discovery, framing, CRC, retries, and cancellation: a small but security-relevant surface that needs its own tests and review.

3. **CCID via `winscard.dll`**
   - The OTP application answers challenge-response over the smart-card interface. Zero dependencies, but requires the CCID interface to be enabled on the key and changes the supported-transport story.

### Selection criteria

Rank in this order: (1) byte-exact compatibility with existing databases, (2) attack surface and amount of third-party code loaded into the KeePass process, (3) coexistence with other plugins, (4) maintenance burden, (5) device coverage.

### Proof-of-concept gate

Each prototype must demonstrate all of the following before it can be selected:

- **Known-answer parity.** Program a test key with a known secret. For Slot 1 and Slot 2, LT64 on and off, the provider's response must equal a software HMAC-SHA1 and equal the current `ykpers` provider's response for the same challenge. LT64 depends on exactly how the 64-byte buffer is padded and stripped; any difference locks out existing databases.
- Correct touch-required behavior; bounded waits; cancel from another thread; retry; absent, unplugged, and busy-device handling.
- Defined behavior with more than one YubiKey attached, and with the OTP USB interface disabled.
- x86 and x64 operation. ARM64 is out of scope.
- Operation on the KeePass secure desktop.
- **Coexistence:** loads and works in a KeePass install that also has several widely used plugins with their own dependency sets, in both load orders. No changes to `KeePass.exe.config`.
- For the SDK: a named mitigation for assembly conflicts (for example an `AssemblyResolve` handler scoped to the plugin directory, or merged assemblies), proof that the native shim loads from the plugin folder on x86 and x64, and confirmation that no log sink receives challenge or response bytes.
- Clean dependency inventory, license review (GPL compatibility), provenance verification, and the exact release-artifact file list.

**Decision gate:** confirm the route only after its prototype passes every item above. Record the evidence in this document.

### Codebase changes after selection

- Implement the chosen provider behind `IChallengeResponseProvider`; keep key dialogs and cryptographic behavior independent of device implementation.
- Map device errors into explicit, actionable user messages without exposing secret material.
- **Keep runtime integrity pinning.** Every bundled binary the plugin loads (managed or native) is hash-checked before load, as the native DLLs are today. Removing the pin table without a replacement is a regression.
- Load dependencies only from the plugin's own directory, by full path.
- **Clean cut, no legacy fallback switch.** The old provider, native DLL hash tables, DLL search-path handling, and the binaries under `KeeChallenge/lib/32bit` and `KeeChallenge/lib/64bit` are removed in the same release that ships the new provider. Rollback is reinstalling the last 2.x release, which remains compatible because Workstream A does not touch storage.
- Detect leftover legacy DLLs and old `32bit`/`64bit` folders and tell the user to remove them.
- Record upstream source, exact versions, licenses, and provenance in the third-party notices and release notes.

## Workstream B: move metadata into KDBX 4

### Data model

A namespaced, versioned set of typed values in KDBX 4 `PublicCustomData`, written with the public `VariantDictionary` accessors:

| Key | Type | Constraint |
|---|---|---|
| `KeeChallenge.Version` | UInt32 | Must equal a supported schema version |
| `KeeChallenge.Encrypted` | byte[] | 1 to 256 bytes |
| `KeeChallenge.IV` | byte[] | Exactly 16 bytes |
| `KeeChallenge.Challenge` | byte[] | 63 or 64 bytes, consistent with LT64 |
| `KeeChallenge.Verification` | byte[] | Exactly 32 bytes |
| `KeeChallenge.LT64` | bool | |
| `KeeChallenge.Sequence` | UInt64 | Increases on every committed write |

The first embedded schema carries the same cryptographic values as the sidecar, byte for byte, so the two copies can be compared and either can be regenerated from the other. All keys must be present and valid or the whole record is rejected. Unknown `KeeChallenge.*` keys cause rejection; other plugins' keys are preserved untouched.

### Reading metadata before the key exists

Because no public API reads the header without the key, the plugin carries a minimal read-only KDBX 4 outer-header reader:

- Read through `IOConnection.OpenRead` so local, network, and URL locations behave the same.
- Bounded read: stop at the end-of-header field or at a fixed cap (proposed 1 MiB), whichever comes first. Exceeding the cap means "no embedded metadata".
- Check both signatures and require major version 4. Anything else means "no embedded metadata" and the sidecar path is used.
- Walk type-length-value fields with strict length checks against the remaining buffer. No allocation from an unchecked length.
- Verify the unkeyed header SHA-256 that follows the header. This catches corruption, not tampering.
- Hand only the `PublicCustomData` payload to `VariantDictionary.Deserialize`, then validate every field against the table above.
- The reader never writes, never touches the encrypted body, and is fuzz-tested.

### Session state machine

The plugin keeps per-session state that links a `GetKey` call to the `PwDatabase` it belongs to.

- **`GetKey` (open):** read embedded and sidecar records; resolve per the rules below; perform challenge-response; decrypt and verify. Before returning, generate the next record (new challenge, new IV, re-encrypted secret, next sequence) and stage it in a pending table keyed by normalized database location. Only encrypted material is staged. Nothing is written.
- **`GetKey` (create or key change):** build the record for the new secret and stage it. Nothing is written.
- **`FileOpened` / `FileCreated`:** move the matching pending entry onto the `PwDatabase` (weak reference). This is the confirmation that the key was correct. Commit the staged record to the sidecar now, best-effort (see dual-write rules).
- **`MasterKeyChanged`:** attach the pending create record to that database, replacing any previous state.
- **`FileSaving`:** if the database's master key includes the KeeChallenge provider and the plugin holds state for it, write that state into `PublicCustomData`, **overwriting whatever is there**. This covers Save, Save As, Save a Copy, and repairs anything a Synchronize merged in. If the master key no longer includes the provider, remove the `KeeChallenge.*` keys. If the provider is present but the plugin holds no state, leave existing keys untouched.
- **`FileSaved` (success):** after a key change, commit the new record to the sidecar. On failure, keep state and change nothing.
- **`FileClosed`:** discard state for that database.
- Pending entries are single-use and expire. A `GetKey` for a location that never produces `FileOpened` (wrong password, cancel, sync source, import, scripted open) commits nothing.

### Rotation

The per-unlock challenge rotation is kept. The next record is staged in `GetKey` and reaches the sidecar after `FileOpened` and the header at the next save. The embedded challenge therefore changes on each save rather than each open. The plugin does not force a save on open (decision 2).

### Resolving two copies

1. Only one copy is present and valid: use it.
2. Both valid and `Verification` values are equal: they protect the same secret. Use the embedded copy. Differing challenges are expected.
3. Both valid and `Verification` values differ: a master-key change happened through a client that updated only one copy. Show an explicit dialog naming both copies (embedded sequence, sidecar modified time) and let the user choose; default to embedded on the first attempt and to the other on an immediate retry. **Write nothing to either copy** until `FileOpened` confirms which one is correct; then the confirmed record is committed to the sidecar and re-asserted in the header at next save.
4. Neither valid: recovery mode, as today.

A wrong choice in case 3 costs one touch and a failed open; it cannot damage either copy.

### Dual-write rules

- Once a database has a valid embedded record, the sidecar is best-effort. A failed sidecar write produces a one-time warning and never blocks unlock or save.
- For databases with no embedded record yet (first open after upgrade, or non-KDBX-4 files), the sidecar remains required and behaves as today, except that its write moves to after `FileOpened`.
- The sidecar is never deleted by the plugin.

### Migration strategy

1. **Read both formats** using the resolution rules above.
2. **First save after upgrade** embeds the record via `FileSaving`. Opening without saving does not modify the database.
3. **Keep writing the sidecar** through at least one full transition release so 2.x plugins and sidecar-only clients keep working.
4. **KDBX 3.1:** sidecar only. Current KeePass upgrades the file to 4.x on its next save, after which the normal path applies. Confirm with a real 3.1 file.
5. **Before the first embed,** prompt once to confirm the user still has their recovery secret. Users without it are the ones a migration fault would strand.
6. **Sidecar retirement** is considered only after two major releases of dual-write with no open compatibility issues (decision 8).

## Supply chain and CI/CD

- Keep the .NET Framework 4.8 build and the x86/x64 regression matrix.
- If any NuGet package is added: commit `packages.lock.json` and restore in locked mode; add `nuget.config` with a single source and package source mapping; verify package signatures in CI; enable NuGet vulnerability auditing as a build error; keep Dependabot.
- Generate an SBOM for each release and publish build provenance attestation for the ZIP alongside the existing checksum.
- Replace the hardcoded `lib/32bit` and `lib/64bit` entries in `release.yml` with an explicit allow-list of release files. CI fails on any file not on the list and on any reappearance of the legacy binaries.
- CI compares the hashes of bundled binaries against the plugin's runtime pin table.
- Keep CodeQL, Dependency Review, and workflow SHA pinning. Recheck workflow permissions when packaging changes.
- Assembly signing remains a separate hardening task.

## Test plan

### Automated provider tests

- Fake provider for deterministic HMAC, timeout, cancellation, retry, and error paths.
- Correct and incorrect responses for both challenge modes and both slots.
- Device absent, multiple devices, touch timeout, unplug during operation, repeated disposal and cancellation.
- If the HID route is chosen: frame encoding, CRC, and malformed-report tests against recorded fixtures.

### Automated database-level tests (new)

Headless tests that drive real `KeePassLib` open, save, and merge with a fake provider:

- Header reader: valid files, truncated files, oversized headers, bad lengths, wrong signature, KDBX 3.1, and a fuzz corpus. No exception escapes; no unbounded allocation.
- Round-trip the record and preserve unrelated `PublicCustomData` entries.
- Reject unknown schema versions, missing keys, wrong lengths, and unknown `KeeChallenge.*` keys.
- States: embedded-only, sidecar-only, both-equal, both-differing-challenge-same-secret, both-differing-secret, neither.
- Conflict case writes nothing until the open is confirmed; a wrong choice leaves both copies byte-identical.
- Open without save leaves the database file byte-identical.
- Save, Save As, Save a Copy; master-key change followed by save, and followed by abandon.
- Synchronize with a file carrying different KeeChallenge metadata: the target's record is intact after save.
- Removing the provider from the master key removes the keys.
- Failed open (wrong password) commits nothing to either copy.
- Read-only sidecar location: unlock still succeeds when an embedded record exists.
- Tampered embedded record fails closed.
- No plaintext secret in the header, sidecar, logs, diagnostics, or temporary files.

### Golden fixtures

Check in databases with sidecars created by 2.0.9 and by the original 1.x plugin, with known test secrets, for both LT64 modes. Every build must open them.

### Downgrade and cross-client

- 3.x, then 2.0.9, then 3.x, with and without a master-key change in the middle.
- KeePass 2.61 and the current KeePass release: open, edit, save, reopen. Other KeePass-compatible clients are best-effort and untested (decision 9).

### Physical and manual release tests

Extend `docs/manual-release-test.md` with:

- The hardware matrix below: Slot 1/Slot 2, LT64 on/off, touch-required, with the firmware version of each key recorded.
- x86/x64; direct USB and hub.
- Missing, busy, unplugged, timeout, cancel, retry, recovery, and incorrect-key cases.
- Secure desktop.
- Upgraded sidecar databases; fresh databases; Save As; backup restore; KDBX 3.1.
- Network share, read-only location, and a URL-based location.
- Installation over a 2.x install, including leftover native folders.

### Hardware matrix and support statement

Only YubiKey 5 Series hardware is available to the maintainer.

- **Supported and tested:** YubiKey 5 Series over USB. Test every 5 Series key on hand and record form factor and firmware. Aim to cover at least one key with firmware before 5.7 and one with 5.7 or later, since 5.7 was a substantial firmware revision.
- **Expected to work, untested:** YubiKey 4, NEO, and other discontinued models with HMAC-SHA1 challenge-response. Say so plainly in the README rather than claiming support.
- **Not supported:** models without the OTP application (Security Key Series, YubiKey Bio).
- **Community coverage:** each beta pre-release carries a call for testers with older models and a short report template (model, firmware, slot, LT64, result). Reports are recorded in the release test record.
- Because the legacy libraries are removed in a clean cut, users of untested models keep the last 2.x release as their fallback; state this in the release notes.

### Gate exit criteria

Every gate records: who ran it, on what hardware and KeePass version, the evidence, and a pass/fail. A gate with an unexplained failure does not pass.

## Release and rollout

- **Two releases.** First: provider replacement only, storage untouched. Second: embedded metadata with dual-write. Neither is combined with the other.
- **Update feed.** The feed is `master/VERSION`, so changing it notifies every 2.x user. `VERSION` on `master` is not changed until general availability; betas are published as GitHub pre-releases only. The feed signing key is unchanged.
- **Upgrade instructions:** remove the old `32bit` and `64bit` folders; new file layout; how to roll back to 2.x; back up the database and sidecar first.
- **Documents to update with each release:** `README.md`, `SECURITY.md` (threat model, supported versions), `ROADMAP.md` (currently claims to be the single source of truth and predates this plan), `THIRD_PARTY_NOTICES.md`, `THIRD_PARTY_LICENSES.md`, `docs/manual-release-test.md`, release notes.
- Publish as a major version. 2.x receives security fixes only, for six months after the provider release reaches general availability (decision 10).
- The plugin checks the host version at startup and refuses to register below KeePass 2.61, with a clear message.

## Delivery phases

1. **Seam and tests (2.x):** provider factory, fake-provider tests, database-level test harness, golden fixtures, `.kdbx` case fix.
2. **Provider prototypes:** SDK and direct HID against the PoC gate; record evidence; select.
3. **Provider release:** new provider, legacy binaries removed, integrity pinning carried over, packaging and supply-chain controls in place. Beta as pre-release, then GA.
4. **Embedded metadata prototype:** header reader with fuzzing, state machine, conflict handling, all database-level tests green on every supported KeePass version.
5. **Migration release:** read both, embed on save, sidecar dual-write. Beta as pre-release, then GA after downgrade and cross-client tests pass.
6. **Sidecar retirement decision:** separate, later.

## Progress

### Phase 1: seam and tests (in progress, local branch `phase1-provider-seam`, not pushed)

Done 2026-12-16:

- `YubiSlot` and the response length moved to provider-neutral code in `IChallengeResponseProvider.cs`.
- `KeeChallengeProv.ProviderFactory` (internal) and `CreateProvider()`; `KeyEntry` uses it and fails closed if provider construction fails. Default behavior unchanged: the factory builds `YubiWrapper`.
- `.kdbx` match is case-insensitive and explicit (`TryGetMetadataPath`); the regex and reference-equality check are gone.
- Golden fixtures in `tests/KeeChallenge.RegressionTests/Fixtures/`, generated with the unmodified 2.0.9 build: 2.0.9 LT64 off and on, 2.0.9 with a master password, 1.5 format, pre-1.5 format.
- Regression suite grew from 9 to 21 tests: provider seam, key-entry dialog with a software provider (both slots, both modes, device failure, exception, abort, device absent with cancel/recovery/retry, construction failure, 15-second timeout), and database-level tests through KeePass's own `KeyUtil.CreateKey` (golden fixtures unlock twice with rotation, wrong key and wrong mode rejected without writes, extension handling, 13 malformed/oversized/tampered sidecar cases fail closed, no secret in messages, diagnostics, or the sidecar, database file never modified by unlock).
- Mutation check: deliberately breaking the case fix, the seam, the verifier, rotation, and abort-cancel each made the new tests fail.
- Five-minute watchdog in the test runner and `timeout-minutes: 30` on CI jobs so a stuck modal dialog fails instead of hanging.
- Full matrix (x86/x64, Debug/Release) passes locally.

Hardware smoke test, 2026-12-16, maintainer, YubiKey 5 Series, KeePass 2.62 portable (64-bit process), existing production-style database and sidecar copied to a test folder. All passed:

1. Unlock with YubiKey, Slot 2.
2. Lock and unlock again (sidecar rotated).
3. Key unplugged, then Retry after plugging in.
4. Abort during touch wait, immediate re-unlock without restarting KeePass.
5. Recovery mode with the stored secret.
6. Copy renamed to `.KDBX` unlocks.

Remaining before phase 1 can be pushed:

- Optional: repeat steps 1, 3, 4 in a 32-bit KeePass process (the x86 native path is unchanged, so lower risk).
- Confirm the dialog tests run on the GitHub-hosted Windows runner. Not verifiable locally; the watchdog bounds the failure mode.
- KDBX 3.1 fixture and a real 1.x sidecar (needed before Workstream B, not for phase 1).

### Phase 2: provider prototype (started 2026-12-16, local spike in `.tmp/prototypes/HidParity`, gitignored)

- `HidOtpProvider`: direct HID implementation using only `hid.dll`, `setupapi.dll`, `kernel32.dll`. Protocol taken from Yubico's open-source yubikey-manager (`yubikit/core/otp.py`, BSD-2-Clause; `crates/yubikit/src/platform/hidapi.rs`, Apache-2.0). Opens the device with zero access rights (feature reports only). Refuses to choose when more than one YubiKey is connected. Cancel is a flag checked by a polling loop, so no cross-thread handle closing and no USB settle delay.
- `HidParity.exe`: byte-exact comparison against the current ykpers provider in both challenge modes, read-only decryption of a real sidecar with the HID response, cancel latency, reuse after cancel, optional device timeout. Prints only pass/fail and timings.
- Builds x86 and x64; "no key" path verified.
- Hardware run 2026-12-16, YubiKey 5 firmware 5.7.1, x64: fixed and variable-length responses byte-identical to ykpers; the maintainer's real sidecar decrypts with the HID response; untouched request times out at 14.4 s; cancel during touch wait takes 81-97 ms (ykpers about 305 ms); key reusable immediately after cancel.
- **Gate finding: touch-per-operation (root cause confirmed).** With HID, a request sent 1 ms after a touched answer was answered without a new touch (answer correct for its challenge, so not stale data). With a 2-second gap, 3 of 3 rounds waited for a fresh touch. Cause: HID is fast enough to send the next request while the previous touch is still in progress; ykpers is slower between operations. Fix in the prototype: the provider enforces a process-wide, cancellable 2-second minimum gap after any answer. Inside KeePass this never triggers (one challenge per dialog). Confirmed: requests issued 1 ms after a touched answer were held about 2 s and then required a fresh touch (3 rounds x64, 1 round x86), no touch-free answers.
- x86 hardware run 2026-12-16 (verified 32-bit process): all checks passed, identical to x64.

#### PoC gate status: direct HID

| Gate item | Status |
|---|---|
| Known-answer parity, Slot 2, both modes | Pass, x86 and x64: byte-identical to ykpers; maintainer's real sidecar decrypts. Slot 1 and a software-HMAC check with a known-secret test key not run (would overwrite a configured slot). |
| Touch required, fresh touch per operation | Pass, after the 2-second gap fix |
| Bounded waits | Pass: 14.4 s device timeout; 30 s provider safety deadline |
| Cancel from another thread, retry, reuse | Pass: 79-97 ms cancel (ykpers ~305 ms), no settle delay |
| Device absent | Pass (clean message) |
| Busy device, unplug mid-operation | Not yet tested; phase 3 manual test |
| More than one YubiKey | Logic refuses to choose; untested (one key available) |
| OTP interface disabled | Same path as absent; untested |
| x86 and x64 | Pass |
| Secure desktop | Pending: needs the provider inside the plugin (phase 3) |
| Coexistence with other plugins | Pass by construction: no assemblies, no bundled binaries, and no process-wide DLL search-path changes (the ykpers provider calls `SetDefaultDllDirectories` for the whole KeePass process). Confirm in phase 3 with other plugins installed. |
| Dependencies, license, provenance | Zero third-party binaries. Protocol implemented from Yubico's yubikey-manager (BSD-2-Clause and Apache-2.0, both GPL-3-compatible); attribute in `THIRD_PARTY_NOTICES.md`. |

#### Recommendation

Select direct HID (decision 1). The SDK prototype is not needed: HID passed every hardware gate item, loads no third-party code, removes all bundled native binaries, and removes a process-wide side effect of the current provider. Items still pending move into phase 3 as required tests.
- Findings for later: `IChallengeResponseProvider` has no error channel, so specific reasons (two keys, slot not configured) cannot reach the user yet. (Fixed in phase 3.)

### Phase 3: HID provider in the plugin (2026-12-16, local only, not committed)

Direct HID selected (decision 1, confirmed by the maintainer). The plugin is now one managed DLL.

- `OtpHidProtocol.cs`: the OTP HID protocol behind an `IOtpHidTransport` interface, so all of it runs against a simulated YubiKey. Process-wide 2 s touch gap; 30 s safety deadline; cancel resets the key; response CRC checked; buffers cleared.
- `HidOtpProvider.cs`: Windows discovery (Yubico vendor ID, OTP usage page and usage, 9-byte feature reports) and a transport that opens the key with zero access rights. Refuses zero or more than one key; any transport failure returns false with a reason.
- `IChallengeResponseProvider.LastError`: user-facing reasons now reach the device prompt and the failure warning. Reasons never contain challenges, responses or secrets.
- Removed `YubiWrapper.cs` and `KeeChallenge/lib/32bit`, `lib/64bit`. `[assembly: DefaultDllImportSearchPaths(System32)]`; only `hid.dll`, `setupapi.dll` and `kernel32.dll` are imported (test-enforced). Startup message if old `32bit`/`64bit` folders with `libykpers-1-1.dll` remain beside the plugin.
- `release.yml`: ZIP is `KeeChallenge.dll`, release notes, LICENSE and both notices files, enforced by an allow-list step. Packaging and allow-list logic dry-run locally.
- Docs: README (dependencies, single-DLL install, upgrade, troubleshooting, YubiKey Manager setup), CONTRIBUTING, both third-party notices files (Yubico protocol attribution, retired native libraries), new worksheet `docs/manual-release-test-hid.md`.
- Tests: 29 regressions, all PASS on x86/x64 Debug/Release. New: Yubico reference vectors (CRC, frames, wire reports, computed with Yubico's own Python); both slots and modes against software HMAC; rejected, untouched, bad CRC, incomplete, stuck, never ready, unplugged and malformed reports fail closed with zeroed output; cancel during touch wait and during the gap; process-wide gap; discovery cases; golden fixtures unlocking through KeePass, the dialog, the provider and the protocol; reasons reaching the user; import allow-list and System32 attribute; legacy folder detection.
- Mutation checks, each caught then reverted: gap disabled, CRC check removed, System32 attribute removed, first-of-two-keys chosen, no reset after cancel, reason not passed to the user.
- Prompt layout rendered and checked with and without a reason.
- Hardware run (2026-12-17): the maintainer reported all worksheet tests passed except H4 (two YubiKeys), deferred to a later date. Environment: 64-bit KeePass 2.62, YubiKey 5 Series NFC firmware 5.7.1, Slot 2; see `docs/manual-release-test-hid.md`.
- 32-bit subset (S1-S3, H1, H5, H7) also passed on 2026-12-17. Release notes drafted in `docs/releases/v3.0.0.md`.
- Host check (after the hardware run): `Initialize` refuses KeePass below 2.61, or an unknown version, before registering anything. 30 regressions pass on x86/x64 Debug/Release; disabling the check makes the new test fail. On a real KeePass 2.60 (maintainer-reported, 2026-12-17) KeePass refuses the plugin first with its own load error, so users there see that message; the check is a second line of defence.
- Beta tags: `release.yml` accepts `vX.Y.Z-beta.N` through `scripts/verify-release.ps1` and marks the draft as a pre-release. A beta must have a file version below its final release, because KeePass compares file versions. The feed test lets a beta build leave `VERSION` on the last release. A simulated 3.0.0-beta.1 build passed.
- Not yet done or not confirmed: H4 on real hardware, Slot 1, older key models, the GitHub workflows themselves, `VERSION`/assembly version bump. Assembly version remains 2.0.9.0 for local testing only.

## Decisions

Recorded 2026-12-16.

| # | Decision | Outcome |
|---|---|---|
| 1 | Provider route | Working preference is direct HID, prototyped first. Final confirmation at the PoC gate. |
| 2 | Embedded challenge rotation timing | At next save. No forced save on open. |
| 3 | YubiKey slot storage | Keep the global user setting (Tools > KeeChallenge Settings). Not stored in the record. |
| 4 | Authenticated record format | Keep the current format for the migration release. Revisit as a later schema version. |
| 5 | Hardware matrix | YubiKey 5 Series tested; older models untested with community beta reports. See the test plan. |
| 6 | KeePass baseline | 2.61 and newer. Earlier versions are not considered. |
| 7 | ARM64 | Out of scope. |
| 8 | Sidecar retirement signal | Two major releases of dual-write with no open compatibility issues. |
| 9 | Other KeePass-compatible clients | Best-effort and untested. The sidecar keeps being written, which is what a sidecar-only client relies on. |
| 10 | 2.x support window | Security fixes only, for six months after the provider release reaches general availability. |

## Out of scope until separately approved

- NFC or mobile platform support.
- ARM64.
- KeePass versions before 2.61.
- Changing KeeChallenge's challenge-response algorithm.
- Requiring a new database format without a migration and recovery path.
- Setting `DirectKey` or otherwise carrying plaintext secrets across the application session.
- Removing the sidecar before cross-version and cross-application compatibility is demonstrated.
- Linux and macOS via Mono (already unsupported in 2.x).

## References

- [Yubico YubiKey Personalization project lifecycle](https://developers.yubico.com/yubikey-personalization/)
- [Yubico.YubiKey NuGet package](https://www.nuget.org/packages/Yubico.YubiKey)
- [KeeChallenge provider abstraction](../../KeeChallenge/src/IChallengeResponseProvider.cs)
- [Current YubiKey wrapper](../../KeeChallenge/src/YubiWrapper.cs)
- [Current metadata implementation](../../KeeChallenge/src/KeeChallenge.cs)
- [KeeChallenge third-party notices](../../THIRD_PARTY_NOTICES.md)
- [Manual release test record](../manual-release-test.md)

Recheck upstream package versions, support statements, lifecycle notices, and KeePass format and API behavior when each prototype begins; they can change after this plan is written.
