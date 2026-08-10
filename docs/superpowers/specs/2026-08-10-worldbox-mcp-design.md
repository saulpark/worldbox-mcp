# WorldBox MCP Bridge — Design

Date: 2026-08-10
Status: Approved for planning

## Purpose

Let the user give Claude natural-language instructions during a WorldBox play session
("lanzá una plaga en el reino de los orcos", "subí la tasa de crecimiento") and have
Claude execute them against the running game, reading live world state as needed to
resolve names/IDs before acting.

## Non-goals (v1)

- Camera/UI control (explicitly deprioritized by the user).
- Autonomous/background play — Claude only acts when asked, in the current chat turn.
  No standing loop that watches the game and acts on its own.
- Full coverage of every WorldBox event/power/rule. v1 ships a curated subset (see
  below); more is added later by repeating the same pattern.
- Automated CI testing of the mod or the in-game effects — WorldBox is a GUI game;
  this is manually verified (see Testing).

## Architecture

Two processes, three pieces:

1. **WorldBox mod (`WorldBoxAgentBridge`)** — C#, loaded via NeoModLoader (NML) inside
   the WorldBox process itself.
   - On `init()`, starts a `HttpListener` on `127.0.0.1:8765` (configurable port).
   - Uses NML's public API where it covers what we need; falls back to Harmony
     patches / reflection into `Assembly-CSharp.dll` where it doesn't. **Exact
     internal class/method names are unknown until decompiled — this is
     implementation-time research, not a solved part of this design.**
   - Unity APIs are only safe to call from the main thread, but `HttpListener`
     handles requests on a background thread. The mod enqueues each incoming
     command on a thread-safe queue; `Update()` drains and executes it on the main
     thread, then the HTTP handler returns the result.
   - Endpoints: `GET /health`, `GET /state`, `POST /event`, `POST /rules`.

2. **MCP server** — Node/TypeScript, `@modelcontextprotocol/sdk`, a separate local
   process.
   - Tools: `worldbox_get_state`, `worldbox_trigger_event`, `worldbox_set_rule`,
     `worldbox_list_capabilities` (reports which events/rules are actually
     available — a hook that failed to load at mod `init()` is excluded here, so
     Claude never tries to call something that isn't wired up).
   - Pure translation layer: turns each tool call into an HTTP request to the mod
     and turns the HTTP response back into a tool result/error. No game logic
     lives here — if WorldBox internals change, only the mod needs to change.

3. **Claude Code registration** — the MCP server is added to this project's
   `.mcp.json` (project scope, not global), so the tools only appear when working
   in this folder.

Rationale for the split: the mod is the only piece that needs to know about game
internals; the MCP server only needs to know MCP protocol + HTTP. A WorldBox update
that breaks a hook only requires changing the mod, not the bridge.

## Data flow

Example: "lanzá una plaga en el reino de los orcos"

1. Claude calls `worldbox_get_state` → MCP server does `GET /state` → mod returns a
   JSON snapshot (kingdoms with id/name/race/population/at-war, world tick, active
   disasters) read via reflection off the live game managers.
2. Claude resolves "orcos" against that list to a `kingdomId`. If ambiguous (e.g. two
   orc kingdoms), Claude asks the user which one instead of guessing.
3. Claude calls `worldbox_trigger_event(type="plague", target=kingdomId)` → MCP
   server does `POST /event` with that payload.
4. The mod's HTTP handler re-validates the target still exists (world state can
   change between steps 1 and 3) and enqueues the action.
5. On the next `Update()`, the mod dequeues and executes the real game call.
6. The mod responds `200 {ok: true}` or a `4xx` with a reason, which flows back
   through the MCP server to Claude.
7. Claude reports the actual result to the user based on that response — success is
   never assumed just because no exception was thrown.

Rule: any command that needs an ID (kingdom, actor) goes through `/state` first.
Claude never invents an ID or assumes a spoken name maps 1:1 to a game entity.

## Error handling

| Case | Detected where | Response |
|---|---|---|
| WorldBox not running, or running without the mod loaded | MCP server: connection refused/timeout hitting `127.0.0.1:8765` | Clear tool error ("WorldBox isn't running or the mod didn't load"); no silent retry loop. |
| Invalid target (kingdom/actor no longer exists) | Mod, validating against live state before executing | `400` with a reason, surfaced to the user, not silently retried against a different target. |
| A Harmony/reflection hook fails to attach at `init()` (a WorldBox update changed an internal class) | Mod, at load time | Caught and logged to a local file; the mod keeps running. That capability is excluded from `worldbox_list_capabilities`, so it's never attempted. |
| Two commands arrive concurrently | Mod's thread-safe queue | Processed in arrival order, one at a time — no race on game state. |

General principle: the mod must never be able to crash the game from a malformed
command. Every command execution is wrapped in try/catch that returns an HTTP error
instead of propagating an exception into Unity.

## Testing

- **Mod:** no realistic way to automate testing of a Unity game plugin. Verified
  manually: launch WorldBox with the mod loaded via NML, hit `127.0.0.1:8765`
  directly with `curl` (bypassing the MCP layer, to isolate mod-side bugs), confirm
  the effect visually in-game and via `/state`.
- **MCP server:** this layer is ordinary Node code and gets real unit tests (mocked
  HTTP responses from the mod) covering: each tool builds the right request, and
  each error case (timeout, 4xx) translates to a clear tool error.
- **Integration:** manual checklist, documented in the project README, run once per
  capability — start game + mod + MCP server, invoke each tool from Claude Code,
  confirm the expected in-game effect. Not part of CI; WorldBox is a GUI game.

## v1 scope

Chosen to exercise the full pattern (mod → HTTP → MCP → Claude) with the smallest
set most likely to have simple, discoverable hooks:

- **State read:** kingdoms (id, name, race, population, at-war), world tick/time,
  active disasters.
- **Events (3):** spawn an actor of a given race at a location/kingdom; trigger a
  plague on a kingdom; trigger a natural disaster (e.g. meteor) at a location.
- **Rules (2):** simulation time scale; actor growth/reproduction rate.

More events/rules are added later by repeating this same pattern once it's proven —
not scoped into v1.

## Known risks (not solved by this design)

- WorldBox auto-updates via Steam. An update can rename/restructure the internal
  classes the mod hooks into, breaking a capability. The mod is designed to degrade
  that one capability gracefully (see Error handling) rather than crash, but
  re-fixing a broken hook after a game update is manual follow-up work, not
  something the system recovers from automatically.
- The exact internal API surface (class/method names for spawning, kingdom
  management, global rule fields) is unknown until `Assembly-CSharp.dll` is
  decompiled during implementation. The v1 scope above was chosen to minimize this
  risk, not eliminate it — some items may turn out harder than expected and get
  pushed to a follow-up.
