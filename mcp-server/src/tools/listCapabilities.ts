import type { WorldBoxClient } from "../httpClient.js";
import type { CapabilitiesResponse } from "../types.js";

export const listCapabilitiesInputShape = {};

export async function listCapabilitiesHandler(client: WorldBoxClient) {
  const capabilities = (await client.get("/capabilities")) as CapabilitiesResponse;
  return {
    content: [{ type: "text" as const, text: JSON.stringify(capabilities, null, 2) }],
  };
}
