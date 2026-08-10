import { z } from "zod";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../httpClient.js";

export const triggerEventInputShape = {
  type: z.enum(["spawn_actor", "plague", "disaster"]),
  target: z.string().describe("kingdomId from worldbox_get_state, or a location for disaster"),
  race: z.string().optional().describe("required when type is spawn_actor"),
};

interface TriggerEventInput {
  type: "spawn_actor" | "plague" | "disaster";
  target: string;
  race?: string;
}

export async function triggerEventHandler(client: WorldBoxClient, input: TriggerEventInput) {
  try {
    const result = await client.post("/event", input);
    return { content: [{ type: "text" as const, text: JSON.stringify(result) }] };
  } catch (err) {
    if (err instanceof WorldBoxUnavailableError || err instanceof WorldBoxRequestError) {
      return { content: [{ type: "text" as const, text: err.message }], isError: true };
    }
    throw err;
  }
}
