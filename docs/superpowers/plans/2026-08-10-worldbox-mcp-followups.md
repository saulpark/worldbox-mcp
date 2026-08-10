# WorldBox MCP Bridge — Follow-up Fixes (post-v1 review)

Date: 2026-08-10
Source: findings from the final whole-branch review of `implement-mcp-bridge` (PR #1),
deferred at merge time. Full original review text is in `.superpowers/sdd/progress.md`
on that branch. This document restates each item as a concrete fix so it can be
implemented without re-deriving the reasoning.

**Workflow note for this round:** batched to minimize WorldBox relaunches. Batch A
(MCP server only) needs no game at all — `npm test` covers it. Batch B (mod code)
is deployed together and verified with **one** relaunch + one consolidated curl pass
covering everything in the batch, not one relaunch per fix. Batch C is docs-only.

## Batch A — MCP server (no game restart needed, `npm test` only)

### A1. Timeout inversion between MCP client and mod

**Problem:** `mcp-server/src/httpClient.ts`'s `WorldBoxClient` defaults `timeoutMs` to
`3000`, but the mod's `HttpServer.cs` waits up to `5000`ms for the main thread
(`command.Done.Wait(TimeSpan.FromSeconds(5))`) before returning its own `504`. The
client always aborts first, so the mod's `504` path is dead code from the MCP side,
and — worse — `httpClient.ts`'s single `catch` block folds *every* fetch rejection,
including `AbortError`, into `WorldBoxUnavailableError` with the message "WorldBox no
está corriendo o el mod no cargó". A slow-but-working main thread produces "isn't
running" while the command may still execute a moment later.

**Fix:**
- `mcp-server/src/httpClient.ts`: raise the default `timeoutMs` to `8000` (above the
  mod's 5000ms internal timeout, with headroom for network/process overhead).
- In the `catch` block of `request()`, branch on `(err as Error)?.name === "AbortError"`
  before falling into the generic unavailable case. On abort, throw a distinct message:
  `"WorldBox no respondió a tiempo (el comando puede haberse ejecutado igual)"` — still
  a `WorldBoxUnavailableError` (no new error class needed, tools already handle that
  type), just a different `.message`.
- Add a test in `httpClient.test.ts` that simulates a slow stub server (delay response
  past a short `timeoutMs`) and asserts the resulting error message mentions the
  distinct "no respondió a tiempo" text, not the generic one.

### A2. Tool error-handling asymmetry

**Problem:** `triggerEvent.ts` and `setRule.ts` both wrap their `client.post()` call in
try/catch and return `{content, isError: true}` on `WorldBoxUnavailableError`/
`WorldBoxRequestError`. `getState.ts` and `listCapabilities.ts` have no try/catch at
all — an error from `client.get()` propagates as a thrown exception instead. The MCP
SDK does catch handler throws into an error response, so this doesn't crash anything,
but it's an untested, inconsistent path, and the README's own checklist explicitly
exercises `worldbox_get_state` against a stopped game expecting "a clear error."

**Fix:** give `getState.ts` and `listCapabilities.ts` the same shape as
`triggerEvent.ts`/`setRule.ts`:
```typescript
export async function getStateHandler(client: WorldBoxClient) {
  try {
    const state = (await client.get("/state")) as WorldState;
    return { content: [{ type: "text" as const, text: JSON.stringify(state, null, 2) }] };
  } catch (err) {
    if (err instanceof WorldBoxUnavailableError || err instanceof WorldBoxRequestError) {
      return { content: [{ type: "text" as const, text: err.message }], isError: true };
    }
    throw err;
  }
}
```
(same pattern for `listCapabilitiesHandler`, wrapping the `CapabilitiesResponse` cast).
Add one error-path test to each of `getState.test.ts` and `listCapabilities.test.ts`,
mirroring `triggerEvent.test.ts`'s existing error tests (fake client whose `get` throws
`WorldBoxUnavailableError`/`WorldBoxRequestError`, assert `isError: true` and the
message surfaces).

### A3. Document `WORLDBOX_BRIDGE_URL`

**Problem:** `index.ts` reads `process.env.WORLDBOX_BRIDGE_URL`, set in `.mcp.json`,
but the README never mentions it exists or why you'd change it.

**Fix:** one sentence in README's Setup section: `WORLDBOX_BRIDGE_URL` (set in
`.mcp.json`, default `http://127.0.0.1:8765`) overrides where the MCP server looks for
the mod's HTTP bridge — only needed if the mod's port is changed from the default.

### A4. `race` value discoverability

**Problem:** `triggerEvent.ts`'s `race` field is `z.string().optional()` with no hint
about valid values; an invalid race id surfaces as an opaque `500` from the game.

**Fix:** extend the field's `.describe()` text: `"required when type is spawn_actor —
use the race string from worldbox_get_state's kingdoms[].race (e.g. \"human\",
\"elf\")"`.

## Batch B — Mod code (one relaunch, one consolidated curl pass)

### B1. Extract shared kingdom→capital→tile resolution

**Problem:** `SpawnActorHook.cs`, `PlagueHook.cs`, `DisasterHook.cs` each duplicate the
same ~15 lines verbatim: parse `target` as a kingdom id, look it up, guard
`capital == null`, resolve the tile. The plan's own Global Constraints say more events
will repeat this pattern — a fourth copy is exactly the point where errors between
copies start to drift.

**Fix:** create `mod/WorldBoxAgentBridge/Code/Hooks/TargetResolver.cs`:
```csharp
namespace WorldBoxAgentBridge.Hooks
{
    public static class TargetResolver
    {
        public static bool TryResolveTile(BridgeCommand command, string target, out WorldTile tile)
        {
            tile = null;
            if (!long.TryParse(target, out var kingdomId))
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"target must be a kingdom id from /state\"}";
                return false;
            }

            var kingdom = World.world.kingdoms.get(kingdomId);
            if (kingdom == null || kingdom.capital == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"kingdom not found or has no capital\"}";
                return false;
            }

            tile = kingdom.capital.getTile();
            return true;
        }
    }
}
```
Then each of the three hooks shrinks to its distinctive action line, e.g.
`SpawnActorHook.Handle`:
```csharp
public static void Handle(BridgeCommand command, string target, string race)
{
    if (string.IsNullOrEmpty(race))
    {
        command.StatusCode = 400;
        command.ResultJson = "{\"ok\":false,\"reason\":\"race is required for spawn_actor\"}";
        return;
    }
    if (!TargetResolver.TryResolveTile(command, target, out var tile)) return;

    var actor = World.world.units.createNewUnit(race, tile, pAdultAge: true);
    actor.joinKingdom(World.world.kingdoms.get(long.Parse(target)));
    command.StatusCode = 200;
    command.ResultJson = "{\"ok\":true}";
}
```
Note `joinKingdom` still needs the `Kingdom` object, not just the tile — either have
`TryResolveTile` take an `out Kingdom kingdom` param too (rename to
`TryResolveTarget(BridgeCommand, string, out Kingdom kingdom, out WorldTile tile)`) so
all three hooks that need the kingdom object (spawn_actor needs it for `joinKingdom`;
plague/disaster only need the tile) can use one shared signature — prefer this over two
near-duplicate resolver methods. Adjust `PlagueHook`/`DisasterHook` to ignore the unused
`out kingdom` param.

### B2. Consistent JSON serialization

**Problem:** three different hand-rolled JSON writers exist: `Capabilities.ToJson()`
(no escaping — safe, fixed keys), `StateHook.EscapeJson` (handles `\` and `"` only),
`CommandQueue.cs`'s exception-message escaping (`.Replace("\"", "'")` only, drops
backslashes/control chars). `Newtonsoft.Json` is already referenced and already used
for parsing requests (Tasks 14/17) — it should be used for writing responses too.

**Fix:** in each of `Capabilities.cs`, `StateHook.cs`, `CommandQueue.cs`, replace the
hand-rolled `StringBuilder`/string-concat JSON construction with
`Newtonsoft.Json.JsonConvert.SerializeObject(anonymousOrPlainObject)`. E.g.
`StateHook.Handle` builds a `List<object>` of anonymous
`new { id, name, race, population, atWar }` and serializes the whole state object in
one call; `CommandQueue`'s catch block becomes
`JsonConvert.SerializeObject(new { ok = false, reason = ex.Message })`. Keep the
existing response *shape* identical (same field names, same types) — this is a JSON
generation refactor, not a schema change; the four earlier tasks' curl-verified JSON
output should be byte-for-byte the same modulo whitespace.

### B3. HTTP method validation + malformed-JSON handling

**Problem:** `HttpServer.cs` maps `path → kind` regardless of HTTP method — a `GET
/event` produces `body = ""`, `Main.Dispatch`'s `JObject.Parse("")` throws, and the
existing `CommandQueue` catch-all turns that into an unhelpful generic `500`. Same for
a POST with malformed JSON.

**Fix:** in `HttpServer.HandleRequest`, after mapping `kind`, reject method mismatches
before enqueueing: `/health`/`/state`/`/capabilities` require `GET`,
`/event`/`/rules` require `POST` — on mismatch, `WriteJson(ctx, 405,
"{\"ok\":false,\"reason\":\"method not allowed\"}")` and return. In `Main.Dispatch`'s
`"event"`/`"rules"` cases, wrap the `JObject.Parse(command.Body)` call in its own
try/catch and set `400 {"ok":false,"reason":"malformed JSON body"}` on failure, instead
of letting it fall into `CommandQueue`'s generic `500` handler.

### B4. Consistent "no world loaded" handling

**Problem:** `RulesHook.cs` has a clean `Config.time_scale_asset == null` → `400`
guard. `StateHook.cs` and the three event hooks dereference `World.world.*` with no
guard — if a request lands before a world finishes loading, they'd surface a raw
`NullReferenceException` message as a generic `500` via `CommandQueue`'s catch-all,
rather than a clean `400`.

**Fix:** add `if (World.world == null) { command.StatusCode = 400; command.ResultJson =
"{\"ok\":false,\"reason\":\"no world loaded yet\"}"; return; }` as the first line of
`StateHook.Handle` and — once B1 lands — inside `TargetResolver.TryResolveTile`/
`TryResolveTarget` (covers all three event hooks in one place instead of three).

### B5. Resource cleanup

**Problem:** `BridgeCommand.Done` (a `ManualResetEventSlim`) is never disposed;
`HttpServer.Stop()` calls `_listener.Stop()` without `Close()` or joining `_thread`.
Inconsequential at normal process exit, would matter if the mod is ever hot-reloaded
in-place (NML doesn't currently support that, but worth not leaving a known leak).

**Fix:** in `CommandQueue.DrainOnMainThread`'s `finally` block, after `command.Done.Set()`,
schedule disposal — simplest correct approach is `command.Done.Dispose()` right after
`Set()` **only if** nothing else still references `command.Done.Wait(...)` concurrently;
since `HandleRequest` already returned control to `WriteJson` by the time `Set()` fires
from the main thread in the normal flow, add `command.Done.Dispose()` immediately after
`WriteJson` finishes in `HttpServer.HandleRequest`, not in `CommandQueue` (the HTTP
thread owns the wait, so it should own the disposal after it's done waiting). In
`HttpServer.Stop()`, add `_listener.Close();` after `_listener.Stop();`, and
`_thread?.Join(TimeSpan.FromSeconds(2));` to avoid an orphaned background thread past
`OnDestroy()`.

## Batch C — docs only (no code, no restart)

### C1. devcheck portability note

Add to README's Setup step 1: "`mod/devcheck`'s `.csproj` hardcodes this machine's
WorldBox install path for local typechecking — it's optional tooling, not required to
deploy (NML compiles the real `Code/` folder itself at launch). On another machine,
either skip `dotnet build` in `devcheck/` or update the five `HintPath` entries first."

### C2. Capabilities semantics note

Add to README (or a short paragraph in the plan's Global Constraints): "`loaded: true`
in `worldbox_list_capabilities` means the capability's code exists in `Main.cs`'s
dispatch and the mod compiled successfully — it does **not** mean per-capability
degradation the way the original design spec's error-handling table describes. Under
NML's compile-the-whole-folder-at-launch model, a broken hook fails the *entire* mod's
compile, not just one capability; there's no way to catch a single hook's compile
failure and keep the rest running. If a future WorldBox update breaks e.g.
`Meteorite.spawnMeteoriteDisaster`, the whole bridge goes down until that line is fixed,
not just `event.disaster`."
