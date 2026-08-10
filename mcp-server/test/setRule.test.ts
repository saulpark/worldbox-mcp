import { test } from "node:test";
import assert from "node:assert/strict";
import { setRuleHandler } from "../src/tools/setRule.js";
import { WorldBoxRequestError, type WorldBoxClient } from "../src/httpClient.js";

test("setRuleHandler returns success content on 200", async () => {
  const fakeClient = {
    post: async (path: string, body: unknown) => {
      assert.equal(path, "/rules");
      assert.deepEqual(body, { param: "time_scale", value: 2 });
      return { ok: true };
    },
  } as unknown as WorldBoxClient;

  const result = await setRuleHandler(fakeClient, { param: "time_scale", value: 2 });
  assert.equal(result.isError, undefined);
  assert.match(result.content[0].text, /"ok":true/);
});

test("setRuleHandler surfaces errors as isError without throwing", async () => {
  const fakeClient = {
    post: async () => {
      throw new WorldBoxRequestError("WorldBox rechazó el comando: value out of range", 400, "value out of range");
    },
  } as unknown as WorldBoxClient;

  const result = await setRuleHandler(fakeClient, { param: "growth_rate", value: -1 });
  assert.equal(result.isError, true);
  assert.match(result.content[0].text, /value out of range/);
});
