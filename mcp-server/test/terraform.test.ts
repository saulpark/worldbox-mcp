import { test } from "node:test";
import assert from "node:assert/strict";
import { terraformHandler } from "../src/tools/terraform.js";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../src/httpClient.js";

test("terraformHandler returns success content on 200", async () => {
  const fakeClient = {
    post: async (path: string, body: unknown) => {
      assert.equal(path, "/terraform");
      assert.deepEqual(body, { x: 12, y: 8, action: "set_tile_type", tileType: "tile_mountains" });
      return { ok: true };
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, {
    x: 12,
    y: 8,
    action: "set_tile_type",
    tileType: "tile_mountains",
  });
  assert.equal(result.isError, undefined);
  assert.match(result.content[0].text, /"ok":true/);
});

test("terraformHandler works for raise/lower without a tileType", async () => {
  const fakeClient = {
    post: async (path: string, body: unknown) => {
      assert.equal(path, "/terraform");
      assert.deepEqual(body, { x: 3, y: 3, action: "raise" });
      return { ok: true };
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, { x: 3, y: 3, action: "raise" });
  assert.equal(result.isError, undefined);
  assert.match(result.content[0].text, /"ok":true/);
});

test("terraformHandler surfaces WorldBoxRequestError as isError without throwing", async () => {
  const fakeClient = {
    post: async () => {
      throw new WorldBoxRequestError("WorldBox rechazó el comando: unknown tile type", 400, "unknown tile type");
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, { x: 12, y: 8, action: "set_tile_type", tileType: "bogus" });
  assert.equal(result.isError, true);
  assert.match(result.content[0].text, /unknown tile type/);
});

test("terraformHandler surfaces WorldBoxUnavailableError as isError without throwing", async () => {
  const fakeClient = {
    post: async () => {
      throw new WorldBoxUnavailableError("WorldBox no está corriendo o el mod no cargó");
    },
  } as unknown as WorldBoxClient;

  const result = await terraformHandler(fakeClient, { x: 0, y: 0, action: "raise" });
  assert.equal(result.isError, true);
  assert.match(result.content[0].text, /no está corriendo/);
});
