# AGENTS.md — How to work on Blasphemous Seamless

*Written for AI coding agents and for contributors who want to work the same way. Read it completely before touching code or drawing conclusions. The maintainer works through two-machine playtests: you write code and instruments, the maintainer plays and sends logs, and a log triage closes the loop.*

## 1. The project

**Blasphemous Seamless** is a co-op mod for *Blasphemous* — a clone of BrandenEK's Blasphemous.Multiplayer, extended with Steam P2P, enemy and boss synchronisation, death/respawn rules, spectator mode and more.

- **Client** — `Blasphemous.Multiplayer.Client/` (net35, BepInEx 5 plugin; Modding API 3.x, CheatConsole, HarmonyX). Almost all gameplay logic lives here, mostly in `EnemySync/`.
- **Common** — `Blasphemous.Multiplayer.Common/` (net35 + net8.0): protocol and shared types.
- **Server** — `Blasphemous.Multiplayer.Server/` (net8.0), `blas1mpserver`: the TCP relay.
- Published docs for users and contributors: `README.md` (status, install, build, tools), `docs/ARCHITECTURE.md`, `docs/KNOWN_BUGS.md`, `docs/SETTINGS.md`, `docs/PVP_BALANCING.md`.
- The **testing state and its history** live outside the repo, in the maintainer's scratch folder (see §3).

Languages: **code comments in English**, **public docs in English**, **commit messages and agent reports in Italian** (the maintainer's language). Markers and log messages are mostly in Italian (`[DannoVita]`, `[Proprieta'']`, `[Assenza]`, …): keep existing names, do not translate them.

## 2. Hard rules (do not break these)

1. **Never `Object.Destroy` an enemy GameObject.** Deactivate it (`SetActive(false)`): the game holds references (`Execution.ExecutedEntity`, prop state machines) and destroying one freezes the game. See `docs/KNOWN_BUGS.md` §1.
2. **The wire is a contract.**
   - `PROTOCOL_VERSION` is **11** today. Do not change it, add NetworkTypes or touch TCP/framing without saying so explicitly.
   - The headless bench captures 42 frames whose `sha256` is the golden **`9ecdfa429aacd33031e0bedaed1af7755e4be2b8a6f40a13fd4beaea1d666dd2`**. A change that does not touch the wire must leave it identical.
   - If a change *does* touch the wire: declare it, regenerate the golden, commit it, explain why the new bytes are expected. Never silently move the golden. (NU8 added data to an enemy packet that the bench does not send, so the golden stayed; if it had changed, it would have been declared and regenerated.)
3. **The Harmony gate is not optional.** Every `[HarmonyPatch]` target is resolved against the game's `Assembly-CSharp.dll`. A bad target compiles and then aborts `PatchAll` at runtime. Current gate: **279 targets, all valid**.
4. **`check.ps1` must be ALL GREEN after every commit:** 0 errors · 391 warnings (constant baseline in `check.ps1` is 469; being below it is reported, not a failure) · 279 Harmony targets valid · 14/14 project markers on the deployed DLL · deployed hashes == `bin/Debug` hashes. Then `git status` clean.
5. **The headless bench must pass:** 42-frame golden unchanged (unless declared) and section B 12/12 PASS. CI (`.github/workflows/build.yml`, tags only) enforces the bench against `tools/bench-baseline/`.
6. **One symptom, one commit.** Lots ("lotti") of independent fixes are welcome and encouraged — the maintainer wants few test sessions — but every task gets its own commit, its own markers and its own attribution.
7. **No per-boss / per-enemy patches when a general rule exists.** Fix the rule (or the choke point), not the monster. "No enemy names inside the rule" is a good smell test.
8. **A guard must never break the game.** Wrap in `try/catch`; on any failure return `true` (let the original run) or call the original. Log a line, do not throw.
9. **Never destroy, rewrite or regenerate history:** `scratch` holds the reports cited by code comments and the only decompiled copy of the game; the tasklist is updated **in place** and keeps history. Do not "tidy" them.
10. **Never invent.** No invented log lines, markers, IDs, counts, test outcomes or "should work". If a fact is not measured, write "non dimostrato" / "non osservato".
11. **Do not touch the tasklist unless you are the redattore role**; agents that code report, the redattore records.
12. **Tests are run by the maintainer** on two machines. You cannot play the game. A fix in build is "🔧 da verificare", never "✅ verificato", until a log triage shows it in play.

## 3. Where things are

### Repository (`D:\Codificando\Blasphemous Seamless`, branch `main`)

Most fixes end up in `Blasphemous.Multiplayer.Client/EnemySync/`:

| File | What it is |
|---|---|
| `EnemySyncManager.cs` (~9,200 lines) | The core: enemy registry, ownership, snapshots, spawn/death tables, level load, join snapshot, proxy, Animator parameter application, `[Probe]`, most markers |
| `EnemyHitPeerSync.cs` | Enemy→player hit forwarding: `CoopRemoteTargetDamageable` → `EnemyHitPeer.Forward` → `JudgeProxyHit` (NU10 guard), `[DannoPeer]`, `[DannoPeer] dannoPeer:` summary |
| `SwimmerContactGuard.cs` | T15: the Swimmer/Dirt Diver `ContactAttack` goes to what its AttackArea touches |
| `AttackAreaProxyGuard.cs` | Read-only `[ProxyGuard]` instrumentation: who enters a game AttackArea (Body / proxy) |
| `AggroProxyPatches.cs` | Proxy patches (e.g. WallEnemyProjectile) |
| `EnemyAnimatorInyectorPuppetParamsPatch.cs` | NU8: Animator parameter snapshot/apply on puppets |
| `EnemyDamageSpriteMarker.cs` | `[DannoSprite]` marker (attacker visibility/collider vs the damage) |
| `EnemyDamagePatch.cs`, `EnemySpawnPatch.cs`, `BellGhostPuppetGuard.cs`, `JarThrowerPuppetGuard.cs`, `ExecutionSync.cs`, `OrientationProbePatch.cs`, `AnimWireWitness.cs` | Smaller patches/instruments around enemies |

`Players/`: `MainPlayerManager.cs` (sends own position — 0.2 s heartbeat, 0.03 u cutoff — animation, direction), `OtherPlayerManager.cs` (receives them; feeds `EnemySyncManager.NoteRemotePlayerPosition`), `PenitentLifeMarker.cs` (emits `[DannoVita]` inside `Penitent.Damage`), `PlayerDeathSync.cs`, `DeathCorpseFollow.cs`, `LifeGuilt.cs`, `AnimationFixes.cs`, …
`Network/`, `Effects/`, `Bosses/`, `ProgressSync/`, `Host/`, `PvP/`, `Map/`, … complete the mod. `Multiplayer.cs` owns `OnDispose` summaries (e.g. `[DannoPeer] dannoPeer: N inoltri, …`).

`tools/`: `check.ps1`, `deploy-local.ps1`, `verify-patch-targets.ps1` (+ `tools/verify-patch-targets/` Cecil probe), `marker-check.ps1`, `run-headless.ps1`, `compare-headless.ps1`, `install-mod-loader.ps1`, `bench-baseline/`.
`.github/workflows/build.yml`: on tags (and manual dispatch) builds Release, publishes server zips win-x64/linux-x64/osx-x64, runs the headless bench against the baseline, attaches release assets.

Default paths in the maintainer's setup: game `D:\SteamLibrary\steamapps\common\Blasphemous`; build outputs `…/bin/Debug` (client), `…/bin/Debug/net8.0` (server); the server folder installed in the game is `SERVER-COOP`.

### Maintainer's local workspace (not in git)

`D:\Codificando\scratch\` — ~540 files. The important ones:

- `TASKLIST-TESTING.md` — **the single source of truth for testing**. Header = current build, gates and counts; §⓪ = what to fix next; §① = the root-cause story; §② = tasks (Ⓐ…Ⓕ); §③ = verified/closed (do not retest); Ⓟ glossary; §④ = the test sheet for the next session. At the time of writing: 35 voices (27 verified, 6 closed, 0 open, 1 tested, 1 note).
- `TRIAGE-SESSIONE-<n>.md` — one per played session: answers first, then numbers with `file:line` and `t=`. Variants like `TRIAGE-SESSIONE-15-VERIFICHE.md` / `-15B-DANNO-INCROCIATO.md` split a session's questions.
- `REFERTO-<TOPIC>.md` — one per fix/design: cause, design, proofs, regressions, limits, in-game test. Many are cited by comments in the code.
- `MAPPATURA-COOP-ANYTHING-2026-12.md`, `COOP-ANYTHING-PRINCIPI.md`, `TOOLING-DA-ADOTTARE.md` — what we learned from the external reference mod and what we want to adopt.
- `*-check.ps1`, `*-probe.ps1` + `.txt` outputs — probes of method (see §6).
- `_check-*.log`, `_bench-*.log`, `bench-*/` — build/bench logs and runs.
- `INDEX.md` — map of the folder (can lag behind; check dates).
- `full\` and `_il\` — **the only decompiled `Assembly-CSharp`** (2,082 files each). Read the class you need; **never regenerate, overwrite or move them** (a new decompiler pass changes generated names and breaks every `Class.cs:line` citation). `il\Assembly-CSharp.il.txt` is the whole-assembly IL (42 MB) — use it when the C# decompile lies (instruction order, `InitOnly`, never-assigned fields).
- `game-backup\`, `backup-deployed\` — binary backups.

Logs from the maintainer arrive as read-only files under `C:\Users\Drago\.dsh\attachments\v1\files\<2 hex>\<sha256>\<original name>` — read them there or copy to a writable place. When delegating, give the **exact absolute path**.

### External reference

`coop-anything` by cranebeaker (MIT). The up-to-date raw docs are read from GitHub (`raw.githubusercontent.com/cranebeaker/coop-anything/...`); the local folder `D:\Codificando\coop-anything-main\...` is old. Avoid Python/MCP tooling here (not installed / blocked); read raw markdown. Our mapping to those lessons is in `scratch\MAPPATURA-COOP-ANYTHING-2026-12.md`.

### Build & verify commands (from the repo root)

```powershell
pwsh -NoProfile -File .\tools\check.ps1                       # build (--no-incremental) → deploy → Harmony gate → 14 markers → hash game==bin
pwsh -NoProfile -File .\tools\deploy-local.ps1                # copy the build to the game + Harmony gate
pwsh -NoProfile -File .\tools\verify-patch-targets.ps1        # gate only
pwsh -NoProfile -File .\tools\marker-check.ps1 -Dll '<path>' -Marker '[Tempo]'
pwsh -NoProfile -File .\tools\run-headless.ps1 -ServerDir '.\Blasphemous.Multiplayer.Server\bin\Debug\net8.0' -OutDir '.\scratch\bench'
pwsh -NoProfile -File .\tools\compare-headless.ps1 -Before '<old run>' -After '<new run>'
```

- `check.ps1` builds `--no-incremental` (so the warning count is real), deploys, runs the Harmony gate, checks 14 project markers byte-by-byte (UTF-16LE) in the deployed DLL, and compares sha256 of the three DLLs (game vs `bin/Debug`). It stops at the first red.
- The 14 project markers are a fixed list in `check.ps1` (`-Marker`): they prove the deployed DLL is the fresh build. New diagnostic markers do not need to be added to that list; if you change the list, declare it.
- `run-headless.ps1` drives real TCP sockets, no game needed: section A = 42 frames (golden), section B = 3 peers with 12 fan-out assertions.
- Warning baseline: 391 current, 469 constant in `check.ps1`; do not "fix" the constant just to make a number green.

## 4. The working loop

The maintainer describes a symptom (often with session notes) and, when he has played, attaches the **two logs**, one per machine. One turn of the loop:

1. **Read the state.** `git log -1`, `git status`, then `scratch\TASKLIST-TESTING.md` header/§⓪/§②/§③/§④, then the referti of the last fixes. The tasklist is the single source of truth; README numbers can lag.
2. **Triage** (role ANALISTA) — read the logs, produce a short `TRIAGE-SESSIONE-<n>.md`:
   - answer the concrete questions **first**, then the numbers; cite `file:line` and `t=`;
   - align the two clocks by events (`t=` is `Time.time` per machine; the clocks differ by a few seconds);
   - say what is **not** observed, what is not demonstrated, which branch was not exercised ("non osservato" ≠ "non funziona");
   - list regressions: `[Probe]` `exceptions=0` / `loopExceptions=0`, `Ups!`, `NullReference`, crash/OOM, `[CorpseFollow ERR]`, `[Danno] relay`, `All mods disposed!`, `IMPRONTA DIVERSA` (transient ones have `locale=0`), and the fix's own markers;
   - do not fix, do not edit code, do not invent.
3. **Decide.** Fix / instrument / close as not reproducible or accepted. If the cause is not proven, prefer a **marker** over a blind fix. If the fix would change the wire or the golden, say so before writing it. If a symptom is actually the game's own behaviour, write that and close it.
4. **Implement** (role IMPLEMENTATORE) — verify HEAD; read the relevant code and the decompiled game classes; find the narrowest general choke point; add markers that make the result measurable; write the proof; commit; write `REFERTO-<TASK>.md` (cause with file:line, design, proofs PRE/POST, regressions, limits "non provato in gioco", and the **in-game test**: what the maintainer must do and what to read in the log).
5. **Record** (role REDATTORE) — update `TASKLIST-TESTING.md` in place: header, counts, §⓪ state, the task row, §④ tests, "Stato del file" block. Counts must add up; verified/closed items go to §③; history stays. Never rewrite, never delete, never invent: the redattore writes only what the triage/referto measured. The redattore edits only the tasklist.
6. **Playtest** — the maintainer plays a session with a build ≥ HEAD on two machines (host + client) and sends the two logs; the loop returns to step 2. Only now can a voice move 🔧 → ✅. His session notes (scenario, what he saw) accompany the logs.
7. **Close** — when every voice is verified or closed, update the state. The maintainer tags (`<zone>_update` tags) and pushes; release notes live in `scratch\RELEASE-NOTES.md` (English, one line per fix, ≤ ~20 words, hash in parentheses; verification, upgrade notes, known notes).

Status vocabulary in the tasklist:

- ✅ **verificata** — observed in game in a log triage (say which session).
- ✅ **chiusa** — closed without a code fix: no bug of its own / diagnosis / not observable / accepted by the maintainer (record the decision).
- 🔧 **da verificare** — fix in build, not played yet.
- 🔴 **aperta** — known task, not fixed.
- 🧪 **testata** — tested, harmless.
- ⚠️ **nota** — accepted note, not a task (e.g. ⑥ exit crash).

## 5. Agent roles and delegation

Work is split between **subagents** (in DeepSeek Harness: `subagent`, up to 8 in parallel; subagents cannot delegate further — `maxDepth 1` — so every prompt says **"NON delegare: fai tutto tu"**). If your environment has no subagents, run the roles yourself, one after another.

- **ANALISTA** — reads logs only; produces one triage file. Never edits code/tasklist/referti. "SOLA LETTURA".
- **IMPLEMENTATORE** — edits code, runs gate/bench/probes, commits, writes ONE referto. Does not touch the tasklist.
- **REDATTORE** — only edits `TASKLIST-TESTING.md`, incrementally. No code, no referti.
- **ESPLORATORE / STUDIO** — read-only code archaeology or external research before a design decision; output is notes/a mapping, not code.
- You (the lead) keep the state, answer the maintainer in Italian, and decide the next single step (or one small lot).

Prompt ingredients that make a delegation work (use them all):

1. the role and "**NON delegare** (maxDepth 1)";
2. exact environment: repo path, branch, **expected HEAD** (and "verify it"), gates, current golden;
3. exact absolute paths of sources: the logs, `TASKLIST-TESTING.md`, the relevant `REFERTO-*`/`TRIAGE-*`;
4. the observed facts / the maintainer's words (quote them) and the current known state (what is already verified, what was fixed);
5. the concrete questions, numbered; for each: what to count, what to compare, what counts as evidence;
6. hard constraints (read-only, no commit, no protocol change, no Destroy, no per-boss patch, declared gate/golden changes);
7. the product: file name, max lines, structure ("answers at the top, then the numbers"), "cite file:line + t=";
8. the rule: never invent; if something isn't clear, stop, diagnose, and say so;
9. "Rispondi in italiano, conciso."

Example (trimmed):

```text
Sei un ANALISTA. NON delegare (maxDepth 1). SOLA LETTURA sui log. Sessione N sulla build <HEAD>.
FILE: <absolute paths of the two logs> (~x MB: filtra con Select-String)
CONTESTO: scratch\TASKLIST-TESTING.md (test ...) · scratch\REFERTO-...md
RUOLI: G2 = host, Drago = client.
QUELLO CHE L'UTENTE DICE: "<verbatim>"
COSA VERIFICARE: (1) ... (2) ...
PRODOTTO: D:\Codificando\scratch\TRIAGE-SESSIONE-N.md (max 60 righe): risposte secche in cima, poi i numeri
con riga + t=.
VINCOLI: non correggere niente, non fare commit; non inventare.
Rispondi in italiano, conciso.
```

When an agent is inactive and you need another pass, resume it with a message (in DeepSeek Harness: `send_message`) — it keeps its context (used for redattori doing a second small update).

The maintainer's preferences: **few turns**; batch independent fixes in a lot with separate commits; answer in **Italian**, in blocks/tables with ✅/⚠️/🔴, numbers first; explain the mechanism in plain words; do not hide bad news (a leftover residual, a not-observed test, an accepted growth); propose the next step and ask when a decision is his.

## 6. Instruments — how to make a bug measurable

- **Markers.** The mod is opaque at runtime: every claim comes from a marker line. Good marker lines carry: stable identity (full enemy id / `scene@SPAWN@coords` / spawn key), positions, `t=`, and the reason. Prefix families already in use: `[Probe]` (periodic health), `[DannoVita]` (damage to a player), `[DannoPeer]` (forwarded enemy hit), `[DannoSprite]` (attacker visibility/state at damage time), `[ProxyGuard]` (who enters a game AttackArea), `[Aggro]`, `[OwnerHold]`, `[Proprieta'']` (ownership), `[EnemyTick]`, `[EnemyAnim]`, `[Anim]` (state transitions), `[AnimParam]` (Animator parameters), `[Sprite]` (puppet visibility), `[EnemyJoin]`, `[Nascita]`, `[EnemyKill]`, `[Vaso]`, `[Proj]`, `[T15]`, `[BellGhost]`, `[Parete]`, `[Assenza]`, `[Danno]`, `[DannoOwner]`, `[DannoDedup]`… Keep the names and message style.
- **Rate limits and summaries.** Noisy lines get a rate limit; session totals are printed at shutdown and at the end of `Describe()` (e.g. `[DannoPeer] dannoPeer: N inoltri, M scartati, K scartati per stantio`). A labelled counter is worth more than a thousand lines.
- **`[Probe]`** (every 2 s): `exceptions=`, `loopExceptions=`, `frameMs_max=`, `managedMBgc=` (managed memory after `GC.GetTotalMemory(true)` — base at the first report, then every 60 s), counters `announcedDeaths pendingDeaths pendingBirths announcedBirths ids enemies enemyIds consumedSpawns`, `orientFlip`, `gameOrient`, `animRepeat`, `animRestart`, etc. `[Probe]` has no `t=`; duration = samples × 2 s.
  - A forced GC may produce a small periodic `frameMs_max` spike around every 60 s — that is the GC, not a stall. A stall is `frameMs_max > 1000`.
  - Counters that grow monotonically = suspect table; counters that rise and fall / end low = not a leak in that table.
- **Probes of method** (`scratch\*-check.ps1`): the strongest proof available without the game. Extract the *real* method text from the source with regex — **do not copy it** — run it in a small harness, and run the same scenarios **PRE** (old commit's file read from `git show <rev>:<path>`) and **POST**. Reproduce the defect in PRE, show the fix in POST. Pure helper methods (e.g. `JudgeProxyHit`, `AggroWantsRemote`) exist so this is possible: write new rules as pure static methods. Also run the neighbouring fixes' probes as regressions (e.g. NU3 14/14, T15 all PASS, T8-danno-fine 20/20, T18 42/0).
- **Wire probes:** `run-headless.ps1` with `-ExpectFramesSha256` for the golden; for a changed packet, a relay probe showing the new bytes are forwarded verbatim.
- **Log reading:** filter with `Select-String` (logs can be several MB); count with numbers; cite lines; mind the clock offset between machines; `[DannoVita]` is emitted inside `Penitent.Damage`, so a forwarded hit writes two lines by construction (T9 was a measurement artifact, not a double hit). "Non osservato" ≠ "non funziona": say whether the criterion was exercised.
- **The decompiled game** (`scratch\full\`, `scratch\_il\`, `scratch\il\Assembly-CSharp.il.txt`) is how game internals are checked instead of guessed. Cite `Class.cs:line`.

## 7. Invariants and traps (paid for in sessions)

- Unity's `==` is true for destroyed objects: use `ReferenceEquals` for "is this a live Unity object?", `==` only for "did Unity destroy it?" (fixed in `4b0f20e`).
- Deploy all three DLLs together: `PROTOCOL_VERSION` is a `const` inlined in client and server; mixing builds can give a version refusal that looks like a bug.
- A green build is not enough: the Harmony gate + markers + hashes prove the game runs your code. Stale deployment has happened.
- Prefer a guard at the common choke point over per-enemy code: NU10 fixed cross-player damage (WaxCrawler) with a freshness guard in `EnemyHitPeer.Forward` and thereby also covered Dirt Diver (Swimmer), WallEnemyProjectile and bosses.
- Three distinct damage problems — do not conflate them: ⑤ = enemy health written twice (relay not idempotent); T15 = the Swimmer's blind `ContactAttack(local)`; NU10 = a stale proxy hit by an AttackArea and then forwarded.
- Do not reopen closed items without a new measured symptom. "Do not retest what's in §③ LE VERIFICATE": a recurrence is a new task. Residuals that are tracked and accepted: the ③-bis animation reasserts in long walking clips; the "fermo di qualche secondo" on target handover; NU7 (no bug of its own).
- ⑥ = client crash **on exit** (`SendP2PPacket` ← `End()` ← `OnDispose`), after the MainMenu; accepted note, not a task. If it ever happens during a session (not on exit), reopen it.
- T11 (managed memory slow growth, ~+10 MB/17 min after full GC, no stalls) was measured and **accepted** by the maintainer; T3b ("enemy invisible yet harmful") was closed as **not observable in normal conditions** — the `[DannoSprite]` marker stays in build and would catch it.
- Two-machine roles in the maintainer's sessions: **G2 = host, Drago = client** (confirm with the `Host role:` lines in the logs).
- Bench/golden values, gate counts and tasklist counts drift as fixes land: **read them from the live output and the tasklist header, not from old prompts.** README numbers can be stale (it still says 273 targets); `check.ps1` output is the truth.
- The redattore updates in place; the counts are brittle (35 = 27 + 6 + 1 tested + 1 note at the last session): when a voice changes category, recompute and state the sum.
- Session logs may be split across files (a "Fermo sul posto" first part + main session). The maintainer may report a crash at closure (⑥) or a cosmetic issue (green trail of the BellGhost = cosmetic, not in the logs).
- The maintainer's symptom description can be precise on the experience and wrong on the mechanism ("Drago's damage propagates to G2" was actually G2's stale proxy being hit on Drago's machine). Trust the report, verify the path.
- "Appeso alla parete" damage from MudCrawler is often the game's hitbox on a wall-hanging player: all `[DannoVita]` are `su=locale`; forwarded hits carry a `[DannoPeer] APPLIED` at the same `t`, native ones do not. Do not confuse it with cross-damage.
- `managedMB` (no forced GC) is a sawtooth and is garbage for leak reading; `managedMBgc` (after forced GC) is the number that counts.

## 8. Definition of done (per commit / per lot)

- [ ] HEAD verified; branch `main`; working tree clean at the end.
- [ ] Code: smallest general fix; guards in try/catch; no Destroy; protocol untouched (or declared + golden updated + committed).
- [ ] `check.ps1`: **ALL GREEN** — 0 errors, 391 warnings, 279 Harmony targets, 14/14 markers, hashes MATCH.
- [ ] `run-headless.ps1`: 42 frames golden `9ecdfa42…` and B 12/12 (or declared new golden).
- [ ] Probe of method: PRE reproduces / POST passes; regression probes listed.
- [ ] Marker(s) for the in-game verification; log lines named in the referto; summary counters if relevant.
- [ ] Commit(s): one per task, message `fix(scope): …` (Italian, imperative, concise), body explaining cause/proof if useful.
- [ ] `REFERTO-<TASK>.md` in scratch: cause (file:line), design, proofs, regressions, limits, in-game test.
- [ ] Redattore: `TASKLIST-TESTING.md` updated, counts sum to the total, text says 🔧 "da verificare" (not ✅), history preserved.

Release: the maintainer tags `<zone>_update` and pushes; `.github/workflows/build.yml` builds Release, publishes the server zips (win-x64/linux-x64/osx-x64), runs the bench against `tools/bench-baseline/` and attaches the release assets. Release description: `scratch\RELEASE-NOTES.md` (English, one line per fix, ≤ ~20 words, hash in parentheses; verification, upgrade notes, known notes). The client zip is produced by the build and must be attached with the server zips.

## 9. Starting a new chat — the short version

1. Read `AGENTS.md` (this file).
2. Read `scratch\TASKLIST-TESTING.md`: header (counts, build, gates), §⓪ (order), §② (tasks), §③ (verified/closed — do not retest), §④ (test sheet).
3. `git log -1`, `git status` in `D:\Codificando\Blasphemous Seamless`.
4. When the maintainer reports a problem or sends logs: run the loop of §4 — triage first, then fix/instrument/close, then record.
5. Everything important is written down. Do not rely on chat memory: the tasklist, the referti and this file are the memory.

*Snapshot at writing (30 Dec 2026): HEAD `700960b` on `main`; gate 279 · 391 warnings · 14/14 markers; golden 42 frames `9ecdfa42…`; tasklist 35 voices: 27 verified, 6 closed, 0 open, 1 tested (NU2), 1 note (⑥); last verified fix NU10 `700960b`; accepted notes: ⑥ exit crash, T11 memory growth; T3b closed as not observable.*
