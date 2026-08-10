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

test("get() distinguishes a timeout (slow server) from a connection failure", async () => {
  const stub = await startStubServer((_req, res) => {
    setTimeout(() => {
      res.writeHead(200, { "Content-Type": "application/json" });
      res.end(JSON.stringify({ ok: true }));
    }, 500);
  });
  const client = new WorldBoxClient({ baseUrl: stub.url, timeoutMs: 50 });
  await assert.rejects(
    () => client.get("/state"),
    (err: unknown) => {
      assert.ok(err instanceof WorldBoxUnavailableError);
      assert.match(err.message, /no respondió a tiempo/);
      return true;
    }
  );
  await stub.close();
});
