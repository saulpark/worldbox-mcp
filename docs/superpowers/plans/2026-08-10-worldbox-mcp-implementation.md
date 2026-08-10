# WorldBox MCP Bridge Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let Claude control a running WorldBox game — read live world state and trigger a curated set of events/rules — via an MCP server that talks to an in-game mod over local HTTP.

**Architecture:** A C# mod (`WorldBoxAgentBridge`, loaded via NeoModLoader) runs inside the WorldBox process and exposes `127.0.0.1:8765` over HTTP, draining a thread-safe command queue on Unity's main thread. A separate Node/TypeScript MCP server translates MCP tool calls into HTTP requests against that port and is registered with Claude Code for this project.

**Tech Stack:** C# / NeoModLoader (NML) / Harmony for the mod; Node.js ≥20 / TypeScript / `@modelcontextprotocol/sdk` / `zod` for the MCP server.

## Global Constraints

- On-demand interaction only — no autonomous/background loop that acts without an explicit instruction in the current turn.
- No camera/UI control in this plan (out of scope per the approved spec).
- The mod's HTTP listener binds **only** to `127.0.0.1` — never `0.0.0.0` or any non-loopback address. There is no auth on these endpoints; loopback-only binding is the entire security boundary.
- v1 event/rule surface is fixed to: `spawn_actor`, `plague`, `disaster` (events) and `time_scale` (rules). Nothing else ships in this plan. (`growth_rate` was originally planned but dropped during Task 17 — no global growth lever exists in the game; see `findings-worldbox-internals.md`.)
- MCP server registered at **project scope** (`.mcp.json` in this repo), not user/global scope.
- Node ≥20 required (native `fetch`, `AbortController`).
- No CI automation for the mod or for verifying in-game visual effects — those are manual, documented checklists (see Task 18). Only the MCP server's translation logic gets automated tests.
- The mod must never let an exception reach Unity uncaught — every command execution is wrapped in try/catch (see `CommandQueue.DrainOnMainThread`, Task 11).

## A note on Tasks 13–17

Tasks 1–12 are fully specified below — every line of code is exact and doesn't depend on anything unknown. Tasks 13–17 are different: they touch WorldBox's actual internal classes (kingdom manager, actor spawning, global rule fields), and those names are **not known yet** — the approved spec flags this explicitly as an open risk that only decompiling `Assembly-CSharp.dll` resolves. Writing fake class/method names into this plan would send whoever implements it looking for code that doesn't exist. Instead, each of those tasks starts with a concrete, executable investigation step (which tool, what to search for, what shape of class to look for) and a second step that applies a shown Harmony patch *pattern* to whatever the investigation finds. This is the one place this plan deviates from "fully pre-written code" — by design, not by omission.

---

## Task 1: MCP server project scaffold

**Files:**
- Create: `mcp-server/package.json`
- Create: `mcp-server/tsconfig.json`
- Create: `mcp-server/.gitignore`

**Interfaces:**
- Produces: an npm project at `mcp-server/` that later tasks add `src/` and `test/` files into, with `npm test` and `npm run build` wired up.

- [ ] **Step 1: Create `mcp-server/package.json`**

```json
{
  "name": "worldbox-mcp-server",
  "version": "0.1.0",
  "type": "module",
  "private": true,
  "scripts": {
    "build": "tsc -p tsconfig.json",
    "test": "node --import tsx --test test/**/*.test.ts",
    "start": "node dist/index.js"
  },
  "dependencies": {
    "@modelcontextprotocol/sdk": "^1.0.0",
    "zod": "^3.23.8"
  },
  "devDependencies": {
    "typescript": "^5.5.4",
    "tsx": "^4.16.2",
    "@types/node": "^20.14.0"
  },
  "engines": {
    "node": ">=20"
  }
}
```

- [ ] **Step 2: Create `mcp-server/tsconfig.json`**

```json
{
  "compilerOptions": {
    "target": "ES2022",
    "module": "NodeNext",
    "moduleResolution": "NodeNext",
    "outDir": "dist",
    "rootDir": ".",
    "strict": true,
    "esModuleInterop": true,
    "skipLibCheck": true
  },
  "include": ["src", "test"]
}
```

- [ ] **Step 3: Create `mcp-server/.gitignore`**

```
node_modules/
dist/
```

- [ ] **Step 4: Install dependencies**

Run: `cd mcp-server && npm install`
Expected: `node_modules/` created, no errors, `package-lock.json` written.

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/package.json mcp-server/tsconfig.json mcp-server/.gitignore mcp-server/package-lock.json
git commit -m "chore: scaffold MCP server project"
```

---

## Task 2: WorldBox HTTP client + tests

**Files:**
- Create: `mcp-server/src/httpClient.ts`
- Test: `mcp-server/test/httpClient.test.ts`

**Interfaces:**
- Produces: `WorldBoxClient` class with `get(path): Promise<unknown>` and `post(path, body): Promise<unknown>`; `WorldBoxUnavailableError` and `WorldBoxRequestError` (with `.status: number` and `.reason: string`) error classes. All later tool tasks depend on these three names.

- [ ] **Step 1: Write the failing tests**

Create `mcp-server/test/httpClient.test.ts`:

```typescript
import { test } from "node:test";
import assert from "node:assert/strict";
import http from "node:http";
import { WorldBoxClient, WorldBoxUnavailableError, WorldBoxRequestError } from "../src/httpClient.js";

function startStubServer(handler: http.RequestListener): Promise<{ url: string; close: () => Promise<void> }> {
  return new Promise((resolve) => {
    const server = http.createServer(handler);
    server.listen(0, "127.0.0.1", () => {
      const address = server.address();
      const port = typeof address === "object" && address ? address.port : 0;
      resolve({
        url: `http://127.0.0.1:${port}`,
        close: () => new Promise((r) => server.close(() => r())),
      });
    });
  });
}

test("get() returns parsed JSON on 200", async () => {
  const stub = await startStubServer((_req, res) => {
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ ok: true, kingdoms: [] }));
  });
  const client = new WorldBoxClient({ baseUrl: stub.url });
  const result = await client.get("/state");
  assert.deepEqual(result, { ok: true, kingdoms: [] });
  await stub.close();
});

test("post() sends JSON body and returns parsed response", async () => {
  let receivedBody = "";
  const stub = await startStubServer((req, res) => {
    req.on("data", (chunk) => (receivedBody += chunk));
    req.on("end", () => {
      res.writeHead(200, { "Content-Type": "application/json" });
      res.end(JSON.stringify({ ok: true }));
    });
  });
  const client = new WorldBoxClient({ baseUrl: stub.url });
  await client.post("/event", { type: "plague", target: "k1" });
  assert.deepEqual(JSON.parse(receivedBody), { type: "plague", target: "k1" });
  await stub.close();
});

test("post() throws WorldBoxRequestError with reason on 400", async () => {
  const stub = await startStubServer((_req, res) => {
    res.writeHead(400, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ ok: false, reason: "kingdom not found" }));
  });
  const client = new WorldBoxClient({ baseUrl: stub.url });
  await assert.rejects(
    () => client.post("/event", { type: "plague", target: "missing" }),
    (err: unknown) => {
      assert.ok(err instanceof WorldBoxRequestError);
      assert.equal((err as WorldBoxRequestError).reason, "kingdom not found");
      assert.equal((err as WorldBoxRequestError).status, 400);
      return true;
    }
  );
  await stub.close();
});

test("get() throws WorldBoxUnavailableError when nothing is listening", async () => {
  const client = new WorldBoxClient({ baseUrl: "http://127.0.0.1:1", timeoutMs: 200 });
  await assert.rejects(() => client.get("/state"), WorldBoxUnavailableError);
});
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `cd mcp-server && npm test`
Expected: FAIL — `Cannot find module '../src/httpClient.js'`

- [ ] **Step 3: Write `mcp-server/src/httpClient.ts`**

```typescript
export interface WorldBoxClientOptions {
  baseUrl?: string;
  timeoutMs?: number;
}

export class WorldBoxUnavailableError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "WorldBoxUnavailableError";
  }
}

export class WorldBoxRequestError extends Error {
  status: number;
  reason: string;
  constructor(message: string, status: number, reason: string) {
    super(message);
    this.name = "WorldBoxRequestError";
    this.status = status;
    this.reason = reason;
  }
}

export class WorldBoxClient {
  private baseUrl: string;
  private timeoutMs: number;

  constructor(options: WorldBoxClientOptions = {}) {
    this.baseUrl = options.baseUrl ?? "http://127.0.0.1:8765";
    this.timeoutMs = options.timeoutMs ?? 3000;
  }

  async get(path: string): Promise<unknown> {
    return this.request("GET", path);
  }

  async post(path: string, body: unknown): Promise<unknown> {
    return this.request("POST", path, body);
  }

  private async request(method: string, path: string, body?: unknown): Promise<unknown> {
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), this.timeoutMs);
    let response: Response;
    try {
      response = await fetch(`${this.baseUrl}${path}`, {
        method,
        headers: body !== undefined ? { "Content-Type": "application/json" } : undefined,
        body: body !== undefined ? JSON.stringify(body) : undefined,
        signal: controller.signal,
      });
    } catch (_err) {
      throw new WorldBoxUnavailableError(
        "WorldBox no está corriendo o el mod no cargó (no se pudo conectar a 127.0.0.1:8765)"
      );
    } finally {
      clearTimeout(timeout);
    }

    const payload = (await response.json().catch(() => ({}))) as { reason?: string };
    if (!response.ok) {
      throw new WorldBoxRequestError(
        `WorldBox rechazó el comando: ${payload.reason ?? response.statusText}`,
        response.status,
        payload.reason ?? response.statusText
      );
    }
    return payload;
  }
}
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `cd mcp-server && npm test`
Expected: PASS — 4 tests passing

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/httpClient.ts mcp-server/test/httpClient.test.ts
git commit -m "feat: add WorldBox HTTP client with error translation"
```

---

## Task 3: Shared types

**Files:**
- Create: `mcp-server/src/types.ts`

**Interfaces:**
- Consumes: nothing
- Produces: `Kingdom`, `WorldState`, `Capability` types used by Tasks 4 and 7.

- [ ] **Step 1: Create `mcp-server/src/types.ts`**

```typescript
export interface Kingdom {
  id: string;
  name: string;
  race: string;
  population: number;
  atWar: boolean;
}

export interface WorldState {
  kingdoms: Kingdom[];
  tick: number;
  activeDisasters: string[];
}

export interface Capability {
  name: string;
  loaded: boolean;
}

export interface CapabilitiesResponse {
  capabilities: Capability[];
}
```

- [ ] **Step 2: Verify it compiles**

Run: `cd mcp-server && npx tsc -p tsconfig.json --noEmit`
Expected: no errors

- [ ] **Step 3: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/types.ts
git commit -m "feat: add shared WorldBox state types"
```

---

## Task 4: `worldbox_get_state` tool

**Files:**
- Create: `mcp-server/src/tools/getState.ts`
- Test: `mcp-server/test/getState.test.ts`

**Interfaces:**
- Consumes: `WorldBoxClient` (Task 2), `WorldState` (Task 3)
- Produces: `getStateInputShape` (empty zod shape object), `getStateHandler(client: WorldBoxClient): Promise<{ content: [{ type: "text"; text: string }] }>` — used by Task 8.

- [ ] **Step 1: Write the failing test**

Create `mcp-server/test/getState.test.ts`:

```typescript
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
```

- [ ] **Step 2: Run test to verify it fails**

Run: `cd mcp-server && npm test`
Expected: FAIL — `Cannot find module '../src/tools/getState.js'`

- [ ] **Step 3: Write `mcp-server/src/tools/getState.ts`**

```typescript
import type { WorldBoxClient } from "../httpClient.js";
import type { WorldState } from "../types.js";

export const getStateInputShape = {};

export async function getStateHandler(client: WorldBoxClient) {
  const state = (await client.get("/state")) as WorldState;
  return {
    content: [{ type: "text" as const, text: JSON.stringify(state, null, 2) }],
  };
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `cd mcp-server && npm test`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/tools/getState.ts mcp-server/test/getState.test.ts
git commit -m "feat: add worldbox_get_state tool"
```

---

## Task 5: `worldbox_trigger_event` tool

**Files:**
- Create: `mcp-server/src/tools/triggerEvent.ts`
- Test: `mcp-server/test/triggerEvent.test.ts`

**Interfaces:**
- Consumes: `WorldBoxClient`, `WorldBoxUnavailableError`, `WorldBoxRequestError` (Task 2)
- Produces: `triggerEventInputShape` (zod shape), `triggerEventHandler(client, input): Promise<{ content: [{type:"text";text:string}]; isError?: boolean }>` — used by Task 8.

- [ ] **Step 1: Write the failing test**

Create `mcp-server/test/triggerEvent.test.ts`:

```typescript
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
```

- [ ] **Step 2: Run test to verify it fails**

Run: `cd mcp-server && npm test`
Expected: FAIL — `Cannot find module '../src/tools/triggerEvent.js'`

- [ ] **Step 3: Write `mcp-server/src/tools/triggerEvent.ts`**

```typescript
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
```

- [ ] **Step 4: Run test to verify it passes**

Run: `cd mcp-server && npm test`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/tools/triggerEvent.ts mcp-server/test/triggerEvent.test.ts
git commit -m "feat: add worldbox_trigger_event tool"
```

---

## Task 6: `worldbox_set_rule` tool

**Files:**
- Create: `mcp-server/src/tools/setRule.ts`
- Test: `mcp-server/test/setRule.test.ts`

**Interfaces:**
- Consumes: `WorldBoxClient`, `WorldBoxUnavailableError`, `WorldBoxRequestError` (Task 2)
- Produces: `setRuleInputShape`, `setRuleHandler(client, input)` — same result shape as Task 5, used by Task 8.

- [ ] **Step 1: Write the failing test**

Create `mcp-server/test/setRule.test.ts`:

```typescript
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
```

- [ ] **Step 2: Run test to verify it fails**

Run: `cd mcp-server && npm test`
Expected: FAIL — `Cannot find module '../src/tools/setRule.js'`

- [ ] **Step 3: Write `mcp-server/src/tools/setRule.ts`**

```typescript
import { z } from "zod";
import { WorldBoxRequestError, WorldBoxUnavailableError, type WorldBoxClient } from "../httpClient.js";

export const setRuleInputShape = {
  param: z.enum(["time_scale", "growth_rate"]),
  value: z.number(),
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
```

- [ ] **Step 4: Run test to verify it passes**

Run: `cd mcp-server && npm test`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/tools/setRule.ts mcp-server/test/setRule.test.ts
git commit -m "feat: add worldbox_set_rule tool"
```

---

## Task 7: `worldbox_list_capabilities` tool

**Files:**
- Create: `mcp-server/src/tools/listCapabilities.ts`
- Test: `mcp-server/test/listCapabilities.test.ts`

**Interfaces:**
- Consumes: `WorldBoxClient` (Task 2), `CapabilitiesResponse` (Task 3)
- Produces: `listCapabilitiesInputShape`, `listCapabilitiesHandler(client)` — used by Task 8.

- [ ] **Step 1: Write the failing test**

Create `mcp-server/test/listCapabilities.test.ts`:

```typescript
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
```

- [ ] **Step 2: Run test to verify it fails**

Run: `cd mcp-server && npm test`
Expected: FAIL — `Cannot find module '../src/tools/listCapabilities.js'`

- [ ] **Step 3: Write `mcp-server/src/tools/listCapabilities.ts`**

```typescript
import type { WorldBoxClient } from "../httpClient.js";
import type { CapabilitiesResponse } from "../types.js";

export const listCapabilitiesInputShape = {};

export async function listCapabilitiesHandler(client: WorldBoxClient) {
  const capabilities = (await client.get("/capabilities")) as CapabilitiesResponse;
  return {
    content: [{ type: "text" as const, text: JSON.stringify(capabilities, null, 2) }],
  };
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `cd mcp-server && npm test`
Expected: PASS — all tests across Tasks 2, 4, 5, 6, 7 passing (should be 10 tests total)

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/tools/listCapabilities.ts mcp-server/test/listCapabilities.test.ts
git commit -m "feat: add worldbox_list_capabilities tool"
```

---

## Task 8: MCP server entrypoint

**Files:**
- Create: `mcp-server/src/index.ts`

**Interfaces:**
- Consumes: everything from Tasks 2–7 (`WorldBoxClient`, all four tool shapes/handlers)
- Produces: a runnable stdio MCP server at `mcp-server/dist/index.js` after build.

- [ ] **Step 1: Write `mcp-server/src/index.ts`**

```typescript
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { WorldBoxClient } from "./httpClient.js";
import { getStateInputShape, getStateHandler } from "./tools/getState.js";
import { triggerEventInputShape, triggerEventHandler } from "./tools/triggerEvent.js";
import { setRuleInputShape, setRuleHandler } from "./tools/setRule.js";
import { listCapabilitiesInputShape, listCapabilitiesHandler } from "./tools/listCapabilities.js";

const client = new WorldBoxClient({
  baseUrl: process.env.WORLDBOX_BRIDGE_URL ?? "http://127.0.0.1:8765",
});

const server = new McpServer({ name: "worldbox-mcp", version: "0.1.0" });

server.tool(
  "worldbox_get_state",
  "Snapshot of live WorldBox world state: kingdoms (id, name, race, population, atWar), world tick, active disasters.",
  getStateInputShape,
  () => getStateHandler(client)
);

server.tool(
  "worldbox_trigger_event",
  "Trigger a one-off event in the running WorldBox game: spawn_actor (needs race), plague, or disaster. target is a kingdomId from worldbox_get_state, or a location for disaster.",
  triggerEventInputShape,
  (input) => triggerEventHandler(client, input)
);

server.tool(
  "worldbox_set_rule",
  "Change a global simulation rule in the running game: time_scale or growth_rate.",
  setRuleInputShape,
  (input) => setRuleHandler(client, input)
);

server.tool(
  "worldbox_list_capabilities",
  "List which WorldBox bridge capabilities actually loaded in the currently running game. Check this before assuming an event/rule is available.",
  listCapabilitiesInputShape,
  () => listCapabilitiesHandler(client)
);

const transport = new StdioServerTransport();
await server.connect(transport);
```

- [ ] **Step 2: Build**

Run: `cd mcp-server && npm run build`
Expected: `dist/index.js` and `dist/tools/*.js` created, no TypeScript errors

- [ ] **Step 3: Smoke-test the server starts and speaks stdio MCP**

Run: `cd mcp-server && echo '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}' | node dist/index.js`
Expected: a JSON-RPC response listing the 4 tools (`worldbox_get_state`, `worldbox_trigger_event`, `worldbox_set_rule`, `worldbox_list_capabilities`). It's fine that calling the tools themselves fails here — the mod isn't running yet (Tasks 9–17 build that side).

- [ ] **Step 4: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mcp-server/src/index.ts
git commit -m "feat: wire WorldBox MCP tools into stdio server entrypoint"
```

---

## Task 9: Register the MCP server with Claude Code

**Files:**
- Create: `.mcp.json`

**Interfaces:**
- Consumes: `mcp-server/dist/index.js` (Task 8)
- Produces: project-scoped MCP registration; no other task depends on this file's content, but it's required before any WorldBox tool can be invoked from Claude Code.

- [ ] **Step 1: Create `.mcp.json`**

```json
{
  "mcpServers": {
    "worldbox": {
      "command": "node",
      "args": ["mcp-server/dist/index.js"],
      "env": {
        "WORLDBOX_BRIDGE_URL": "http://127.0.0.1:8765"
      }
    }
  }
}
```

- [ ] **Step 2: Restart Claude Code in this project and verify the tools appear**

Reload/restart the Claude Code session in `/Users/saulpark/github/worldbox-mcp`. Ask it to list available tools, or check the MCP status. Expected: `worldbox_get_state`, `worldbox_trigger_event`, `worldbox_set_rule`, `worldbox_list_capabilities` are visible (calling them will fail until Task 11 exists — that's expected at this point).

- [ ] **Step 3: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add .mcp.json
git commit -m "chore: register worldbox MCP server at project scope"
```

---

## Task 10: WorldBox mod project skeleton

**⚠️ Architecture correction (2026-08-10):** the original version of this task assumed NML mods are built with `dotnet build` into a DLL, like a BepInEx plugin. That was wrong — verified by inspecting two real NML mods already installed on this machine
(`~/Library/Application Support/Steam/steamapps/common/WorldBox/Mods/RULERBOX_MOD` and `.../MARKAMI_5286_ECONOMYBOX`). The real mechanism:

- A mod is a folder under WorldBox's `Mods/` directory containing `mod.json` at its root and raw `.cs` source files under a `Code/` subfolder. **No build step, no DLL to hand-produce.**
- NeoModLoader bundles Roslyn (`Microsoft.CodeAnalysis.CSharp.dll`, confirmed at `.../StreamingAssets/mods/NML/Assemblies/`) and compiles every mod's `Code/` folder itself when the game launches, caching output at `.../StreamingAssets/mods/NML/CompiledMods/<mod-folder-name>.dll`.
- The entry point is a `MonoBehaviour`-derived class tagged with the `[NCMS.ModEntry]` attribute (from `NeoModLoader.dll`, which still implements the older `NCMS` namespace for compatibility) — not a custom `Init()` method. Setup goes in Unity's own `Awake()`/`Start()`.
- `mod.json`'s real fields, taken verbatim from both installed mods: `name`, `author`, `version`, `description`, `iconPath`, `GUID` (capital GUID as the key). No `EntryMethod` field exists.
- NML also ships a **publicized** copy of the game assembly — `.../StreamingAssets/mods/NML/Assembly-CSharp-Publicized.dll` — with private members made public. Decompile *that* file (not the plain `Assembly-CSharp.dll` under `Data/Managed/`) in Tasks 13–17; it's what real mods compile against, and its public surface usually means a direct method call/field access is enough, without needing a Harmony patch (though `0Harmony.dll` is available in the same `Assemblies/` folder if a task genuinely needs to intercept behavior rather than just call it).
- WorldBox's Unity player log lives at `~/Library/Logs/mkarpenko/WorldBox/Player.log` — this is where NML reports mod load/compile errors, and where this mod's own `Debug.Log` lines land. Every "verify" step in Tasks 10–17 checks this file.

Because deployment no longer needs a build step, this task also adds a small **devcheck** project — a `.csproj` that references the real assemblies purely so `dotnet build` can typecheck the mod's `.cs` files locally before copying them into the live game. It is never itself deployed; NML only ever sees the `Code/` folder and `mod.json`.

**Files:**
- Create: `mod/WorldBoxAgentBridge/mod.json`
- Create: `mod/WorldBoxAgentBridge/Code/Main.cs`
- Create: `mod/devcheck/WorldBoxAgentBridge.Devcheck.csproj`

**Interfaces:**
- Produces: `WorldBoxAgentBridge.Main` class (namespace `WorldBoxAgentBridge`, tagged `[NCMS.ModEntry]`) with `Awake()`/`Update()`/`OnDestroy()` — the entry point later tasks add behavior to.

- [ ] **Step 1: Create `mod/WorldBoxAgentBridge/mod.json`**

```json
{
  "name": "WorldBoxAgentBridge",
  "author": "saulpark",
  "version": "0.1.0",
  "description": "Local HTTP bridge for Claude to read and control a running WorldBox game.",
  "GUID": "WorldBoxAgentBridge.mod"
}
```

- [ ] **Step 2: Create `mod/WorldBoxAgentBridge/Code/Main.cs`**

```csharp
using NCMS;
using UnityEngine;

namespace WorldBoxAgentBridge
{
    [ModEntry]
    public class Main : MonoBehaviour
    {
        private void Awake()
        {
            Debug.Log("[WorldBoxAgentBridge] awake");
        }

        private void Update()
        {
        }

        private void OnDestroy()
        {
        }
    }
}
```

- [ ] **Step 3: Create `mod/devcheck/WorldBoxAgentBridge.Devcheck.csproj`**

Local-only typecheck harness. Not deployed to the game — references the real assemblies found on this machine at
`~/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/StreamingAssets/mods/NML/` (for `Assembly-CSharp-Publicized.dll` and `NeoModLoader.dll`) and `.../NML/Assemblies/` (for `0Harmony.dll`), plus `UnityEngine.CoreModule.dll` from `.../Data/Managed/`.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net472</TargetFramework>
    <AssemblyName>WorldBoxAgentBridge.Devcheck</AssemblyName>
    <LangVersion>latest</LangVersion>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="../WorldBoxAgentBridge/Code/**/*.cs" />
  </ItemGroup>
  <ItemGroup>
    <Reference Include="Assembly-CSharp-Publicized">
      <HintPath>/Users/saulpark/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/StreamingAssets/mods/NML/Assembly-CSharp-Publicized.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="NeoModLoader">
      <HintPath>/Users/saulpark/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/StreamingAssets/mods/NeoModLoader.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="0Harmony">
      <HintPath>/Users/saulpark/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/StreamingAssets/mods/NML/Assemblies/0Harmony.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="UnityEngine.CoreModule">
      <HintPath>/Users/saulpark/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/Managed/UnityEngine.CoreModule.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="Newtonsoft.Json">
      <HintPath>/Users/saulpark/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/Managed/Newtonsoft.Json.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>
</Project>
```

**Why Newtonsoft, not `System.Text.Json`:** a deployed mod is raw `.cs` source with no build file and no NuGet restore step — NML's Roslyn compiler can only reference assemblies already loaded by the game. Confirmed `System.Text.Json.dll` is **not** present anywhere in this WorldBox install; `Newtonsoft.Json.dll` **is** (`Data/Managed/Newtonsoft.Json.dll` — the game itself uses it, e.g. for save files), so that's the JSON library Tasks 14 and 17 use for parsing request bodies.

- [ ] **Step 4: Typecheck locally**

Run: `cd mod/devcheck && dotnet build`
Expected: build succeeds against `mod/WorldBoxAgentBridge/Code/Main.cs` with no errors. This confirms the code is at least syntactically/referentially valid before it ever touches the live game — it does **not** confirm NML will load it (only the game's own Roslyn compile + `[ModEntry]` discovery can confirm that).

- [ ] **Step 5: Deploy and verify it loads**

```bash
DEST="$HOME/Library/Application Support/Steam/steamapps/common/WorldBox/Mods/WorldBoxAgentBridge"
mkdir -p "$DEST/Code"
cp -R mod/WorldBoxAgentBridge/Code/. "$DEST/Code/"
cp mod/WorldBoxAgentBridge/mod.json "$DEST/mod.json"
```

**This step needs the human to launch WorldBox** (a GUI Steam game — nothing in this toolchain can launch and drive its window). Ask the user to start WorldBox now and leave it running. Once it's up, check the log:

```bash
tail -100 "$HOME/Library/Logs/mkarpenko/WorldBox/Player.log" | grep -i "WorldBoxAgentBridge\|error"
```

Expected: a `[WorldBoxAgentBridge] awake` line and no compile/load errors mentioning `WorldBoxAgentBridge`.

- [ ] **Step 6: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/mod.json mod/WorldBoxAgentBridge/Code/Main.cs mod/devcheck/WorldBoxAgentBridge.Devcheck.csproj
git commit -m "chore: scaffold WorldBoxAgentBridge NML mod skeleton"
```

---

## Task 11: Thread-safe command queue + HTTP listener + `/health`

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/CommandQueue.cs`
- Create: `mod/WorldBoxAgentBridge/Code/HttpServer.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`

**Interfaces:**
- Produces: `BridgeCommand` (fields: `Kind`, `Body`, `ResultJson`, `StatusCode`, `Done`), `CommandQueue.Enqueue(BridgeCommand)`, `CommandQueue.DrainOnMainThread(Action<BridgeCommand>)`, `HttpServer.Start(int port)` / `Stop()` — used by Task 12 onward (all `/state`, `/event`, `/rules` handlers dispatch through `CommandQueue`).

- [ ] **Step 1: Create `mod/WorldBoxAgentBridge/Code/CommandQueue.cs`**

```csharp
using System;
using System.Collections.Concurrent;
using System.Threading;

namespace WorldBoxAgentBridge
{
    public class BridgeCommand
    {
        public string Kind;
        public string Body;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        public string ResultJson;
        public int StatusCode = 200;
    }

    public static class CommandQueue
    {
        private static readonly ConcurrentQueue<BridgeCommand> _queue = new ConcurrentQueue<BridgeCommand>();

        public static void Enqueue(BridgeCommand command)
        {
            _queue.Enqueue(command);
        }

        // Must only be called from Unity's main thread (i.e. from inside Update()).
        public static void DrainOnMainThread(Action<BridgeCommand> execute)
        {
            while (_queue.TryDequeue(out var command))
            {
                try
                {
                    execute(command);
                }
                catch (Exception ex)
                {
                    command.StatusCode = 500;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"" + ex.Message.Replace("\"", "'") + "\"}";
                }
                finally
                {
                    command.Done.Set();
                }
            }
        }
    }
}
```

- [ ] **Step 2: Create `mod/WorldBoxAgentBridge/Code/HttpServer.cs`**

```csharp
using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityEngine;

namespace WorldBoxAgentBridge
{
    public class HttpServer
    {
        private readonly HttpListener _listener = new HttpListener();
        private Thread _thread;
        private volatile bool _running;

        public void Start(int port)
        {
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            _listener.Stop();
        }

        private void Loop()
        {
            while (_running)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = _listener.GetContext();
                }
                catch (Exception)
                {
                    if (!_running) return;
                    continue;
                }

                try
                {
                    HandleRequest(ctx);
                }
                catch (Exception ex)
                {
                    // Without this, an exception here would silently kill the
                    // background listener thread and take the whole bridge down.
                    Debug.LogError("[WorldBoxAgentBridge] HandleRequest threw: " + ex);
                }
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath;

            if (path == "/health" && ctx.Request.HttpMethod == "GET")
            {
                WriteJson(ctx, 200, "{\"ok\":true}");
                return;
            }

            string kind;
            switch (path)
            {
                case "/state": kind = "state"; break;
                case "/event": kind = "event"; break;
                case "/rules": kind = "rules"; break;
                case "/capabilities": kind = "capabilities"; break;
                default: kind = null; break;
            }

            if (kind == null)
            {
                WriteJson(ctx, 404, "{\"ok\":false,\"reason\":\"unknown endpoint\"}");
                return;
            }

            string body = "";
            if (ctx.Request.HttpMethod == "POST")
            {
                using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                {
                    body = reader.ReadToEnd();
                }
            }

            var command = new BridgeCommand { Kind = kind, Body = body };
            CommandQueue.Enqueue(command);

            if (!command.Done.Wait(TimeSpan.FromSeconds(5)))
            {
                WriteJson(ctx, 504, "{\"ok\":false,\"reason\":\"timed out waiting for game main thread\"}");
                return;
            }

            WriteJson(ctx, command.StatusCode, command.ResultJson ?? "{\"ok\":true}");
        }

        private void WriteJson(HttpListenerContext ctx, int status, string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }
    }
}
```

- [ ] **Step 3: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`**

```csharp
using NCMS;
using UnityEngine;

namespace WorldBoxAgentBridge
{
    [ModEntry]
    public class Main : MonoBehaviour
    {
        private HttpServer _server;

        private void Awake()
        {
            _server = new HttpServer();
            _server.Start(8765);
            Debug.Log("[WorldBoxAgentBridge] listening on 127.0.0.1:8765");
        }

        private void Update()
        {
            CommandQueue.DrainOnMainThread(Dispatch);
        }

        private void Dispatch(BridgeCommand command)
        {
            command.StatusCode = 501;
            command.ResultJson = "{\"ok\":false,\"reason\":\"not implemented yet\"}";
        }

        private void OnDestroy()
        {
            _server?.Stop();
        }
    }
}
```

- [ ] **Step 4: Typecheck locally, then deploy**

Run: `cd mod/devcheck && dotnet build` — confirm no errors.

Then sync the updated `Code/` folder into the live game (same target as Task 10 Step 5):

```bash
DEST="$HOME/Library/Application Support/Steam/steamapps/common/WorldBox/Mods/WorldBoxAgentBridge"
cp -R mod/WorldBoxAgentBridge/Code/. "$DEST/Code/"
```

Ask the user to quit and relaunch WorldBox so NML recompiles the mod (it compiles once at startup, not on file change).

- [ ] **Step 5: Verify `/health` over curl with the game running**

With WorldBox running (ask the user to confirm it's up), run: `curl -s http://127.0.0.1:8765/health`
Expected: `{"ok":true}`

Also run: `curl -s http://127.0.0.1:8765/state`
Expected: `{"ok":false,"reason":"not implemented yet"}` (confirms the queue/dispatch/thread-hop path works end to end before any game-specific logic exists)

If curl can't connect, check `tail -100 "$HOME/Library/Logs/mkarpenko/WorldBox/Player.log"` for a Roslyn compile error before assuming the HTTP code itself is wrong.

- [ ] **Step 6: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/CommandQueue.cs mod/WorldBoxAgentBridge/Code/HttpServer.cs mod/WorldBoxAgentBridge/Code/Main.cs
git commit -m "feat: add thread-safe command queue and local HTTP listener to mod"
```

---

## Task 12: Capabilities registry + `/capabilities` endpoint

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/Capabilities.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`

**Interfaces:**
- Consumes: `BridgeCommand`, `CommandQueue` (Task 11)
- Produces: `Capabilities.MarkLoaded(string name, bool loaded)`, `Capabilities.ToJson()` — every hook task from 13 onward calls `MarkLoaded` for its own capability name at `Awake()` time.

- [ ] **Step 1: Create `mod/WorldBoxAgentBridge/Code/Capabilities.cs`**

```csharp
using System.Collections.Generic;
using System.Text;

namespace WorldBoxAgentBridge
{
    public static class Capabilities
    {
        private static readonly Dictionary<string, bool> _loaded = new Dictionary<string, bool>
        {
            { "state", false },
            { "event.spawn_actor", false },
            { "event.plague", false },
            { "event.disaster", false },
            { "rules.time_scale", false },
            { "rules.growth_rate", false },
        };

        public static void MarkLoaded(string name, bool loaded)
        {
            _loaded[name] = loaded;
        }

        public static string ToJson()
        {
            var sb = new StringBuilder("{\"capabilities\":[");
            bool first = true;
            foreach (var kv in _loaded)
            {
                if (!first) sb.Append(",");
                first = false;
                sb.Append("{\"name\":\"").Append(kv.Key).Append("\",\"loaded\":").Append(kv.Value ? "true" : "false").Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}
```

- [ ] **Step 2: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`** — replace the `Dispatch` method

```csharp
        private void Dispatch(BridgeCommand command)
        {
            switch (command.Kind)
            {
                case "capabilities":
                    command.StatusCode = 200;
                    command.ResultJson = Capabilities.ToJson();
                    break;
                default:
                    command.StatusCode = 501;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"not implemented yet\"}";
                    break;
            }
        }
```

- [ ] **Step 3: Typecheck, deploy, verify over curl**

Run: `cd mod/devcheck && dotnet build` — confirm no errors. Then sync and ask the user to relaunch WorldBox (same as Task 11 Step 4).
Run: `curl -s http://127.0.0.1:8765/capabilities`
Expected: `{"capabilities":[{"name":"state","loaded":false},{"name":"event.spawn_actor","loaded":false},{"name":"event.plague","loaded":false},{"name":"event.disaster","loaded":false},{"name":"rules.time_scale","loaded":false},{"name":"rules.growth_rate","loaded":false}]}`

- [ ] **Step 4: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Capabilities.cs mod/WorldBoxAgentBridge/Code/Main.cs
git commit -m "feat: add capabilities registry and /capabilities endpoint"
```

---

## Task 13: Research + implement `/state`

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/Hooks/StateHook.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`
- Create: `docs/superpowers/plans/findings-worldbox-internals.md` (append to this file in every subsequent research task too — it's the running record of what Steps 1 found)

**Interfaces:**
- Consumes: `BridgeCommand`, `Capabilities` (Tasks 11–12)
- Produces: `StateHook.Handle(BridgeCommand command)` — called from `Main.Dispatch` for `case "state"`.

- [ ] **Step 1: Investigate — find the kingdom/world-state classes**

Decompile `Assembly-CSharp-Publicized.dll` (not the plain one under `Data/Managed/` — see Task 10's correction note; the publicized copy lives at `~/Library/Application Support/Steam/steamapps/common/WorldBox/worldbox.app/Contents/Resources/Data/StreamingAssets/mods/NML/Assembly-CSharp-Publicized.dll` and has the private members made public, matching what real mods compile against) in a .NET decompiler (ILSpy or dnSpy — both free; `ilspycmd` is a CLI option if a GUI isn't available: `dotnet tool install -g ilspycmd`). Search (Ctrl+Shift+T in ILSpy / Ctrl+Shift+K in dnSpy, or `ilspycmd -t <TypeName>` on the CLI) for these string fragments, which the WorldBox community wiki and workshop mods reference as user-visible concepts, to locate the backing classes:
  - `"Kingdom"` — find the class that represents a kingdom and holds a `List<>`/array of live kingdoms (likely a singleton manager). Note its exact class name, the field/property that exposes the live list, and the fields on a kingdom instance for name, race, population, at-war status.
  - `"Population"` or `"population"` — cross-reference against what you found above.
  - A world/tick manager — search `"Tick"` or `"WorldTime"` to find whatever exposes the current simulation tick.
  - A disasters/events manager — search `"Disaster"` to find what's currently active.

Record what you find in `docs/superpowers/plans/findings-worldbox-internals.md`:

```markdown
# WorldBox internals — findings

## /state
- Kingdom list: <ClassName>.<StaticFieldOrProperty> — record the real name here
- Kingdom fields: name=<field>, race=<field>, population=<field>, atWar=<field/method>
- World tick: <ClassName>.<field>
- Active disasters: <ClassName>.<field/method>
```

- [ ] **Step 2: Create `mod/WorldBoxAgentBridge/Code/Hooks/StateHook.cs`**

Use the class/member names recorded in Step 1 in place of the bracketed placeholders below — this is the one place in the plan where the exact identifiers are filled in from investigation output rather than pre-written, per the note at the top of this document.

```csharp
using System.Text;

namespace WorldBoxAgentBridge.Hooks
{
    public static class StateHook
    {
        public static void Handle(BridgeCommand command)
        {
            var sb = new StringBuilder();
            sb.Append("{\"kingdoms\":[");

            // TODO(fill from Step 1 findings): iterate the live kingdom list found above.
            // Example shape once wired up:
            // bool first = true;
            // foreach (var kingdom in <KingdomManagerClass>.<KingdomListMember>)
            // {
            //     if (!first) sb.Append(",");
            //     first = false;
            //     sb.Append("{\"id\":\"").Append(kingdom.<IdField>).Append("\",")
            //       .Append("\"name\":\"").Append(kingdom.<NameField>).Append("\",")
            //       .Append("\"race\":\"").Append(kingdom.<RaceField>).Append("\",")
            //       .Append("\"population\":").Append(kingdom.<PopulationField>).Append(",")
            //       .Append("\"atWar\":").Append(kingdom.<AtWarField> ? "true" : "false")
            //       .Append("}");
            // }

            sb.Append("],\"tick\":0,\"activeDisasters\":[]}");

            command.StatusCode = 200;
            command.ResultJson = sb.ToString();
        }
    }
}
```

- [ ] **Step 3: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`**

Add `Capabilities.MarkLoaded("state", true);` to `Awake()`, and in `Dispatch`, replace the `default` fallthrough for `"state"` with:

```csharp
                case "state":
                    Hooks.StateHook.Handle(command);
                    break;
```

- [ ] **Step 4: Typecheck, deploy, verify over curl with a game in progress**

Run: `cd mod/devcheck && dotnet build` — confirm no errors. Sync `Code/` to the live game and ask the user to relaunch WorldBox with at least one kingdom present in the loaded world (same deploy pattern as Task 11 Step 4 — this task cannot create a world or kingdoms itself; that needs the user's hands on the actual game).
Run: `curl -s http://127.0.0.1:8765/state`
Expected: JSON with at least one entry in `kingdoms` matching what's visible in-game, a nonzero `tick`. If the findings from Step 1 don't pan out (wrong field, wrong type), that's expected iteration — fix the hook, retypecheck, redeploy, retest, don't move on until the output matches the real game state. If curl fails outright, check `tail -100 "$HOME/Library/Logs/mkarpenko/WorldBox/Player.log"` for a compile error first.

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Hooks/StateHook.cs mod/WorldBoxAgentBridge/Code/Main.cs docs/superpowers/plans/findings-worldbox-internals.md
git commit -m "feat: implement /state by hooking WorldBox's kingdom manager"
```

---

## Task 14: Research + implement `POST /event` — `spawn_actor`

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/Hooks/SpawnActorHook.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`
- Modify: `docs/superpowers/plans/findings-worldbox-internals.md`

**Interfaces:**
- Consumes: `BridgeCommand`, `Capabilities` (Tasks 11–12), kingdom lookup from `StateHook` findings (Task 13) to resolve `target`
- Produces: `SpawnActorHook.Handle(BridgeCommand command)` — dispatched for `case "event"` when the request body's `type` is `spawn_actor`.

- [ ] **Step 1: Investigate — find actor spawning**

In the same decompiler session (against `Assembly-CSharp-Publicized.dll`, per Task 10/13), search for `"Spawn"` and the race names visible in-game (e.g. `"Orc"`, `"Human"`). Look for a manager method that takes a race/tile position and creates a new actor — since the assembly is publicized, this is very likely callable directly (no Harmony patch needed) once you find it. Tracing what the game's own "spawn tool" UI button calls (search for the tool/button's `OnClick`-style method) is the fastest path in. Record the class, method signature, and how a target location/kingdom is expressed (tile coordinates vs. kingdom object) in `docs/superpowers/plans/findings-worldbox-internals.md` under a new `## event.spawn_actor` heading.

- [ ] **Step 2: Create `mod/WorldBoxAgentBridge/Code/Hooks/SpawnActorHook.cs`**

```csharp
namespace WorldBoxAgentBridge.Hooks
{
    public static class SpawnActorHook
    {
        // eventInput is the parsed { type, target, race } body from the /event request.
        public static void Handle(BridgeCommand command, string target, string race)
        {
            if (string.IsNullOrEmpty(race))
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"race is required for spawn_actor\"}";
                return;
            }

            // TODO(fill from Step 1 findings): resolve `target` to a kingdom/tile using
            // the same lookup StateHook uses, then call the game's spawn method found above.
            // On failure to resolve target, set:
            // command.StatusCode = 400; command.ResultJson = "{\"ok\":false,\"reason\":\"kingdom not found\"}"; return;

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
```

- [ ] **Step 3: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`**

Parse the JSON body with `Newtonsoft.Json` (see Task 10's correction note — this is the JSON library actually bundled with the game; `System.Text.Json` is not available to a deployed mod) and route `"event"` by parsed `type`:

```csharp
                case "event":
                {
                    var body = Newtonsoft.Json.Linq.JObject.Parse(command.Body);
                    var type = body.Value<string>("type");
                    var target = body.Value<string>("target");
                    var race = body.Value<string>("race");
                    switch (type)
                    {
                        case "spawn_actor":
                            Hooks.SpawnActorHook.Handle(command, target, race);
                            break;
                        default:
                            command.StatusCode = 501;
                            command.ResultJson = "{\"ok\":false,\"reason\":\"event type not implemented yet\"}";
                            break;
                    }
                    break;
                }
```

Add `Capabilities.MarkLoaded("event.spawn_actor", true);` to `Awake()`.

- [ ] **Step 4: Typecheck, deploy, verify over curl with a game in progress**

Run: `cd mod/devcheck && dotnet build` — confirm no errors. Sync `Code/` and ask the user to relaunch WorldBox with a kingdom to target.
Run: `curl -s -X POST http://127.0.0.1:8765/event -d '{"type":"spawn_actor","target":"<real-kingdom-id-from-/state>","race":"orc"}'`
Expected: `{"ok":true}` and a new orc actor visible in that kingdom in-game.

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Hooks/SpawnActorHook.cs mod/WorldBoxAgentBridge/Code/Main.cs docs/superpowers/plans/findings-worldbox-internals.md
git commit -m "feat: implement spawn_actor event"
```

---

## Task 15: Research + implement `POST /event` — `plague`

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/Hooks/PlagueHook.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`
- Modify: `docs/superpowers/plans/findings-worldbox-internals.md`

**Interfaces:**
- Consumes: `BridgeCommand`, `Capabilities`, kingdom lookup (same as Task 14)
- Produces: `PlagueHook.Handle(BridgeCommand command, string target)` — dispatched for `type == "plague"`.

- [ ] **Step 1: Investigate — find the plague trigger**

Search the decompiled `Assembly-CSharp-Publicized.dll` for `"Plague"`. WorldBox has an in-game "Plague" power/disaster the player can cast on a kingdom or tile from the UI — trace that power's activation method the same way as Task 14 Step 1 (find the UI action, follow it to the manager call). Record class/method and the shape of the target it expects (kingdom object vs. tile) under `## event.plague` in the findings file.

- [ ] **Step 2: Create `mod/WorldBoxAgentBridge/Code/Hooks/PlagueHook.cs`**

```csharp
namespace WorldBoxAgentBridge.Hooks
{
    public static class PlagueHook
    {
        public static void Handle(BridgeCommand command, string target)
        {
            // TODO(fill from Step 1 findings): resolve `target` to a kingdom and call
            // the game's plague-trigger method found above.
            // On failure to resolve target, set:
            // command.StatusCode = 400; command.ResultJson = "{\"ok\":false,\"reason\":\"kingdom not found\"}"; return;

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
```

- [ ] **Step 3: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`** — add to the `type` switch inside `case "event"`

```csharp
                        case "plague":
                            Hooks.PlagueHook.Handle(command, target);
                            break;
```

Add `Capabilities.MarkLoaded("event.plague", true);` to `Awake()`.

- [ ] **Step 4: Typecheck, deploy, verify over curl**

Run: `cd mod/devcheck && dotnet build` — confirm no errors. Sync `Code/` and ask the user to relaunch WorldBox.
Run: `curl -s -X POST http://127.0.0.1:8765/event -d '{"type":"plague","target":"<real-kingdom-id>"}'`
Expected: `{"ok":true}` and the plague effect visible on that kingdom in-game within a few ticks.

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Hooks/PlagueHook.cs mod/WorldBoxAgentBridge/Code/Main.cs docs/superpowers/plans/findings-worldbox-internals.md
git commit -m "feat: implement plague event"
```

---

## Task 16: Research + implement `POST /event` — `disaster`

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/Hooks/DisasterHook.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`
- Modify: `docs/superpowers/plans/findings-worldbox-internals.md`

**Interfaces:**
- Consumes: `BridgeCommand`, `Capabilities`
- Produces: `DisasterHook.Handle(BridgeCommand command, string target)` — dispatched for `type == "disaster"`. Per the v1 scope in the spec, pick one concrete disaster (meteor) rather than a generic disaster picker.

- [ ] **Step 1: Investigate — find the meteor/disaster trigger**

Search for `"Meteor"` in the decompiled `Assembly-CSharp-Publicized.dll` (WorldBox's meteor strike is one of its built-in powers). Trace its UI action to the manager method the same way as prior tasks. Note whether it targets a tile coordinate or a kingdom, and what coordinate type it expects. Record under `## event.disaster` in the findings file.

- [ ] **Step 2: Create `mod/WorldBoxAgentBridge/Code/Hooks/DisasterHook.cs`**

```csharp
namespace WorldBoxAgentBridge.Hooks
{
    public static class DisasterHook
    {
        public static void Handle(BridgeCommand command, string target)
        {
            // TODO(fill from Step 1 findings): resolve `target` (kingdom id or "x,y" tile
            // string, per whatever the investigation found) and call the meteor-trigger
            // method found above.
            // On failure to resolve target, set:
            // command.StatusCode = 400; command.ResultJson = "{\"ok\":false,\"reason\":\"invalid target\"}"; return;

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
```

- [ ] **Step 3: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`** — add to the `type` switch inside `case "event"`

```csharp
                        case "disaster":
                            Hooks.DisasterHook.Handle(command, target);
                            break;
```

Add `Capabilities.MarkLoaded("event.disaster", true);` to `Awake()`.

- [ ] **Step 4: Typecheck, deploy, verify over curl**

Run: `cd mod/devcheck && dotnet build` — confirm no errors. Sync `Code/` and ask the user to relaunch WorldBox.
Run: `curl -s -X POST http://127.0.0.1:8765/event -d '{"type":"disaster","target":"<kingdom-id-or-tile-per-findings>"}'`
Expected: `{"ok":true}` and a meteor strike visible in-game at/near the target.

- [ ] **Step 5: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Hooks/DisasterHook.cs mod/WorldBoxAgentBridge/Code/Main.cs docs/superpowers/plans/findings-worldbox-internals.md
git commit -m "feat: implement disaster (meteor) event"
```

---

## Task 17: Research + implement `POST /rules` — `time_scale` (growth_rate deferred)

**⚠️ Scope correction (2026-08-10):** the controller's investigation (via `ilspycmd` against
`Assembly-CSharp-Publicized.dll`) found `time_scale` is a simple settable field, but found **no**
global population-growth-rate multiplier anywhere in the game — `Config`, `Subspecies`, and
`Actor.canBreed()` were all checked and ruled out; growth appears to be governed by decentralized
per-actor AI behaviour-tree logic with no single dial to turn. Full findings in
`docs/superpowers/plans/findings-worldbox-internals.md` under `## rules.growth_rate — NOT FOUND, needs a decision`.
The user chose to ship v1 without `growth_rate` rather than sink further investigation time into the AI
behaviour system. This task now implements `time_scale` only; `growth_rate` stays permanently
unimplemented for v1 (`Capabilities` keeps reporting `rules.growth_rate: false`, and `RulesHook`
returns a clear "not implemented" reason rather than a generic "unknown param" for that specific value).

**Files:**
- Create: `mod/WorldBoxAgentBridge/Code/Hooks/RulesHook.cs`
- Modify: `mod/WorldBoxAgentBridge/Code/Main.cs`

**Interfaces:**
- Consumes: `BridgeCommand`, `Capabilities`
- Produces: `RulesHook.Handle(BridgeCommand command, string param, double value)` — dispatched for `case "rules"`.

- [ ] **Step 1: Create `mod/WorldBoxAgentBridge/Code/Hooks/RulesHook.cs`**

```csharp
namespace WorldBoxAgentBridge.Hooks
{
    public static class RulesHook
    {
        public static void Handle(BridgeCommand command, string param, double value)
        {
            switch (param)
            {
                case "time_scale":
                    if (Config.time_scale_asset == null)
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"no world loaded yet\"}";
                        return;
                    }
                    Config.time_scale_asset.multiplier = (float)value;
                    break;
                case "growth_rate":
                    command.StatusCode = 501;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"growth_rate not implemented in this version\"}";
                    return;
                default:
                    command.StatusCode = 400;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"unknown rule param\"}";
                    return;
            }

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
```

- [ ] **Step 2: Modify `mod/WorldBoxAgentBridge/Code/Main.cs`** — replace the `"rules"` case

```csharp
                case "rules":
                {
                    var body = Newtonsoft.Json.Linq.JObject.Parse(command.Body);
                    var param = body.Value<string>("param");
                    var value = body.Value<double>("value");
                    Hooks.RulesHook.Handle(command, param, value);
                    break;
                }
```

Add `Capabilities.MarkLoaded("rules.time_scale", true);` to `Awake()`. Do **not** mark `rules.growth_rate`
as loaded — it stays `false` (the default from Task 12), honestly reflecting that it isn't implemented.

- [ ] **Step 3: Typecheck, deploy, verify over curl**

Run: `cd mod/devcheck && dotnet build` — confirm no errors. Sync `Code/` and ask the user to relaunch WorldBox.
Run: `curl -s -X POST http://127.0.0.1:8765/rules -d '{"param":"time_scale","value":3}'`
Expected: `{"ok":true}` and the game visibly speeds up.
Run: `curl -s -X POST http://127.0.0.1:8765/rules -d '{"param":"growth_rate","value":2}'`
Expected: `501 {"ok":false,"reason":"growth_rate not implemented in this version"}` — this is the correct,
intended response, not a bug.
Run: `curl -s http://127.0.0.1:8765/capabilities`
Expected: `rules.time_scale: true`, `rules.growth_rate: false`.

- [ ] **Step 4: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add mod/WorldBoxAgentBridge/Code/Hooks/RulesHook.cs mod/WorldBoxAgentBridge/Code/Main.cs
git commit -m "feat: implement time_scale rule (growth_rate deferred, no global lever found)"
```

---

## Task 18: End-to-end integration checklist + README

**Files:**
- Create: `README.md`

**Interfaces:**
- Consumes: everything from Tasks 1–17
- Produces: nothing consumed by later tasks — this is the terminal task.

- [ ] **Step 1: Create `README.md`**

```markdown
# worldbox-mcp

Lets Claude read live WorldBox world state and trigger a curated set of events/rules
during a play session, via an in-game mod (`WorldBoxAgentBridge`) bridged to an MCP
server. See `docs/superpowers/specs/2026-08-10-worldbox-mcp-design.md` for the design
and `docs/superpowers/plans/findings-worldbox-internals.md` for the WorldBox internals
this depends on.

## Setup

1. Typecheck the mod locally: `cd mod/devcheck && dotnet build`. Then deploy it —
   NML mods are raw source, not a build artifact, so this is a copy, not a build:
   ```bash
   DEST="$HOME/Library/Application Support/Steam/steamapps/common/WorldBox/Mods/WorldBoxAgentBridge"
   mkdir -p "$DEST/Code"
   cp -R mod/WorldBoxAgentBridge/Code/. "$DEST/Code/"
   cp mod/WorldBoxAgentBridge/mod.json "$DEST/mod.json"
   ```
   NeoModLoader compiles `Code/` itself the next time WorldBox launches — check
   `~/Library/Logs/mkarpenko/WorldBox/Player.log` for compile errors if it doesn't load.
2. Build the MCP server: `cd mcp-server && npm install && npm run build`.
3. `.mcp.json` in this repo root registers the server with Claude Code at project
   scope — restart Claude Code in this folder to pick it up.

## Known limitations

- **`growth_rate` is not implemented.** Investigation found no global population-growth
  multiplier anywhere in the game (checked `Config`, `Subspecies`, `Actor.canBreed()` —
  growth is driven by decentralized per-actor AI behaviour logic, not a single dial).
  `worldbox_set_rule` still accepts `growth_rate` as an input and the mod returns a
  clear `501 {"reason":"growth_rate not implemented in this version"}` rather than a
  generic error, so this is discoverable rather than a silent gap. `worldbox_list_capabilities`
  reports `rules.growth_rate: false`. See `docs/superpowers/plans/findings-worldbox-internals.md`
  for what was ruled out, if this is revisited later.

## Manual integration checklist

Run this once after any change to the mod or the MCP server, with WorldBox running
and a world loaded that has at least two kingdoms:

- [ ] `curl http://127.0.0.1:8765/health` → `{"ok":true}`
- [ ] `worldbox_get_state` (from Claude Code) → returns real kingdoms matching what's
      on screen
- [ ] `worldbox_list_capabilities` → `state`, `event.spawn_actor`, `event.plague`,
      `event.disaster`, `rules.time_scale` all report `loaded: true`; `rules.growth_rate`
      correctly reports `loaded: false` (see Known Limitations above)
- [ ] `worldbox_trigger_event` with `type: spawn_actor` → new adult actor appears in
      the target kingdom in-game
- [ ] `worldbox_trigger_event` with `type: plague` → plague effect appears on the
      target kingdom
- [ ] `worldbox_trigger_event` with `type: disaster` → meteor strike appears at/near
      the target
- [ ] `worldbox_set_rule` with `param: time_scale` → game speed visibly changes
- [ ] `worldbox_set_rule` with `param: growth_rate` → returns a clear 501, not a crash
      or a silent no-op
- [ ] Quit WorldBox, then `worldbox_get_state` from Claude Code → clear error, not a
      hang or crash
```

- [ ] **Step 2: Run the checklist above once, end to end**

This is the final verification for the whole plan — every box above must be checked against the real running game before calling the project done.

- [ ] **Step 3: Commit**

```bash
cd /Users/saulpark/github/worldbox-mcp
git add README.md
git commit -m "docs: add setup instructions and manual integration checklist"
```
