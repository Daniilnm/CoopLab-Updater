# First-install preflight implementation plan

**Goal:** Stop expensive failed first-install retries and improve a verified local-source bootstrap.
**Architecture:** Core validates signed cached package indexes and resolves exact external sources before clearing Stage. WPF shows the missing source state with an explicit old Mods/ZIP import choice and official source links. Copies still recheck hashes. Preserve transaction recovery and publisher trust.
**Tech Stack:** .NET 10/WPF, C#, signed existing v1 pack format, standard ZIP APIs.
**Spec:** docs/superpowers/specs/2026-12-27-first-install-preflight-design.md

- [x] Add failing Core `Install.Sync` regression: two retries, missing source report, Stage untouched, no game copy, cache hits, exact source success and idempotency.
- [x] Refactor `Pack` validation/index reader and `Sources` source resolution; route missing failure before Stage changes.
- [x] Add exact selected prior ZIP integration fixture with invalid/path/link/archive boundary cases; implement read-only bounded matching against signed index and no arbitrary extraction.
- [x] Provide folder or ZIP selection, report links/status, retained source preference; bump only app version, do not change signed pack or release pointer.
- [ ] Run entire Core suite and build Windows-target application if official runtime packs available. Independent review before signing/publishing.

Local tests: original baseline PASS; new missing-source, ZIP-import, missing-report, bounded-stream and stale-report regressions failed before their respective corrections. Real signed build3 public preflight verified 22 blocks / 3,636,795 bytes and found 169 missing external folders from empty sources, with no target creation. Windows native gameplay/self-update remains unverified.
