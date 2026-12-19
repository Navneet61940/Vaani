# OS Atlas (phase 1, 2026-12-14)

Goal: instead of taking OS actions from the model, keep a LIST of OS actions and how to do them, hash-indexed for fast lookup, for
Windows 11, Windows 10, Linux, Ubuntu, CentOS, macOS, Android and iOS, with troubleshooting commands, and make "did we miss anything"
measurable. Addition: all actions are DYNAMIC, Vaani adds what she discovers herself, under fixed rules.

Phase 1 is the foundation: schema, validator, index + runtime, the hardened executor, the Vaani integration, the learned overlay and a seed
of 64 actions + 6 troubleshooting playbooks. Content engineers fill the rest per OS with the authoring guide below.

## 1. Where things are

| What | Path |
|---|---|
| Schema (editor aid; the C# validator is authoritative) | `data/osatlas/schema/osatlas.v1.schema.json` |
| Actions (one record per action; a file may hold many) | `data/osatlas/actions/*.json` |
| Troubleshooting playbooks | `data/osatlas/playbooks/*.json` |
| Named inventories for coverage | `data/osatlas/inventories/*.txt` |
| Generated: bundle + sha256, coverage report | `data/osatlas/dist/` (`osatlas compile`, `osatlas coverage`) |
| Library (net9.0, BCL only) | `src/VAANI.OsAtlas` |
| Tool (validate, compile, coverage, find, explain, verify-local) | `src/VAANI.OsAtlas.Cli` (assembly `osatlas`) |
| Vaani handlers (os_find / os_do / os_troubleshoot) | `src/VAANI.Wiring/Actions/OsAtlasHandlers.cs` |
| Composition, help probe, audit adapter, health probe | `src/VAANI.Wiring/OsAtlas/OsAtlasWiring.cs` |
| Tests | `src/VAANI.Tests/Atlas/*` |

## 2. Schema v1 (summary)

One ACTION record:

- `id` stable dotted id (`net.wifi.list`), `domain` (files, apps, processes, services, network, power, display, audio, input, clipboard,
  screenshot, users, security, packages, disk, hardware, system, time, logs, settings, accessibility, notifications, scheduling, backup,
  virtualization, troubleshooting, bluetooth, printing, shell), `title`, `summary` (<= 100 chars, used in the planner shortlist).
- `intents.en` / `intents.hi` (Devanagari) / `intents.hinglish` (Roman): phrases for retrieval. Two entries may not share a normalised phrase.
- `args[]`: `name`, `type` path | string | int | enum | bool, `required`, `pattern` (anchored, REQUIRED for string), `min`/`max` (int),
  `values` (enum), `sensitive` (masked as `****`), `hint`, `allow_leading_dash` (default false). `example_args`: safe sample values.
- `confirm.en/hi/hinglish`: required when any variant is L3.
- `variants.<os>` for ALL eight OS keys: `method` cli | api | uri | shortcut | gui_steps | not_available (+ `reason`), `shell`
  powershell | cmd | bash | zsh | adb | shortcuts_app | none, `argv` (array; `{{arg}}` placeholders), `uri`, `api`, `shortcut`, `steps`,
  `privilege` user | admin | root | device_owner, `risk` L1 | L2 | L3, `reversible` / `irreversible`, `undo` and `verify` (an `action_id`,
  a literal `argv`, `steps` or a `note`), `output_parse`, `requires`, `since` / `until`, `source` (man page / official doc title, own words),
  `verified` VERIFIED_LOCAL | HELP_CHECKED | REFERENCE_ONLY (+ `verified_evidence`), `notes`, `timeout_s`.
  `inherit: "<sibling os>"` copies a sibling variant (windows10 <- windows11, ubuntu/centos <- linux_generic); `verified` is never inherited.
- `learned` (learned overlay only): `origin` discovered | confirmed_by_person | imported | model_proposed, `discovered_at`, `evidence`,
  `status` quarantined | active | retired, `previous_status`, `hash`, `os`, `approved_by`, `conflict_note`, `ran_ok`.

A PLAYBOOK record: `id` (`pb.*`), `title`, `summary`, `intents`, `diagnose[]` (read-only action ids + args + why), `hints[]` (decision
hints), `fixes[]` (action id, `risk`, `confirm` in 3 languages, `when`; args may be filled from the diagnosis), `verify[]`.

Risk tiers: L1 read only; L2 reversible change; L3 serious / destructive (always asks with the exact command). Mapping to Vaani's existing
tiers: L1 = Level1Read, L2 = Level2Assist, L3 = Level3Execute + asks every time.

## 3. Validator rules (build-failing)

`osatlas validate` runs after every build of `VAANI.OsAtlas.Cli` (target `OsAtlasValidate`) and in the unit tests. Any issue fails.

| Code | Rule |
|---|---|
| AT00 | unreadable JSON, or an unknown field (strict: typos never silently drop data) |
| AT01 | schema_version is not 1 |
| AT02 | missing id / domain / title / summary / variants |
| AT03 | id not dotted lower-case |
| AT04 | unknown domain |
| AT05 | unknown OS key |
| AT06 | an OS variant is missing (add it or `not_available` + reason) |
| AT07 | duplicate id (also a learned id equal to a shipped id) |
| AT08 | the same normalised intent phrase in two entries |
| AT09 | English / Hindi (Devanagari) / Hinglish (Roman) intents missing or in the wrong script |
| AT10 | unknown method / shell / privilege / output_parse / verified, inherit cycle or missing parent |
| AT11 | a variant without `verified` |
| AT12 | a usable variant without a risk tier |
| AT13 | an L3 action without confirmation text in three languages |
| AT14 | a path/string placeholder concatenated into a larger argv element, an unknown placeholder, a required arg no command uses, placeholders in undo/verify argv |
| AT15 | a destructive command (rm -rf, format, diskpart, clean, dd, mkfs, wipefs, shred, fdisk/parted, reg delete, del/erase, rd /s, Remove-Item, Clear-Disk, Format-Volume, Clear-RecycleBin, cipher /w, vssadmin delete, bcdedit, diskutil erase, pm uninstall/clear, shutdown/reboot/poweroff, Stop-Process/taskkill/kill, uninstall/apt remove/rpm -e, userdel, Defender/firewall off, winsock reset, chmod -R ...) not marked L3 |
| AT16 | L2 / L3 without undo (or `irreversible: true`) or without verify |
| AT17 | method fields incomplete (cli without argv/shell, uri without uri, gui_steps without steps, not_available without reason ...) |
| AT18 | bad argument spec (name, type, enum values, int range, string without anchored pattern, example_args that fail their own check) |
| AT19 | VERIFIED_LOCAL on an OS this machine cannot run, or without verified_evidence |
| AT20 | a cmd.exe variant with a free-text placeholder (cmd parsing cannot be made safe; use PowerShell or a direct exe) |
| AT21 | an evaluation sink in argv (Invoke-Expression, iex, eval, source, sh/bash -c, cmd /c, -EncodedCommand) |
| AT22 | playbook problems (unknown action, a diagnose step that is not L1 on every OS, a fix without risk / confirm, a fix tier below the action's) |
| AT23 | a command without `source` |
| AT24 | reversible and irreversible both true |
| AT25 | learned metadata invalid, or a learned file changed outside Vaani (hash mismatch) |
| AT26 | summary longer than 100 characters |

## 4. Runtime

- `AtlasCatalog.Shipped`: the embedded data, validated and compiled once per process (entries with issues are left out and listed, never half
  used). O(1) maps: by id, (os, id), by domain; `Index.ExactAlias` is an O(1) normalised-phrase hit.
- `AtlasIndex.Find(query, os, topK)`: inverted index over normalised tokens (intents weight 1.0, title 0.7, id 0.5, summary 0.4, a 5-letter
  prefix key for inflections), IDF sum + whole-phrase bonus + coverage factor. No model call. Measured in tests: well under 5 ms per query
  warm (the CLI including JIT shows about 6 ms for the first query).
- `TextNormalizer`: NFKC, lower case, invisible / bidi characters removed, Devanagari nukta dropped and chandrabindu -> anusvara, Roman-Hindi
  spelling folds (aa -> a, ee -> i, oo -> u, w -> v, ph -> f, doubled consonants; words of 3 letters or less are kept as they are, so "off"
  stays "off"), stop words per language, cross-script synonyms ("वाईफाई" = "wifi", "wi fi" = "wifi").
- `OsDetector`: Windows 11 = major 10 and build >= 22000, else Windows 10; Linux by /etc/os-release (ubuntu, centos/rhel/rocky/alma,
  else linux_generic); macOS / Android / iOS by platform. Only a Windows host executes (Vaani is a Windows app); everywhere else the atlas is
  reference only.

### Executor (hardening)

`AtlasExecutor.Prepare` decides without running: unknown id -> `unknown_action`; not on this OS -> `not_available`; reference-only host ->
`explain_only`; not a command (uri, api, shortcut, GUI) -> `not_a_command`; admin / root -> `needs_elevation` (Vaani never elevates; she
shows the command and says the person must run it in an administrator terminal); then `CommandBuilder` checks every value (declared, type,
range / enum / anchored pattern; no control, invisible or bidi characters; NFKC-stable, so no full-width `；｜＄` look-alikes; no leading `-`
unless allowed; paths without `..`, `\\server` or `//device`; length caps) and builds the plan per shell:

| shell | how values travel |
|---|---|
| none / shortcuts_app | direct process start, one `ArgumentList` entry per argv element |
| powershell | `powershell.exe -NoProfile -NonInteractive -EncodedCommand <script>`; the script holds only the atlas's literal tokens; a path/string value is `$env:VAANI_ARG_<NAME>` in the child's environment (never parsed as code); int/bool/enum are validated and written as literals |
| cmd | `cmd.exe /d /c` with int/bool/enum placeholders only |
| bash / zsh | direct exec without shell operators; with a pipeline `bash -c '<literal script>' vaani v1 v2` and the script reads `"$1"`, `"$2"` |
| adb | host-side argv; after `shell` each value is single-quoted for the device's sh (`'` -> `'\''`) |

`SystemProcessRunner`: `UseShellExecute = false` (never a "runas" verb), no window, stdin closed, working folder = temp, timeout (variant,
1-300 s, the process tree is killed), 64 KB cap per stream (keeps draining), output redacted (Wi-Fi keys, passwords, tokens, bearer keys,
private keys, plus `VAANI.Security.SecretRedactor`) before it leaves the executor; the spoken output is capped at 4,000 characters.

## 5. Vaani integration (Jarvis contract)

- The planner system prompt does NOT carry the atlas (it is at its 9,000-character budget). Per turn, `ConversationEngine.AtlasShortlist`
  puts the top hits for the sentence into the turn's user message (`ConversationPrompt.AtlasShortlistHeader` + a JSON list, <= 600 chars):
  `id(arg, arg?) - summary [asks|admin: explain|explain|troubleshoot]`. The three actions are CONTEXTUAL catalogue entries
  (`ActionCatalog.Contextual`, like `use_skill`): `os_find`, `os_do`, `os_troubleshoot`.
- `os_do` (base Level1Read, rises per request from the ATLAS entry, never from the model): L1 runs at once, L2 runs at once and says what
  it did, L3 is held with the exact command in plain words ("Main yeh chalaungi: Stop-Process -Id 4242. ... Band kar doon?"). The
  description the PermissionManager / NonDestructiveGuard inspect contains the exact command, so the guard keeps its veto: shutdown /
  restart, recursive Remove-Item, registry, Defender / firewall changes are refused even after a yes (see Decisions). Unknown ids, bad args,
  other OS, GUI-only and admin entries are explained, never run. Every run is audited (authorized row first).
- `os_find`: "how do I ..." for any OS (arg `os`), read only; a command-like name the atlas lacks (`Get-Something`) triggers discovery.
- `os_troubleshoot`: the first run of a session asks once ("I will run read-only checks: ..."), then runs only the playbook's L1, non-admin
  command steps on this PC, explains the rest, and returns the hints and the fixes as numbered proposals; each fix is a later `os_do` with its
  own tier and yes.
- Offline rung: when no brain could answer (a degraded turn, not a cancel), `ConversationEngine.AtlasReflex` turns a SURE match (score >= 2.0
  and 1.5x the next hit) of an L1, argument-free, non-admin command for this PC into an `os_do` act (By = Reflex); everything else falls
  through to the existing ladder.
- Diagnostics: probe `osatlas` (counts, base hash, learned active / quarantined / retired, degraded commands, findings), UI keys
  `health.osatlas.*` in `UiTextDiagnostics.cs`.

## 6. Dynamic learning

Two layers: the SHIPPED base (read-only, embedded, `BaseHash` = SHA-256 over the sources; `osatlas compile` writes `atlas.bundle.json` +
`.sha256` for the installer) and the LEARNED overlay `<Vaani data>\osatlas\learned\*.json` (same schema + `learned` metadata; `_degraded.json`
and `_inventory.json` are bookkeeping).

- Merge: shipped first; only ACTIVE learned entries are looked up; quarantined / retired ones are listed for diagnostics only. A learned
  entry never overrides a shipped id: on a conflict it gets a new versioned id (`net.ip.show.v2`) and a `conflict_note`. A learned entry has a
  variant only for the OS it was learned on (the rest are `not_available: learned on <os> only`), so it is executable on that OS only.
- Discovery (read-only first): no atlas hit for a command name -> `IHelpProbe` (Windows: `Get-Command` then `Get-Help`, the name travels as
  an environment variable through the same hardened builder) -> `DraftBuilder.FromHelp` builds the draft deterministically: argv = the name
  only (strict pattern), risk by fixed name rules (PowerShell read verbs Get/Test/Find/Measure/Resolve/... = L1; Set/Enable/Disable/Start/
  Restart/... = L2; any other verb, any destructive name, anything unknown = L3), intents from the name with fixed Hindi / Hinglish verb
  templates. The help text is DATA: only a cleaned, clipped synopsis is stored as a note; nothing in it can change the argv or the risk.
  A model may only add intents (`ApplyModelIntents` reads the en / hi / hinglish string lists, scripts checked; risk, argv, status and every
  other field are ignored). A command a model PROPOSED (`FromModelProposal`) is L3, quarantined, origin `model_proposed`.
  New tools / a new OS build: `OsAtlasService.InventoryDiff` compares with `_inventory.json` and returns the new names (drafts are rate-capped).
  Web docs may be read for hints by the research engine; nothing is ever executed from them.
- Promotion (`LearnedPromotion.TryPromote`, deterministic, the validator is the gate): drafts start quarantined; L1 becomes active after a
  successful read-only dry run (the help probe); L2 needs the person's yes once; L3 / destructive / unknown NEVER automatically: only the
  person's approval that names the entry id; a model-proposed command also needs one successful run. Learning off = nothing is drafted or
  promoted.
- Every change writes an audit row first (fail closed: no row, no change) with the reason and evidence; `Retire` ("forget this action") and
  `Undo` ("pehle jaisa kar do": back to the previous status) are audited too.
- Caps: at most 500 non-retired entries and 20 new drafts per hour (`LearningPolicy`). Switch: setting `osatlas.learn.enabled`
  (on / off; unset = on for read-only probes; L2 / L3 always need the person anyway).
- Privacy: titles, summaries, notes and evidence are redacted (secrets) and depersonalised (user profile path -> `%USERPROFILE%`, home ->
  `~`, e-mail -> `[email]`, the user name -> `[user]`) before they are written.
- Self-repair: a command that is missing at run time (not found, exit 9009 / 127, "not recognized", "command not found") marks the variant
  `degraded` with evidence and the sibling variant (windows11 <-> windows10, ubuntu / centos -> linux_generic) is tried once when it is a
  different command; a later success clears the mark. `AtlasHealth.CheckAsync` re-probes every active learned entry and marks the ones that
  no longer resolve; it also lists corrupt overlay files, hash mismatches (a file changed outside Vaani is not used) and degraded variants.
- A corrupt overlay file never breaks lookup: it is skipped, the shipped base keeps working, and the health probe shows it.

Not wired yet in phase 1 (decision below): a periodic timer for the health check / inventory diff, and the person-facing "approve learned
entry X" / "forget this action" voice flows (the store API exists and is tested).

## 7. Authoring guide (content engineers)

1. Pick the domain file in `data/osatlas/actions/` (or add `<domain>.json` with `{ "schema_version": 1, "actions": [ ... ] }`).
2. Add one record per action. Give all eight OS keys. Write Windows 11 first, then `"windows10": { "inherit": "windows11", "verified":
   "REFERENCE_ONLY" }` unless Windows 10 differs; `linux_generic` first, then ubuntu / centos inherit and override what differs (apt vs dnf).
   No way on an OS? `{ "method": "not_available", "reason": "<why, and the nearest alternative>", "verified": "REFERENCE_ONLY" }`.
   iOS has no terminal: use `gui_steps`, `uri` (Settings deep links) or `shortcut` (Shortcuts app action names).
3. argv: one element per argument. A free-text value is ALWAYS a whole element `"{{name}}"` (never `"--x={{name}}"`); int / enum / bool may
   be embedded. Every string arg needs an anchored `pattern`. Prefer `-LiteralPath` over `-Path` in PowerShell. Pipelines are separate `"|"`
   elements. Never use Invoke-Expression, eval, `sh -c`, `cmd /c` in argv.
4. Risk: L1 only if it changes nothing; anything that changes state is L2 (with `undo` or `irreversible: true`, and `verify`); data loss,
   power, kill, uninstall, security changes are L3 with `confirm` in three languages. The validator enforces the destructive list.
5. Intents: 2-3 per language; Hindi in Devanagari, Hinglish in Roman. Avoid phrases another entry already uses (AT08 tells you).
6. `source` = the man page name or the official doc title in your own words. `verified`: VERIFIED_LOCAL only after you RAN the read-only
   command on a Windows PC and wrote `verified_evidence` (what ran, output shape); HELP_CHECKED when you only checked `Get-Help` / `/?` /
   `-WhatIf`; otherwise REFERENCE_ONLY. Never run a mutating command to verify it.
7. Add `example_args` for every action with args (safe values: 127.0.0.1, localhost, Audiosrv ...).
8. Check: build the tool once, then
   - `dotnet src\VAANI.OsAtlas.Cli\bin\Debug\net9.0\osatlas.dll validate data\osatlas` (0 issues, else the build fails)
   - `... osatlas.dll verify-local data\osatlas` (runs every READ-ONLY, non-admin command of this PC's OS with `example_args`; L2 / L3 /
     admin are skipped by design)
   - `... osatlas.dll find "internet nahi chal raha" windows11` (ranking + timing), `... explain net.wifi.list macos`
   - `... osatlas.dll coverage data\osatlas` (writes `data/osatlas/dist/COVERAGE.md` and prints the % per inventory)
   - `... osatlas.dll compile data\osatlas` (bundle + sha256 for the installer)
   - `dotnet test src\VAANI.Tests\VAANI.Tests.csproj --filter FullyQualifiedName~VAANI.Tests.Atlas`
9. Inventories: refresh `windows_pwsh.txt` on a Windows PC with `Get-Command -Module <m>` (header lines `# inventory:`, `# os:`, `# kind:`,
   then `name<TAB>module`); the POSIX / macOS / adb / iOS lists are checked in and extended by hand. Coverage counts an inventory item as
   covered when some variant of its OS uses it (argv word, word pair or triple, uri, shortcut name).

## 8. Numbers at hand-over (this PC, Windows 11 build 26300)

- 64 actions in 11 domains (network 13, disk 8, audio 7, power 7, system 7, processes 6, hardware 5, services 5, logs 4, apps 1,
  backup 1), 6 playbooks; 512 OS variants, every one present (gaps are explicit `not_available` with a reason).
- Windows 11: 39 read-only commands VERIFIED_LOCAL (all run through the hardened executor by `verify-local`: 39 ran, 0 failed), 20
  HELP_CHECKED (mutating ones: help / `-WhatIf` only, never run), 5 REFERENCE_ONLY (Vaani api / settings link). Windows 10 and every
  non-Windows variant: REFERENCE_ONLY (not executable on this machine).
- Coverage of the named inventories (honest; "all actions" cannot be proven): see the table in the final report / COVERAGE.md.
