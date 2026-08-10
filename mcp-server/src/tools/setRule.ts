import { z } from "zod";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../httpClient.js";

export const setRuleInputShape = {
  param: z.enum(["time_scale", "growth_rate"]),
  value: z.number().finite().gt(0).lte(10),
};

interface SetRuleInput {
  param: "time_scale" | "growth_rate";
  value: number;
}

export async function setRuleHandler(client: WorldBoxClient, input: SetRuleInput) {
  try {
    const result = await client.post("/rules", input);
    return { content: [{ type: "text" as const, text: JSON.stringify(result) }] };
  } catch (err) {
    if (err instanceof WorldBoxUnavailableError || err instanceof WorldBoxRequestError) {
      return { content: [{ type: "text" as const, text: err.message }], isError: true };
    }
    throw err;
  }
}
