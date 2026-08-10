import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { WorldBoxClient } from "./httpClient.js";
import { getStateInputShape, getStateHandler } from "./tools/getState.js";
import { triggerEventInputShape, triggerEventHandler } from "./tools/triggerEvent.js";
import { setRuleInputShape, setRuleHandler } from "./tools/setRule.js";
import { listCapabilitiesInputShape, listCapabilitiesHandler } from "./tools/listCapabilities.js";
import { terraformInputShape, terraformHandler } from "./tools/terraform.js";

const client = new WorldBoxClient({
  baseUrl: process.env.WORLDBOX_BRIDGE_URL ?? "http://127.0.0.1:8765",
});

const server = new McpServer({ name: "worldbox-mcp", version: "0.1.0" });

server.tool(
  "worldbox_get_state",
  "Snapshot of live WorldBox world state: kingdoms (id, name, race, population, atWar), world tick, active disasters.",
  getStateInputShape,
  () => getStateHandler(client)
);

server.tool(
  "worldbox_trigger_event",
  "Trigger a one-off event in the running WorldBox game: spawn_actor (needs race), plague, or disaster. target is a kingdomId from worldbox_get_state.",
  triggerEventInputShape,
  (input) => triggerEventHandler(client, input)
);

server.tool(
  "worldbox_set_rule",
  "Change a global simulation rule in the running game: time_scale or growth_rate.",
  setRuleInputShape,
  (input) => setRuleHandler(client, input)
);

server.tool(
  "worldbox_list_capabilities",
  "List which WorldBox bridge capabilities actually loaded in the currently running game. Check this before assuming an event/rule is available.",
  listCapabilitiesInputShape,
  () => listCapabilitiesHandler(client)
);

server.tool(
  "worldbox_terraform",
  "Reshape terrain at a specific map tile: paint its terrain type (set_tile_type, needs tileType) or raise/lower its height by one increment per call. Check worldbox_get_state's mapWidth/mapHeight first — x/y outside that range returns an error.",
  terraformInputShape,
  (input) => terraformHandler(client, input)
);

const transport = new StdioServerTransport();
await server.connect(transport);
