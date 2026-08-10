import { test } from "node:test";
import assert from "node:assert/strict";
import { triggerEventHandler } from "../src/tools/triggerEvent.js";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../src/httpClient.js";

test("triggerEventHandler returns success content on 200", async () => {
  const fakeClient = {
    post: async (path: string, body: unknown) => {
      assert.equal(path, "/event");
      assert.deepEqual(body, { type: "plague", target: "k1" });
      return { ok: true };
    },
  } as unknown as WorldBoxClient;

  const result = await triggerEventHandler(fakeClient, { type: "plague", target: "k1" });
  assert.equal(result.isError, undefined);
  assert.match(result.content[0].text, /"ok":true/);
});

test("triggerEventHandler surfaces WorldBoxRequestError as isError without throwing", async () => {
  const fakeClient = {
    post: async () => {
      throw new WorldBoxRequestError("WorldBox rechazó el comando: kingdom not found", 400, "kingdom not found");
    },
  } as unknown as WorldBoxClient;

  const result = await triggerEventHandler(fakeClient, { type: "plague", target: "missing" });
  assert.equal(result.isError, true);
  assert.match(result.content[0].text, /kingdom not found/);
});

test("triggerEventHandler surfaces WorldBoxUnavailableError as isError without throwing", async () => {
  const fakeClient = {
    post: async () => {
      throw new WorldBoxUnavailableError("WorldBox no está corriendo o el mod no cargó");
    },
  } as unknown as WorldBoxClient;

  const result = await triggerEventHandler(fakeClient, { type: "plague", target: "k1" });
  assert.equal(result.isError, true);
  assert.match(result.content[0].text, /no está corriendo/);
});
