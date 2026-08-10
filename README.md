# worldbox-mcp

Lets Claude read live WorldBox world state and trigger a curated set of events/rules
during a play session, via an in-game mod (`WorldBoxAgentBridge`) bridged to an MCP
server. See `docs/superpowers/specs/2026-08-10-worldbox-mcp-design.md` for the design
and `docs/superpowers/plans/findings-worldbox-internals.md` for the WorldBox internals
this depends on.

## Setup

1. Typecheck the mod locally: `cd mod/devcheck && dotnet build`. `mod/devcheck`'s
   `.csproj` hardcodes this machine's WorldBox install path for local typechecking —
   it's optional tooling, not required to deploy (NML compiles the real `Code/` folder
   itself at launch). On another machine, either skip `dotnet build` in `devcheck/` or
   update the five `HintPath` entries first. Then deploy the mod —
   NML mods are raw source, not a build artifact, so this is a copy, not a build:
   ```bash
   DEST="$HOME/Library/Application Support/Steam/steamapps/common/WorldBox/Mods/WorldBoxAgentBridge"
   mkdir -p "$DEST/Code"
   cp -R mod/WorldBoxAgentBridge/Code/. "$DEST/Code/"
   cp mod/WorldBoxAgentBridge/mod.json "$DEST/mod.json"
   ```
   NeoModLoader compiles `Code/` itself the next time WorldBox launches — check
   `~/Library/Logs/mkarpenko/WorldBox/Player.log` for compile errors if it doesn't load.
2. Build the MCP server: `cd mcp-server && npm install && npm run build`.
3. `.mcp.json` in this repo root registers the server with Claude Code at project
   scope — restart Claude Code in this folder to pick it up. It sets
   `WORLDBOX_BRIDGE_URL` (default `http://127.0.0.1:8765`), which tells the MCP
   server where the mod's HTTP bridge is — only change this if the mod's port is
   changed from the default.

## Known limitations

- **`growth_rate` is not implemented.** Investigation found no global population-growth
  multiplier anywhere in the game (checked `Config`, `Subspecies`, `Actor.canBreed()` —
  growth is driven by decentralized per-actor AI behaviour logic, not a single dial).
  `worldbox_set_rule` still accepts `growth_rate` as an input and the mod returns a
  clear `501 {"reason":"growth_rate not implemented in this version"}` rather than a
  generic error, so this is discoverable rather than a silent gap. `worldbox_list_capabilities`
  reports `rules.growth_rate: false`. See `docs/superpowers/plans/findings-worldbox-internals.md`
  for what was ruled out, if this is revisited later.
- **`loaded: true` in `worldbox_list_capabilities` doesn't mean per-capability
  degradation.** It means the capability's code exists in `Main.cs`'s dispatch and the
  mod compiled successfully. Under NML's compile-the-whole-folder-at-launch model, a
  broken hook fails the *entire* mod's compile, not just one capability — there's no
  way to catch a single hook's compile failure and keep the rest running. If a future
  WorldBox update breaks e.g. `Meteorite.spawnMeteoriteDisaster`, the whole bridge goes
  down until that line is fixed, not just `event.disaster`.
- **`worldbox_terraform`'s `raise`/`lower` are per-call increments, not an absolute
  height.** No "set height to N" API was found in the game — each call nudges height
  by one small step. Claude has no feedback signal for how much a call actually
  changed (no per-tile height field exists in `/state`), only that the call succeeded.

## Manual integration checklist

Run this once after any change to the mod or the MCP server, with WorldBox running
and a world loaded that has at least two kingdoms:

- [ ] `curl http://127.0.0.1:8765/health` → `{"ok":true}`
- [ ] `worldbox_get_state` (from Claude Code) → returns real kingdoms matching what's
      on screen
- [ ] `worldbox_list_capabilities` → `state`, `event.spawn_actor`, `event.plague`,
      `event.disaster`, `rules.time_scale`, `terraform` all report `loaded: true`;
      `rules.growth_rate` correctly reports `loaded: false` (see Known Limitations above)
- [ ] `worldbox_trigger_event` with `type: spawn_actor` → new adult actor appears in
      the target kingdom in-game
- [ ] `worldbox_trigger_event` with `type: plague` → plague effect appears on the
      target kingdom
- [ ] `worldbox_trigger_event` with `type: disaster` → meteor strike appears at/near
      the target
- [ ] `worldbox_set_rule` with `param: time_scale` → game speed visibly changes
- [ ] `worldbox_set_rule` with `param: growth_rate` → returns a clear 501, not a crash
      or a silent no-op
- [ ] `worldbox_terraform` with `action: set_tile_type` → tile visibly changes terrain
      type in-game
- [ ] `worldbox_terraform` with `action: raise`/`lower` → tile height visibly changes
- [ ] `worldbox_terraform` with an out-of-bounds `x`/`y` or an unknown `tileType` →
      clean 400, not a crash or a silent no-op
- [ ] Quit WorldBox, then `worldbox_get_state` from Claude Code → clear error, not a
      hang or crash
