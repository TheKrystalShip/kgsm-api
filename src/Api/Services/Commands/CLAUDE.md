# CLAUDE.md — Services/Commands/

The write path — `POST /api/v1/servers/{id}/commands { verb }` → **gate → `202` + job →
the `jobs` SSE topic (`job.patch`) → verify (`server.patch` on settle)**. The contract is frozen in
`PLAN.md §6` (command/job row). This file is the local "what you must not break."

## Locked decisions (do not relitigate)

- **Closed verb set: `start`·`stop`·`restart`·`update`** (`CommandVerb.IsKnown`). Verbs are
  server-defined in `CommandVerb`; a client/model can't invent one. Add new verbs there. The other
  `CommandVerb` constants name jobs started from dedicated routes (install, uninstall, move, backups).
- **`move` has a dedicated route and its own action.** `POST /servers/{id}/move { library }` reuses the
  job machinery (the install/`backup_restore` pattern — the plain verbs are param-less) and takes
  `kgsm:server.move` rather than a lifecycle action, because placement shapes the host. **The engine starts
  the instance once on the new path to confirm it runs there**, so a `server.started` and a
  `server.stopped` land partway through with no bracket around them — a surface reading run-state alone
  flickers "running" mid-move, and the job holding the in-flight slot is the span it should trust instead.
  The controller answers the four refusals it can make from what it already holds (unknown server, a
  library this host does not carry, an offline target, the instance's own library, a running instance);
  **free space is deliberately not one of them** — the engine measures what the instance occupies before
  it copies, and a second measurement here could disagree with the one that decides. `--skip-space-check`
  is not exposed: it is the escape hatch for an operator who has looked at the disk, and a panel button
  that overrides a measurement is how a drive gets filled.
- **`CommandGate` is pure and minimal.** It rejects ONLY the obvious no-ops against the *real observed*
  status (start-when-running / stop-when-stopped). **The engine is the single authority** on what a verb
  does — a subtler-but-impossible transition runs and surfaces as the job's `failed` + kgsm's real error.
  `unknown` status never blocks. **Never fabricate admissibility kgsm doesn't enforce.**
- **`job.state` is the JOB's own lifecycle** (`queued→running→succeeded|failed`), NOT the server's
  status. The affected server's status rides the `servers` topic via `server.patch`; the client derives
  the optimistic display from the verb. (A frozen divergence from the frontend spec's server-shaped example; `PLAN.md §6`.)
- **Jobs are in-memory.** `JobRegistry` holds state; jobs themselves are **not** persisted (no jobs table).
  Don't add one.
- **Provenance stamping, NOT an audit write.** The command path stamps `actor`(bearer identity)+
  `origin`(caller-declared surface) onto `ILifecycleService.Start/Stop/Restart(serverId, actor, origin)`
  so the resulting kgsm event carries who/through-what. The **audit row is written by the event
  consumer (`KgsmAuditConsumer`) from that event echo** — the command path does **NOT** write one (kgsm owns `server.*`
  → no double-write). `CommandRunner.Start(job, actor, origin)` threads them; `ServersController` derives
  `actor` from the JWT (`AuditPrincipal`) and validates `origin` (`ui|assistant|discord|api`, default `api`;
  `system` rejected). Don't add an `AuditService` call here **for lifecycle verbs**.
- **A batch carries its caller's provenance to every member.** `BatchEntity` stores actor, origin and, for an
  assistant's request, `Conversation` and `Attended` (from `EngineBackend.Caller`, so only beside origin
  `assistant`). `BatchWorker` runs each member after the request is gone, so it sets `AssistantRun.Current` from the
  stored run around the member's `RunAsync` and puts it back after; the engine call and the API's own lines for that
  member are then stamped as if the caller had asked for it alone.
- **The outcome with no echo IS recorded, to the API's own journal.** A verb that fails or is refused
  exits non-zero and emits nothing, and a batch member cancelled in the queue never reaches the engine —
  so `CommandRunner`'s `finally` writes `command.failed`/`command.refused` through `ApiJournal`, and the
  batch cancel path writes `command.cancelled` per member. Refused vs failed is keyed on
  `EngineExit.InsufficientMemory` (51), the same constant `BatchWorker` uses. **Never through
  `AuditService`** (it announces, it has no append path) and **never published from the write site** —
  the API tails its own journal and that tail is what announces the row. `update` and `uninstall` are
  excluded (`CommandRunner.EngineRecordsItsOwnFailure`): kgsm emits `server.update.failed`/
  `server.uninstall.failed`, and a second row for a fact a producer already emits is undedupable. A
  refused `move` carries `fromLibrary`/`toLibrary` on that row: the successful move is the engine's own
  `server.moved`, which names the same pair, and the disk somebody could not empty is exactly what they
  come back to.

## Invariants when you touch this

- **One in-flight command per server**, enforced by `JobRegistry`'s atomic slot claim (`_inFlight`).
  A second concurrent command → `409` + the in-flight job id. The slot releases on a terminal state.
- **`CommandRunner` runs the verb off-request in its own DI scope.** It's a singleton; the verb runs on
  a background `Task` that **creates a fresh `IServiceScope` and resolves the transient/process-based
  `ILifecycleService` THERE**. The request scope is gone by the `202`, so capturing a request-scoped
  service is use-after-dispose. **Only the `Job` (value data) crosses the boundary** — never a scoped service.
- **Always settle in `finally`** — a started job must release its slot and emit a terminal `job.patch`
  even on a throw. On settle, **verify** — lifecycle verbs re-read run-state → `server.patch`, built by the shared
  aggregator path, so the patch is byte-identical to the matching REST element.
- **the engine layer only.** Lifecycle goes through `ILifecycleService` (native→watchdog, container→Docker).
  **Never** shell `kgsm.sh` or open the watchdog socket directly (ADR 0017).

## Auth

`POST .../commands` asks the action its verb performs (`ActionIds.ForVerb` — `kgsm:server.start`,
`.stop`, `.restart`, `.update`) at the instance's scope; reading `/servers` grants none of them. The
gate's state-guards are orthogonal to permissions.

## Real-lifecycle caveat

Accurate verify status + reliable stop depend on **`kgsm-watchdog` being up** — without it kgsm
direct-spawns and native run-state tracking is unreliable. The verify path is
correct; it publishes what kgsm reports.
