import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import ts from "typescript";
import createClient from "openapi-fetch";

function serverApi() {
  const source = readFileSync(new URL("../../../packages/shared/api/server.ts", import.meta.url), "utf8");
  const js = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022, esModuleInterop: true },
  }).outputText;
  const exports = {};
  const imports = { "server-only": {}, "openapi-fetch": createClient, "./origin": { apiInternalUrl: "http://localhost" } };
  new Function("exports", "require", js)(exports, name => imports[name]);
  return exports.api;
}

test("server API enforces a fresh 10s deadline per request and preserves caller cancellation", async t => {
  const deadlines = [];
  const requests = [];
  t.mock.method(AbortSignal, "timeout", ms => {
    const controller = new AbortController();
    deadlines.push({ ms, controller });
    return controller.signal;
  });
  t.mock.method(globalThis, "fetch", async (input, init) => {
    const request = new Request(input, init);
    requests.push(request);
    return Response.json([]);
  });
  const api = serverApi();
  const caller = new AbortController();
  await api.GET("/api/v1/categories");
  await api.GET("/api/v1/categories", { signal: caller.signal, cache: "no-store", redirect: "error" });
  assert.deepEqual(deadlines.map(d => d.ms), [10_000, 10_000]);
  deadlines[0].controller.abort();
  assert.equal(requests[0].signal.aborted, true);
  assert.equal(requests[1].signal.aborted, false);
  assert.equal(requests[1].cache, "no-store");
  assert.equal(requests[1].redirect, "error");
  caller.abort();
  assert.equal(requests[1].signal.aborted, true);
});
