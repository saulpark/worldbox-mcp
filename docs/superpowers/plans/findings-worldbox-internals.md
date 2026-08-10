# WorldBox internals — findings

Investigated with `ilspycmd` (`dotnet tool install -g ilspycmd`) against
`~/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/StreamingAssets/mods/NML/Assembly-CSharp-Publicized.dll`.

## /state

- Singleton: `World.world` (static property, `MapBox.instance` under the hood) — namespace-less, callable directly as `World.world` from mod code.
- Civ kingdom list: `World.world.kingdoms` is a `KingdomManager` (`: MetaSystemManager<Kingdom, KingdomData>` `: CoreSystemManager<Kingdom, KingdomData>`). The live list is the public field `World.world.kingdoms.list` — a `List<Kingdom>`.
  (There's also `World.world.kingdoms_wild` — a `WildKingdomsManager` for wild/non-civ kingdoms. v1 only surfaces civ kingdoms via `.kingdoms.list`; wild kingdoms are out of scope.)
- Kingdom fields (all on `Kingdom`, which is `MetaObjectWithTraits<KingdomData, KingdomTrait>`):
  - id: `kingdom.getID()` (long) — or equivalently `kingdom.data.id`, inherited from `BaseSystemData.id`.
  - name: `kingdom.data.name` (string, from `BaseSystemData.name`).
  - race: `kingdom.data.original_actor_asset` (string, from `KingdomData`). **Not** `raceId` — that property exists but is marked `[Obsolete(..., true)]` (a compile error if referenced); `original_actor_asset` is the real field it forwards to.
  - population: `kingdom.getPopulationTotal()` (int, defined directly on `Kingdom`).
  - atWar: `kingdom.hasEnemies()` (bool, defined directly on `Kingdom`, delegates to `World.world.wars.hasWars(this)`).
- World tick: `World.world.map_stats.history_current_year` (int) — this is the in-game *year* counter, not a raw engine tick. No lower-level "tick" field was found in the time available; year is a reasonable, monotonically increasing proxy for "world time" and satisfies the spec's `/state` requirement.
- Active disasters: **not implemented for v1.** No `DisasterManager` or equivalent "currently active disasters" list was found within this investigation's time budget — only `DisasterAsset`/`DisasterLibrary`/`Meteorite` classes exist, which look like disaster *definitions*, not a live active-instances registry. `/state`'s `activeDisasters` returns an empty array `[]` for now rather than guessing at an API that wasn't confirmed. Revisit if a real need for this field comes up — Task 16's own meteor investigation may turn up the missing piece.

## event.spawn_actor

- Kingdom lookup by id: `World.world.kingdoms.get(long pID)` (defined on `SystemManager<TObject,TData>`, the base
  two levels up from `KingdomManager`). Returns the `Kingdom` or presumably `null` if not found — not proven, but
  matches the pattern used elsewhere in the game (`getCivOrWildViaID`), so treat a `null`/exception result as
  "not found" and respond 400 rather than assuming success.
- Spawn location: `kingdom.capital` (a `City`, may be `null` for a kingdom with no capital — guard for this) →
  `kingdom.capital.getTile()` returns the `WorldTile` to spawn at.
- Actual spawn call: `World.world.units` is an `ActorManager` (`MapBox.units`). Its method:
  `Actor createNewUnit(string pStatsID, WorldTile pTile, bool pMiracleSpawn = false, float pSpawnHeight = 0f, Subspecies pSubspecies = null, Subspecies pSubspeciesMutateFrom = null, bool pSpawnWithItems = true, bool pAdultAge = false, bool pGiveOwnerlessItems = false, bool pSapientSubspecies = false)`.
  `pStatsID` is the same race-asset string `/state` already returns as `kingdom.data.original_actor_asset` (confirmed
  live: `/state` returned `"race":"human"` / `"race":"elf"` for the two kingdoms in the running world) — so
  the MCP tool's `race` input can be passed straight through as `pStatsID` without translation.
- Attach the new actor to the kingdom: `Actor.joinKingdom(Kingdom pKingdom)` (confirmed on `Actor`, used internally
  by `KingdomManager.makeNewCivKingdom` for the same purpose).
- Found via: real usage in `UnitSpawner.spawnUnit` (a building's auto-population component), which calls
  `World.world.units.createNewUnit(spawn_units_asset, building.current_tile, pMiracleSpawn: false, 0f, pSubspecies, null, pSpawnWithItems: true, pAdultAge: true)`.
- **Correction (post-review):** the first implementation left `pAdultAge` at its default (`false`), spawning
  children. Review flagged this as a user-visible surprise — every other in-game spawn path passes
  `pAdultAge: true` — and the user confirmed spawned actors should be adults. The hook now calls
  `World.world.units.createNewUnit(race, tile, pAdultAge: true)`.

## event.plague

Plague is **not** in `DisasterLibrary` (that's 17 passive random-world-event disasters: tornado, heatwave,
small_meteorite, small_earthquake, hellspawn, ice_ones_awoken, sudden_snowman, garden_surprise,
dragon_from_farlands, ash_bandits, alien_invasion, biomass, tumor, wild_mage, underground_necromancer,
mad_thoughts, greg_abominations — plague isn't among them). It's a player-castable **god power**
(`PowerLibrary : AssetLibrary<GodPower>`), specifically a `"$template_drops$"`-style power:
`clone("plague", "$template_drops$"); t.name = "Plague"; t.drop_id = t.id; ...` — so the power's
`drop_id` equals its own asset id, `"plague"`.

Drop-style powers are triggered via `World.world.drop_manager` (a `DropManager`, `MapBox.drop_manager`):
`Drop spawn(WorldTile pTile, string pDropID, float zHeight = -1f, float pScale = -1f, long pCasterId = -1L)`.
So triggering plague at a tile is just `World.world.drop_manager.spawn(tile, "plague")`.

Targeting: same as `spawn_actor` — resolve the `target` kingdom id to its `.capital.getTile()`, since there's
no separate "kingdom-wide plague" API; the drop lands at a tile and (per the game's own plague mechanics,
not independently verified here) presumably spreads from there.

## event.disaster (meteor)

Unlike plague, meteor **is** in `DisasterLibrary` (`id = "small_meteorite"`), whose action delegate
(`t.action = spawnMeteorite;`) calls `Meteorite.spawnMeteoriteDisaster(WorldTile pTile, Actor pActor = null)`
— a static method that takes an explicit tile (not just a random one; `DisasterLibrary.spawnMeteorite` calls
it with a randomly-picked tile for the passive-disaster case, but the method itself accepts any tile).
Body: `EffectsLibrary.spawn("fx_meteorite", pTile, "meteorite_disaster", null, 0f, -1f, -1f, pActor)`.

Targeting: same kingdom→capital→tile pattern as `spawn_actor`/`plague`.

## rules.time_scale

Confirmed and ready to implement: `Config.time_scale_asset` (static field, `WorldTimeScaleAsset`) is the
currently-active speed preset; the game reads `Time.fixedDeltaTime * Config.time_scale_asset.multiplier`
every frame. `WorldTimeScaleAsset.multiplier` is a plain public `float` field (not read-only), so it can be
set directly: `Config.time_scale_asset.multiplier = (float)value;`. No need to swap between preset assets
via `Config.setWorldSpeed(...)` — mutating the active asset's multiplier in place takes effect immediately.
Guard: `time_scale_asset` is declared `= null` and may not be set before a world is loaded — null-check and
400 if so.

## rules.growth_rate — NOT FOUND, needs a decision

No global population-growth-rate multiplier exists in this game the way `time_scale` does. Checked and ruled out:
- `Config` (the game's central static settings class): no growth/reproduction/birth/fertility field.
- No `Difficulty`/`GameSettings`/`GameRules`/`Cheats`/`Preset` class exists in the assembly at all.
- `Subspecies`: has per-species stats (`age_breeding`) and reproduction *counters* (tracking, not control),
  but no rate multiplier.
- `Actor.canBreed()`: pure eligibility gating (alive, breeding age, fed, not pregnant) — no probability roll
  to scale, so there's nothing here to multiply either.
- `DebugConfig`'s `SystemZoneGrowth` option is about city *zone* expansion, unrelated to actor population.

Population growth in this game appears to be driven by decentralized AI-behavior-tree logic per actor
(not found/traced further — would require decompiling the AI behaviour system, a much larger investigation
than the other four capabilities combined). This is a genuine "harder than expected" v1 item, exactly the
kind the approved spec's Known Risks section anticipated. Options going into Task 17:
1. Ship v1 without `growth_rate` (leave `Capabilities` reporting `rules.growth_rate: false` permanently for
   now) — honest about what wasn't found, revisit later.
2. Spend further investigation budget on the AI behaviour tree to find an indirect lever.
3. Accept a narrower proxy (e.g. bypass `haveNutritionForNewBaby()`'s gate) — not a real "rate," more of a
   hack, not recommended.
Decision: pending controller/user input. One early note relevant to Task 17: simulation speed is read as
`Time.fixedDeltaTime * Config.time_scale_asset.multiplier` inside `MapBox` — so `Config.time_scale_asset` (some kind
of selectable `TimeScaleAsset`) is the real speed control, not a simple settable float. Needs its own investigation
in Task 17 to find out whether it's a swappable enum/asset reference or has a directly settable `multiplier`.
