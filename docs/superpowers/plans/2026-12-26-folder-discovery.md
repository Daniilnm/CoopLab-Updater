# CoopLab Updater 0.2.2: folder discovery

1. Reproduce the gap with small fixtures; keep exact baseline v0.2.1 and publication workspace untouched.
2. Scan only RimWorld-specific Steam and GOG metadata, running RimWorld processes, a known standard profile location, explicitly configured GOG launch parameters/links, and current preferences. Never launch, stop, or modify RimWorld or a store client.
3. Validate local canonical non-reparse directories, exact signed game version and three engine hashes, DLC and Mods markers, exact signed active mod IDs and order. The updater's full signed package preflight remains separate and unchanged in purpose.
4. Presume installed paths manually chosen before have precedence. Auto-fill only a unique compatible pair (or missing side), give a list for ambiguity, retain editable fields and plain-language reasons/retry.
5. Exercise fixture cases for alternate libraries/Unicode/quotes, multiple apps/profiles, stale metadata, wrong pins, symlinks and path traversal, absent registry, and saved overrides. Verify read-only on the real PC. Build 0.2.2 only in the isolated checkout; no publication or signing.