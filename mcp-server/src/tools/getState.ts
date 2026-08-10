import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../httpClient.js";
import type { WorldState } from "../types.js";

export const getStateInputShape = {};

export async function getStateHandler(client: WorldBoxClient) {
  try {
    const state = (await client.get("/state")) as WorldState;
    return {
      content: [{ type: "text" as const, text: JSON.stringify(state, null, 2) }],
    };
  } catch (err) {
    if (err instanceof WorldBoxUnavailableError || err instanceof WorldBoxRequestError) {
      return { content: [{ type: "text" as const, text: err.message }], isError: true };
    }
    throw err;
  }
}
