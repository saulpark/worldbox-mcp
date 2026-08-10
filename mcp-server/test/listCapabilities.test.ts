import { test } from "node:test";
import assert from "node:assert/strict";
import { listCapabilitiesHandler } from "../src/tools/listCapabilities.js";
import type { WorldBoxClient } from "../src/httpClient.js";

test("listCapabilitiesHandler returns the capabilities JSON as text content", async () => {
  const fakeCapabilities = {
    capabilities: [
      { name: "event.plague", loaded: true },
      { name: "event.disaster", loaded: false },
    ],
  };
  const fakeClient = {
    get: async (path: string) => {
      assert.equal(path, "/capabilities");
      return fakeCapabilities;
    },
  } as unknown as WorldBoxClient;

  const result = await listCapabilitiesHandler(fakeClient);
  assert.deepEqual(JSON.parse(result.content[0].text), fakeCapabilities);
});
