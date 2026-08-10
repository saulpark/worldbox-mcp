import { z } from "zod";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../httpClient.js";

export const terraformInputShape = {
  x: z.number().int(),
  y: z.number().int(),
  action: z.enum(["set_tile_type", "raise", "lower"]),
  tileType: z
    .enum([
      "tile_deep_ocean",
      "tile_close_ocean",
      "tile_shallow_waters",
      "tile_sand",
      "tile_soil",
      "tile_high_soil",
      "tile_hills",
      "tile_mountains",
      "tile_summit",
    ])
    .optional()
    .describe("required when action is set_tile_type"),
};

interface TerraformInput {
  x: number;
  y: number;
  action: "set_tile_type" | "raise" | "lower";
  tileType?:
    | "tile_deep_ocean"
    | "tile_close_ocean"
    | "tile_shallow_waters"
    | "tile_sand"
    | "tile_soil"
    | "tile_high_soil"
    | "tile_hills"
    | "tile_mountains"
    | "tile_summit";
}

export async function terraformHandler(client: WorldBoxClient, input: TerraformInput) {
  try {
    const result = await client.post("/terraform", input);
    return { content: [{ type: "text" as const, text: JSON.stringify(result) }] };
  } catch (err) {
    if (err instanceof WorldBoxUnavailableError || err instanceof WorldBoxRequestError) {
      return { content: [{ type: "text" as const, text: err.message }], isError: true };
    }
    throw err;
  }
}
