# WorldBox Terraforming Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a `worldbox_terraform` MCP tool that paints a tile's terrain type or
raises/lowers its height by coordinate, and expose map dimensions in `/state` so
Claude knows valid coordinates before calling it.

**Architecture:** Extends the existing worldbox-mcp bridge (no new processes). One new
MCP tool (`mcp-server/src/tools/terraform.ts`) POSTs to one new mod endpoint
(`/terraform` → `TerraformHook.cs`), following the exact patterns already established
by `triggerEvent`/`SpawnActorHook` et al. `StateHook.cs` gains two fields.

**Tech Stack:** Same as the base project — C#/NML mod, Node/TypeScript MCP server,
Newtonsoft.Json for the mod's JSON.

## Global Constraints

(Carried over from the base project's plan — still binding.)

- The mod's HTTP listener binds only to `127.0.0.1`. This plan adds no new binding.
- No CI automation for the mod or in-game visual effects — those are manual, curl-based
  checklists, batched into as few WorldBox relaunches as possible per the established
  workflow (implement everything in a round, deploy once, verify once).
- Node ≥20 required.
- The mod must never let an exception reach Unity uncaught — every command execution
  wrapped in try/catch (already provided by `CommandQueue.DrainOnMainThread`; this plan
  adds one more hook that runs through it).
- JSON on the mod side is built via `Newtonsoft.Json.JsonConvert.SerializeObject` /
  parsed via `Newtonsoft.Json.Linq.JObject.Parse` — established in the base project
  after finding `System.Text.Json` isn't available to a deployed mod.

## A note on Task 6

Task 5 (`TerraformHook.cs`) uses `World.world.GetTile`, `AssetManager.powers.get`,
`AssetManager.powers.drawTiles`, `AssetManager.powers.drawShovelPlus`,
`AssetManager.powers.drawShovelMinus` — all confirmed via decompiling
`Assembly-CSharp-Publicized.dll` (recorded in
`docs/superpowers/plans/findings-worldbox-internals.md` under `## terraform`). One
thing was **not** confirmed by that investigation: whether `GetTile` returns `null` or
throws for out-of-bounds coordinates. Task 5's code assumes `null` (per the design
spec's stated risk); Task 6's live verification step is where this gets proven — if
it throws instead, `CommandQueue`'s existing catch-all still makes it safe (a `500`
instead of the intended clean `400`), so nothing crashes either way, but if Task 6's
verification shows a `500` instead of `400` for an out-of-bounds request, that's a
known, pre-flagged follow-up, not a surprise bug.

---

## Task 1: `worldbox_terraform` MCP tool

**Files:**
- Create: `mcp-server/src/tools/terraform.ts`
- Test: `mcp-server/test/terraform.test.ts`

**Interfaces:**
- Consumes: `WorldBoxClient`, `WorldBoxUnavailableError`, `WorldBoxRequestError` from `mcp-server/src/httpClient.ts` (existing).
- Produces: `terraformInputShape` (zod shape), `terraformHandler(client: WorldBoxClient, input: TerraformInput): Promise<{content: [{type:"text";text:string}]; isError?: boolean}>` — used by Task 2.

- [ ] **Step 1: Write the failing tests**

Create `mcp-server/test/terraform.test.ts`:

```typescript
import { test } from "node:test";
import assert from "node:assert/strict";
import { terraformHandler } from "../src/tools/terraform.js";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../src/httpClient.js";

test("terraformHandler returns success content on 200", async () => {
  const fakeClient = {
    post: async (path: string, body: unknown) => {
      assert.equal(path, "/terraform");
      assert.deepEqual(body, { x: 12, y: 8, action: "set_tile_type", tileType: "tile_mountains" });
      return { ok: true };
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, {
    x: 12,
    y: 8,
    action: "set_tile_type",
    tileType: "tile_mountains",
  });
  assert.equal(result.isError, undefined);
  assert.match(result.content[0].text, /"ok":true/);
});

test("terraformHandler works for raise/lower without a tileType", async () => {
  const fakeClient = {
    post: async (path: string, body: unknown) => {
      assert.equal(path, "/terraform");
      assert.deepEqual(body, { x: 3, y: 3, action: "raise" });
      return { ok: true };
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, { x: 3, y: 3, action: "raise" });
  assert.equal(result.isError, undefined);
  assert.match(result.content[0].text, /"ok":true/);
});

test("terraformHandler surfaces WorldBoxRequestError as isError without throwing", async () => {
  const fakeClient = {
    post: async () => {
      throw new WorldBoxRequestError("WorldBox rechazó el comando: unknown tile type", 400, "unknown tile type");
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, { x: 12, y: 8, action: "set_tile_type", tileType: "bogus" });
  assert.equal(result.isError, true);
  assert.match(result.content[0].text, /unknown tile type/);
});

test("terraformHandler surfaces WorldBoxUnavailableError as isError without throwing", async () => {
  const fakeClient = {
    post: async () => {
      throw new WorldBoxUnavailableError("WorldBox no está corriendo o el mod no cargó");
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, { x: 0, y: 0, action: "raise" });
  assert.equal(result.isError, true);
  assert.match(result.content[0].text, /no está corriendo/);
});
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `cd mcp-server && npm test`
Expected: FAIL — `Cannot find module '../src/tools/terraform.js'`

- [ ] **Step 3: Create `mcp-server/src/tools/terraform.ts`**

```typescript
import { z } from "zod";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../httpClient.js";

export const terraformInputShape = {
  x: z.number().int(),
  y: z.number().int(),
  action: z.enum(["set_tile_type", "raise", "lower"]),
  tileType: z
    .string()
    .optional()
    .describe(
      "required when action is set_tile_type — one of: tile_deep_ocean, tile_close_ocean, tile_shallow_waters, tile_sand, tile_soil, tile_high_soil, tile_hills, tile_mountains, tile_summit"
    ),
};

interface TerraformInput {
  x: number;
  y: number;
  action: "set_tile_type" | "raise" | "lower";
  tileType?: string;
}

export async function terraformHandler(client: WorldBoxClient, input: TerraformInput) {
  try {
    const result = await client.post("/terraform", input);
    return { content: [{ type: "text" as const, text: JSON.stringify(result) }] };
  } catch (err) {
    if (err instanceof WorldBoxUnavailableError || err instanceof WorldBoxRequestError) {
      return { content: [{ type: "text" as const, text: err.message }], isError: true };
    }
    throw err;
  }
}
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `cd mcp-server && npm test`
Expected: PASS — 4 new tests, full suite (18 total) green

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/tools/terraform.ts mcp-server/test/terraform.test.ts
git commit -m "feat: add worldbox_terraform tool"
```

---

## Task 2: Wire `worldbox_terraform` into the MCP entrypoint

**Files:**
- Modify: `mcp-server/src/index.ts`

**Interfaces:**
- Consumes: `terraformInputShape`, `terraformHandler` (Task 1)

- [ ] **Step 1: Modify `mcp-server/src/index.ts`**

Add the import alongside the existing tool imports:

```typescript
import { terraformInputShape, terraformHandler } from "./tools/terraform.js";
```

Add the registration after the existing `worldbox_list_capabilities` registration, before `const transport = new StdioServerTransport();`:

```typescript
server.tool(
  "worldbox_terraform",
  "Reshape terrain at a specific map tile: paint its terrain type (set_tile_type, needs tileType) or raise/lower its height by one increment per call. Check worldbox_get_state's mapWidth/mapHeight first — x/y outside that range returns an error.",
  terraformInputShape,
  (input) => terraformHandler(client, input)
);
```

- [ ] **Step 2: Build and smoke-test**

Run: `cd mcp-server && npm run build`
Expected: no TypeScript errors.

Run: `cd mcp-server && echo '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}' | node dist/index.js`
Expected: the JSON-RPC response now lists 5 tools, including `worldbox_terraform` with
its `x`/`y`/`action`/`tileType` input schema.

- [ ] **Step 3: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/index.ts
git commit -m "feat: wire worldbox_terraform into MCP entrypoint"
```

---

## Task 3: Add `mapWidth`/`mapHeight` to the `WorldState` type

**Files:**
- Modify: `mcp-server/src/types.ts`

**Interfaces:**
- Produces: `WorldState` now includes `mapWidth: number`, `mapHeight: number` — consumed by `getState.ts` (already generic — no code change needed there, only the type changes) and by whatever reads `worldbox_get_state`'s output.

- [ ] **Step 1: Modify `mcp-server/src/types.ts`**

```typescript
export interface WorldState {
  kingdoms: Kingdom[];
  tick: number;
  activeDisasters: string[];
  mapWidth: number;
  mapHeight: number;
}
```

(Only the `WorldState` interface changes — `Kingdom`, `Capability`, `CapabilitiesResponse` stay as they are.)

- [ ] **Step 2: Verify it compiles**

Run: `cd mcp-server && npx tsc -p tsconfig.json --noEmit`
Expected: no errors. (`getState.ts` casts the mod's response `as WorldState` — adding
required fields to the interface doesn't break that cast at compile time since it's an
`as` assertion, not a structural check; this step just confirms nothing else in the
codebase constructs a `WorldState` object literal that would now be missing fields.)

- [ ] **Step 3: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/types.ts
git commit -m "feat: add mapWidth/mapHeight to WorldState type"
```

---

## Task 4: Add `mapWidth`/`mapHeight` to `/state`

**Files:**
- Modify: `mod/WorldBoxAgentBridge/Code/Hooks/StateHook.cs`

**Interfaces:**
- Produces: `/state`'s JSON response now includes `mapWidth`, `mapHeight` (both `int`) — the MCP-side counterpart is Task 3, already done.

- [ ] **Step 1: Modify `mod/WorldBoxAgentBridge/Code/Hooks/StateHook.cs`**

Current file (for reference — this is what Task 5 of the base project's Batch B left
it as):

```csharp
using System.Collections.Generic;
using Newtonsoft.Json;

namespace WorldBoxAgentBridge.Hooks
{
    public static class StateHook
    {
        public static void Handle(BridgeCommand command)
        {
            if (World.world == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"no world loaded yet\"}";
                return;
            }

            var kingdoms = new List<object>();
            foreach (var kingdom in World.world.kingdoms.list)
            {
                kingdoms.Add(new
                {
                    id = kingdom.getID().ToString(),
                    name = kingdom.data.name ?? "",
                    race = kingdom.data.original_actor_asset ?? "",
                    population = kingdom.getPopulationTotal(),
                    atWar = kingdom.hasEnemies()
                });
            }

            var payload = new
            {
                kingdoms,
                tick = World.world.map_stats.history_current_year,
                activeDisasters = new object[0]
            };

            command.StatusCode = 200;
            command.ResultJson = JsonConvert.SerializeObject(payload);
        }
    }
}
```

Replace the `payload` construction with:

```csharp
            var payload = new
            {
                kingdoms,
                tick = World.world.map_stats.history_current_year,
                activeDisasters = new object[0],
                mapWidth = World.world.tiles_map.GetLength(0),
                mapHeight = World.world.tiles_map.GetLength(1)
            };
```

(Everything else in the file — the `World.world == null` guard, the `kingdoms` loop —
is unchanged.)

- [ ] **Step 2: Typecheck**

Run: `cd mod/devcheck && dotnet build`
Expected: 0 errors.

- [ ] **Step 3: Commit**

(No deploy yet — batched with Task 5's deploy in Task 6, per the project's
minimize-relaunches workflow.)

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Hooks/StateHook.cs
git commit -m "feat: add mapWidth/mapHeight to /state"
```

---

## Task 5: `TerraformHook.cs` + wiring

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/Hooks/TerraformHook.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/HttpServer.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Capabilities.cs`

**Interfaces:**
- Consumes: `BridgeCommand`, `Capabilities` (existing), `World.world.GetTile`,
  `AssetManager.powers.get`/`.drawTiles`/`.drawShovelPlus`/`.drawShovelMinus` (found by
  decompiling — see the plan header's note and
  `docs/superpowers/plans/findings-worldbox-internals.md`'s `## terraform` section).
- Produces: `TerraformHook.Handle(BridgeCommand command)` — dispatched for
  `command.Kind == "terraform"`.

- [ ] **Step 1: Create `mod/WorldBoxAgentBridge/Code/Hooks/TerraformHook.cs`**

```csharp
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace WorldBoxAgentBridge.Hooks
{
    public static class TerraformHook
    {
        private static readonly HashSet<string> ValidTileTypes = new HashSet<string>
        {
            "tile_deep_ocean", "tile_close_ocean", "tile_shallow_waters", "tile_sand",
            "tile_soil", "tile_high_soil", "tile_hills", "tile_mountains", "tile_summit"
        };

        private static bool IsValidTileType(string tileType)
        {
            return ValidTileTypes.Contains(tileType);
        }

        public static void Handle(BridgeCommand command)
        {
            if (World.world == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"no world loaded yet\"}";
                return;
            }

            int x, y;
            string action, tileType;
            try
            {
                var body = JObject.Parse(command.Body);
                if (body["x"] == null || body["y"] == null)
                {
                    command.StatusCode = 400;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"x and y are required\"}";
                    return;
                }
                x = body.Value<int>("x");
                y = body.Value<int>("y");
                action = body.Value<string>("action");
                tileType = body.Value<string>("tileType");
            }
            catch (Exception)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"malformed JSON body\"}";
                return;
            }

            var tile = World.world.GetTile(x, y);
            if (tile == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"coordinates out of bounds\"}";
                return;
            }

            switch (action)
            {
                case "set_tile_type":
                    if (string.IsNullOrEmpty(tileType))
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"tileType is required for set_tile_type\"}";
                        return;
                    }
                    if (!IsValidTileType(tileType))
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"unknown tile type\"}";
                        return;
                    }
                    AssetManager.powers.drawTiles(tile, tileType);
                    break;
                case "raise":
                    AssetManager.powers.drawShovelPlus(tile, "shovel_plus");
                    break;
                case "lower":
                    AssetManager.powers.drawShovelMinus(tile, "shovel_minus");
                    break;
                default:
                    command.StatusCode = 400;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"unknown terraform action\"}";
                    return;
            }

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
```

- [ ] **Step 2: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`**

Add `Capabilities.MarkLoaded("terraform", true);` to `Awake()`, immediately after the
existing `Capabilities.MarkLoaded("rules.time_scale", true);` line:

```csharp
            Capabilities.MarkLoaded("rules.time_scale", true);
            Capabilities.MarkLoaded("terraform", true);
```

Add a `case "terraform":` to the `switch (command.Kind)` in `Dispatch`, immediately
after the existing `case "state":` block:

```csharp
                case "state":
                    Hooks.StateHook.Handle(command);
                    break;
                case "terraform":
                    Hooks.TerraformHook.Handle(command);
                    break;
```

- [ ] **Step 3: Modify `mod/WorldBoxAgentBridge/Code/HttpServer.cs`**

Add `/terraform` to the path→kind switch in `HandleRequest`, alongside the existing
`/event`/`/rules` entries:

```csharp
                case "/health": kind = "health"; requiredMethod = "GET"; break;
                case "/state": kind = "state"; requiredMethod = "GET"; break;
                case "/capabilities": kind = "capabilities"; requiredMethod = "GET"; break;
                case "/event": kind = "event"; requiredMethod = "POST"; break;
                case "/rules": kind = "rules"; requiredMethod = "POST"; break;
                case "/terraform": kind = "terraform"; requiredMethod = "POST"; break;
                default: kind = null; requiredMethod = null; break;
```

- [ ] **Step 4: Modify `mod/WorldBoxAgentBridge/Code/Capabilities.cs`**

Add `"terraform"` to the `_loaded` dictionary initializer, alongside the existing keys:

```csharp
        private static readonly Dictionary<string, bool> _loaded = new Dictionary<string, bool>
        {
            { "state", false },
            { "event.spawn_actor", false },
            { "event.plague", false },
            { "event.disaster", false },
            { "rules.time_scale", false },
            { "rules.growth_rate", false },
            { "terraform", false },
        };
```

- [ ] **Step 5: Typecheck**

Run: `cd mod/devcheck && dotnet build`
Expected: 0 errors.

- [ ] **Step 6: Commit**

(Still no deploy — Task 6 deploys Tasks 4 and 5 together in one relaunch.)

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Hooks/TerraformHook.cs mod/WorldBoxAgentBridge/Code/Main.cs mod/WorldBoxAgentBridge/Code/HttpServer.cs mod/WorldBoxAgentBridge/Code/Capabilities.cs
git commit -m "feat: implement terraform endpoint (set_tile_type, raise, lower)"
```

---

## Task 6: Deploy, one relaunch, consolidated verification, README

**Files:**
- Modify: `README.md`

**Interfaces:**
- Consumes: everything from Tasks 1–5.
- Produces: nothing consumed by later tasks — terminal task for this plan.

- [ ] **Step 1: Deploy the accumulated `Code/` changes (Tasks 4 and 5) in one copy**

```bash
DEST="$HOME/Library/Application Support/Steam/steamapps/common/WorldBox/Mods/WorldBoxAgentBridge"
cp -R mod/WorldBoxAgentBridge/Code/. "$DEST/Code/"
```

Ask the user to relaunch WorldBox once (with a world loaded that has at least one
kingdom, for the pre-existing checklist items this task also re-verifies).

- [ ] **Step 2: Verify compile + `/state`'s new fields**

```bash
tail -50 "$HOME/Library/Logs/mkarpenko/WorldBox/Player.log" | grep -i "WorldBoxAgentBridge\|error"
```
Expected: `Compile Mod WorldBoxAgentBridge` with no errors, `[WorldBoxAgentBridge]
listening on 127.0.0.1:8765`.

```bash
curl -s http://127.0.0.1:8765/state
```
Expected: existing `kingdoms`/`tick`/`activeDisasters` fields unchanged, plus new
`mapWidth`/`mapHeight` as positive integers.

```bash
curl -s http://127.0.0.1:8765/capabilities
```
Expected: `terraform: true` alongside the five pre-existing `true` capabilities and
`rules.growth_rate: false`.

- [ ] **Step 3: Verify `set_tile_type`**

Pick an in-bounds coordinate from Step 2's `mapWidth`/`mapHeight` (e.g. `(5, 5)`):

```bash
curl -s -X POST http://127.0.0.1:8765/terraform -d '{"x":5,"y":5,"action":"set_tile_type","tileType":"tile_mountains"}'
```
Expected: `{"ok":true}`, and the tile at `(5, 5)` visibly becomes mountainous in-game.

- [ ] **Step 4: Verify `raise`/`lower`**

```bash
curl -s -X POST http://127.0.0.1:8765/terraform -d '{"x":5,"y":5,"action":"raise"}'
curl -s -X POST http://127.0.0.1:8765/terraform -d '{"x":5,"y":5,"action":"lower"}'
```
Expected: both `{"ok":true}`, with a small, visible height change in-game after each
call (confirms the per-call increment is real and not a no-op — this is the plan's
flagged unknown from the design spec's Known Risks).

- [ ] **Step 5: Verify error paths**

```bash
curl -s -X POST http://127.0.0.1:8765/terraform -d '{"x":5,"y":5,"action":"set_tile_type"}'
```
Expected: `400 {"ok":false,"reason":"tileType is required for set_tile_type"}`.

```bash
curl -s -X POST http://127.0.0.1:8765/terraform -d '{"x":5,"y":5,"action":"set_tile_type","tileType":"not_a_real_tile_type"}'
```
Expected: `400 {"ok":false,"reason":"unknown tile type"}`.

```bash
curl -s -X POST http://127.0.0.1:8765/terraform -d '{"x":999999,"y":999999,"action":"raise"}'
```
Expected: `400 {"ok":false,"reason":"coordinates out of bounds"}`. If this instead
returns `500`, that confirms the plan header's flagged unknown (`GetTile` throws
rather than returning `null` for out-of-range coordinates) — note it in the commit
message for this task and treat tightening it as a follow-up, not a blocker.

```bash
curl -s -X POST http://127.0.0.1:8765/terraform -d '{"x":5,"y":5,"action":"spin_around"}'
```
Expected: `400 {"ok":false,"reason":"unknown terraform action"}`.

- [ ] **Step 6: Re-verify pre-existing endpoints are unaffected**

```bash
curl -s http://127.0.0.1:8765/health
curl -s -X POST http://127.0.0.1:8765/event -d '{"type":"spawn_actor","target":"1","race":"human"}'
curl -s -X POST http://127.0.0.1:8765/rules -d '{"param":"time_scale","value":2}'
```
Expected: all three behave exactly as before this plan (per the base project's README
checklist) — `{"ok":true}` for health, actor spawns/population increases, time scale
changes.

- [ ] **Step 7: Update `README.md`**

Add a bullet to the `## Manual integration checklist` section, after the existing
`worldbox_set_rule` checklist items:

```markdown
- [ ] `worldbox_terraform` with `action: set_tile_type` → tile visibly changes terrain
      type in-game
- [ ] `worldbox_terraform` with `action: raise`/`lower` → tile height visibly changes
- [ ] `worldbox_terraform` with an out-of-bounds `x`/`y` or an unknown `tileType` →
      clean 400, not a crash or a silent no-op
```

Add one sentence to the `## Known limitations` section:

```markdown
- **`worldbox_terraform`'s `raise`/`lower` are per-call increments, not an absolute
  height.** No "set height to N" API was found in the game — each call nudges height
  by one small step. Claude has no feedback signal for how much a call actually
  changed (no per-tile height field exists in `/state`), only that the call succeeded.
```

- [ ] **Step 8: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add README.md
git commit -m "docs: document worldbox_terraform in the integration checklist"
```
