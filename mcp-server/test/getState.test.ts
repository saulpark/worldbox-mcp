import { test } from "node:test";
import assert from "node:assert/strict";
import { getStateHandler } from "../src/tools/getState.js";
import type { WorldBoxClient } from "../src/httpClient.js";

test("getStateHandler returns the state JSON as text content", async () => {
  const fakeState = {
    kingdoms: [{ id: "k1", name: "Orcos", race: "orc", population: 42, atWar: false }],
    tick: 100,
    activeDisasters: [],
  };
  const fakeClient = {
    get: async (path: string) => {
      assert.equal(path, "/state");
      return fakeState;
    },
  } as unknown as WorldBoxClient;

  const result = await getStateHandler(fakeClient);
  assert.equal(result.content[0].type, "text");
  assert.deepEqual(JSON.parse(result.content[0].text), fakeState);
});
