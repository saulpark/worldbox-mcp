import type { WorldBoxClient } from "../httpClient.js";
import type { WorldState } from "../types.js";

export const getStateInputShape = {};

export async function getStateHandler(client: WorldBoxClient) {
  const state = (await client.get("/state")) as WorldState;
  return {
    content: [{ type: "text" as const, text: JSON.stringify(state, null, 2) }],
  };
}
