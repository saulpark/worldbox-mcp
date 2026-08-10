import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../httpClient.js";
import type { CapabilitiesResponse } from "../types.js";

export const listCapabilitiesInputShape = {};

export async function listCapabilitiesHandler(client: WorldBoxClient) {
  try {
    const capabilities = (await client.get("/capabilities")) as CapabilitiesResponse;
    return {
      content: [{ type: "text" as const, text: JSON.stringify(capabilities, null, 2) }],
    };
  } catch (err) {
    if (err instanceof WorldBoxUnavailableError || err instanceof WorldBoxRequestError) {
      return { content: [{ type: "text" as const, text: err.message }], isError: true };
    }
    throw err;
  }
}
