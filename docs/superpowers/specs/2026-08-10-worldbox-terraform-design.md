# WorldBox Terraforming — Design

Date: 2026-08-10
Status: Approved for planning
Builds on: `2026-08-10-worldbox-mcp-design.md` (v1 bridge — mod + MCP server, already shipped)

## Purpose

Let Claude reshape terrain in a running WorldBox game: paint a tile's biome/terrain
type (sand, soil, hills, mountains, ocean depth, etc.) and raise or lower a tile's
height, addressed by map coordinates rather than by kingdom.

## Non-goals (this round)

- Region/area terraforming (a rectangle or radius of tiles in one call) — v1 of this
  feature is single-tile only. Multi-tile is a natural follow-up once single-tile is
  proven, not scoped here.
- The other three v2 subprojects the user identified (generalized powers, expanded
  `/state` detail beyond map dimensions, kingdom/city management) — separate specs.
- Any UI/visual concern (this remains a headless HTTP bridge, per the original design's
  non-goals).

## Investigation findings

Investigated via `ilspycmd` against `Assembly-CSharp-Publicized.dll`, same method as
the v1 bridge. Full findings recorded in
`docs/superpowers/plans/findings-worldbox-internals.md` under a new `## terraform`
section (written alongside this spec).

- **Tile lookup by coordinate:** `World.world.GetTile(int pX, int pY)` — returns
  `WorldTile` or (presumed, not yet proven) `null` for out-of-bounds coordinates.
- **Map bounds:** `World.world.tiles_map` is a `WorldTile[,]`; `GetLength(0)`/
  `GetLength(1)` give width/height. No dedicated "map size" field exists — this is
  the only source of bounds.
- **Paint a tile's terrain type:** `AssetManager.powers` is the `PowerLibrary`
  singleton. `PowerLibrary.drawTiles(WorldTile pTile, string pPowerID)` looks up a
  `GodPower` by `pPowerID`, reads its cached tile-type asset, and calls
  `MapAction.terraformTile(...)`. The `pPowerID` values that mean "paint this terrain
  type" are the same power ids the game itself defines for the in-game "draw tile"
  toolbar: `tile_deep_ocean`, `tile_close_ocean`, `tile_shallow_waters`, `tile_sand`,
  `tile_soil`, `tile_high_soil`, `tile_hills`, `tile_mountains`, `tile_summit`.
- **Raise/lower height:** `PowerLibrary.drawShovelPlus(WorldTile pTile, string pPower)`
  and `drawShovelMinus(WorldTile pTile, string pPower)` — both ignore their string
  parameter entirely (confirmed by reading the method bodies; it exists only because
  the UI's power-click delegate signature requires it) and instead do a small,
  fixed, per-call adjustment to `pTile.health`/tile geometry via `MapAction.increaseTile`.
  These are **incremental** operations (each call raises/lowers by one step), not
  "set height to N" — there is no absolute height setter in the API surface found.
- **Unknown-id failure mode:** `drawTiles` calls `get(pPowerID)` (from
  `AssetLibrary<GodPower>`) with no null-guard before dereferencing the result — an
  unrecognized `pPowerID` will `NullReferenceException`. The mod must validate before
  calling, not rely on the game to fail cleanly (same lesson as v1's `time_scale`
  validation gap).

## Architecture

No new processes or transport — this extends the existing v1 bridge (mod HTTP server +
MCP tools over stdio). Two additions:

1. **New MCP tool `worldbox_terraform`** (`mcp-server/src/tools/terraform.ts`):
   - Input: `x: number` (int), `y: number` (int), `action: "set_tile_type" | "raise" | "lower"`,
     `tileType: string` (optional; required when `action` is `set_tile_type`).
   - `POST`s to a new mod endpoint `/terraform`.
   - Same try/catch → `{content, isError: true}` shape as the other three action tools
     (`triggerEvent`, `setRule`), for consistency with the pattern established in
     Batch A's review fixes.

2. **New mod endpoint `/terraform`** → `TerraformHook.cs`:
   - Parse `x`, `y`, `action`, `tileType` from the JSON body (Newtonsoft, per the
     project's established JSON approach).
   - `World.world.GetTile(x, y)` → if `null`, `400 "coordinates out of bounds"`.
   - `action == "set_tile_type"`: if `tileType` missing, `400 "tileType is required for
     set_tile_type"`. Validate `tileType` against `AssetManager.powers.get(tileType)`
     — if that returns `null`, `400 "unknown tile type"` (this is the guard the
     Investigation findings section flagged as necessary — `drawTiles` itself doesn't
     guard it). Otherwise `AssetManager.powers.drawTiles(tile, tileType)`.

     **Superseded during implementation:** this check proved insufficient — `AssetManager.powers.get(id) != null` is true for any known power (e.g. `"plague"`), not just tile-painting ones. The shipped code validates against an explicit allowlist of the nine tile ids instead (`TerraformHook.ValidTileTypes`). See `docs/superpowers/plans/findings-worldbox-internals.md`'s `## terraform` section for the corrected guidance.
   - `action == "raise"`: `AssetManager.powers.drawShovelPlus(tile, "shovel_plus")`.
   - `action == "lower"`: `AssetManager.powers.drawShovelMinus(tile, "shovel_minus")`.
   - Any other `action` value: `400 "unknown terraform action"`.
   - New capability key `"terraform"`, marked loaded in `Main.Awake()` alongside the
     existing five.

3. **`/state` gains `mapWidth`/`mapHeight`** (`StateHook.cs`): read once from
   `World.world.tiles_map.GetLength(0)`/`GetLength(1)`, added as top-level fields
   alongside `kingdoms`/`tick`/`activeDisasters`. This is how Claude learns valid
   coordinate ranges before calling `worldbox_terraform` — without it, `x`/`y` are
   unbounded and every out-of-range guess costs a round trip.

No changes to `CommandQueue`, `HttpServer`'s routing structure (just one more
GET-vs-POST table entry, `/terraform` → POST), `TargetResolver` (unused here — this
feature addresses tiles by coordinate, not by kingdom, so it doesn't go through the
kingdom→capital→tile resolution the three existing events share), or any existing
hook.

## Data flow

Example: "convertí el tile en (12, 8) en montaña, y despues subile un poco la altura"

1. Claude calls `worldbox_get_state` (if it hasn't already this turn) to learn
   `mapWidth`/`mapHeight` and confirm `(12, 8)` is in range.
2. Claude calls `worldbox_terraform(x: 12, y: 8, action: "set_tile_type", tileType:
   "tile_mountains")`.
3. Mod: `GetTile(12, 8)` succeeds, `tileType` validates against `AssetManager.powers`,
   `drawTiles(tile, "tile_mountains")` runs on the main thread, `200 {"ok":true}`.
4. Claude calls `worldbox_terraform(x: 12, y: 8, action: "raise")` one or more times
   (each call is one increment — Claude decides how many calls approximate "a little
   higher" based on user intent, there's no single-call "raise by N" parameter).
5. Each call: mod runs `drawShovelPlus`, returns `200 {"ok":true}`.

## Error handling

| Case | Response |
|---|---|
| `(x, y)` outside the map | `400 "coordinates out of bounds"` |
| `action: "set_tile_type"` with no `tileType` | `400 "tileType is required for set_tile_type"` |
| `tileType` not a recognized power id | `400 "unknown tile type"` |
| `action` not one of the three known values | `400 "unknown terraform action"` |
| No world loaded | `400 "no world loaded yet"` (same guard pattern as `StateHook`/`TargetResolver`) |
| Anything else throws | Caught by `CommandQueue`'s existing try/catch → `500`, never reaches Unity uncaught |

## Testing

Same split as v1: `terraform.ts`'s input validation and error-translation logic get
MCP-server unit tests (mocked HTTP, no game needed). The mod side is manually
curl-verified against the running game, batched with whatever other work is in flight
that implementation round rather than one relaunch per fix — same operating pattern
established in the v1 follow-up rounds.

## Known risks

- `World.world.GetTile`'s out-of-bounds return value (`null` vs. throwing vs.
  something else) is **assumed, not proven** — the decompiled signature doesn't show
  bounds-checking logic inline within the time spent on this investigation. If it
  throws instead of returning `null`, `CommandQueue`'s existing catch-all still makes
  this safe (500 instead of a clean 400) — worth confirming during implementation and
  tightening if wrong, but not a correctness risk either way.
- `drawShovelPlus`/`drawShovelMinus`'s per-call height delta is unknown (not measured)
  — "raise a little" vs. "raise a lot" from a user request is a judgment call Claude
  makes by choosing how many times to call the endpoint, with no feedback signal from
  the response about how much height actually changed. `/state` doesn't currently
  expose per-tile height, so there's no way to verify the effect except visually. This
  is a real, disclosed limitation of shipping single-tile-increment terraforming
  without also exposing tile-level state — not addressed in this round (see Non-goals).
