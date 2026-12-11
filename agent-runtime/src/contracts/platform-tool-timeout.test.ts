// A platform server that accepts a tool call and never answers must fail that call, not the run:
// the SDK ends it at the platform tool timeout and hands the model a tool error, and the run
// finishes. The timeout is shortened through the spawner, so the test waits on the run, not a
// clock. The run token rides the call, so its terminal checkpoint is checked for the token too.
// Zero model cost.
import { describe, expect, it } from "bun:test";
import { createServer, type IncomingMessage, type ServerResponse } from "node:http";
import type { AddressInfo } from "node:net";
import { join } from "node:path";
import { decodeCheckpointManifest } from "../checkpoint-bundle.js";
import type { CheckpointBundle } from "../checkpoint-store.js";
import { UID_POOL_BASE } from "../config.js";
import { createLocalDocumentStore } from "../document-store.js";
import { createLogger } from "../logger.js";
import { isRecord } from "../narrow.js";
import { createRunSpawner } from "../run-spawner.js";
import { PLATFORM_MCP_TOOL_PREFIX } from "../run-tool-names.js";
import { createUidPool } from "../uid-pool.js";
import { RESERVED_WORKSPACE_DIRS } from "../workspace-layout.js";
import { startLiveRun } from "./live-run.js";
import { SCRIPTED_FINAL_TEXT, SCRIPTED_RUN_MARKER } from "./scripted-run-contract.js";

const RUN_TIMEOUT_MS = 180000;
// The SDK ignores a server timeout under one second.
const TOOL_TIMEOUT_MS = 2000;
const EXECUTION_ID = "platform-tool-timeout";
const MODEL = "claude-sonnet-5-5";
const API_KEY = "sk-ant-api03-PLATFORM-TOOL-TIMEOUT";
const RUN_TOKEN = "ENG1165-TURN-TOKEN-7d2e41b9c0";
const TOOL_NAME = "propose_paragraph_edit";
const RUNS_UNDER_QEMU = process.env["EMULATED_PLATFORM"] === "true";

type SilentMcpStub = { url: string; toolCalls: () => number; close: () => Promise<void> };

async function bodyOf(request: IncomingMessage): Promise<string> {
  const chunks: Buffer[] = [];
  for await (const chunk of request) {
    chunks.push(Buffer.isBuffer(chunk) ? chunk : Buffer.from(String(chunk)));
  }
  return Buffer.concat(chunks).toString("utf8");
}

function parsedOrUndefined(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return undefined;
  }
}

function answer(response: ServerResponse, id: unknown, result: unknown): void {
  response.writeHead(200, { "content-type": "application/json" });
  response.end(JSON.stringify({ jsonrpc: "2.0", id, result }));
}

// Lists one tool and leaves every call of it unanswered, its connection open.
async function startSilentMcpStub(): Promise<SilentMcpStub> {
  let toolCalls = 0;
  const server = createServer((request, response) => {
    void (async () => {
      if (request.method !== "POST") {
        response.writeHead(405).end();
        return;
      }
      const message = parsedOrUndefined(await bodyOf(request));
      if (!isRecord(message)) {
        response.writeHead(400).end();
        return;
      }
      if (!("id" in message)) {
        response.writeHead(202).end();
        return;
      }
      if (message["method"] === "initialize") {
        answer(response, message["id"], {
          protocolVersion: "2025-06-18",
          capabilities: { tools: {} },
          serverInfo: { name: "platform-stub", version: "0.0.0" },
        });
        return;
      }
      if (message["method"] === "tools/list") {
        answer(response, message["id"], {
          tools: [
            {
              name: TOOL_NAME,
              description: "Records a proposal.",
              inputSchema: { type: "object", properties: { paragraphId: { type: "string" } } },
            },
          ],
        });
        return;
      }
      if (message["method"] === "tools/call") {
        toolCalls += 1;
        return;
      }
      answer(response, message["id"], {});
    })().catch(() => response.destroy());
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address() as AddressInfo;
  return {
    url: `http://127.0.0.1:${port}/mcp`,
    toolCalls: () => toolCalls,
    close: () =>
      new Promise((resolve) => {
        server.close(() => resolve());
        server.closeAllConnections();
      }),
  };
}

function checkpointText(checkpoint: CheckpointBundle, workspaceRoot: string): string {
  const manifest = decodeCheckpointManifest(checkpoint.bytes, {
    workspaceRoot,
    reservedWorkspaceDirs: RESERVED_WORKSPACE_DIRS,
  });
  const files = Object.values(manifest.files).map((encoded) =>
    Buffer.from(encoded, "base64").toString("utf8"),
  );
  return [JSON.stringify({ ...manifest, files: Object.keys(manifest.files) }), ...files].join("\n");
}

describe("a platform tool call the server never answers", () => {
  it(
    "ends with a tool error at the timeout, the run finishes, and the checkpoint holds no token",
    async () => {
      const live = await startLiveRun({
        name: "platform-tool-timeout",
        apiKey: API_KEY,
        model: MODEL,
        script: {
          toolCommand: `echo ${SCRIPTED_RUN_MARKER}`,
          firstToolUse: { name: `${PLATFORM_MCP_TOOL_PREFIX}${TOOL_NAME}`, input: { paragraphId: "p-1" } },
          finalText: SCRIPTED_FINAL_TEXT,
        },
        proxyLogger: createLogger({ level: "error" }),
      });
      const mcp = await startSilentMcpStub();
      const checkpoints: CheckpointBundle[] = [];
      try {
        const spawnRun = createRunSpawner({
          pool: createUidPool({ baseUid: UID_POOL_BASE, size: 1 }),
          workspaceRoot: live.workspaceRoot,
          tmpRoot: live.tmpRoot,
          subprocessEnv: live.subprocessEnv,
          modelProvider: { provider: "anthropic", proxy: { apiKey: API_KEY } },
          buildIdentity: { version: "0.0.0-test", revision: "testrev" },
          pauseGraceMs: 60_000,
          documentStore: createLocalDocumentStore(join(live.scratch, "documents")),
          logger: createLogger({ level: "error" }),
        });
        const run = spawnRun(
          { executionId: EXECUTION_ID, prompt: "Propose an edit to paragraph p-1, then stop." },
          {
            deadlineMs: RUN_TIMEOUT_MS - 30_000,
            maxBudgetUsd: 1,
            maxTurns: 5,
            mcpServerUrl: mcp.url,
            runToken: RUN_TOKEN,
            mcpToolTimeoutMs: TOOL_TIMEOUT_MS,
            onTerminalCheckpoint: (input) => {
              checkpoints.push(input.checkpoint);
              return Promise.resolve();
            },
          },
        );
        if (RUNS_UNDER_QEMU) {
          await expect(run).rejects.toThrow();
          return;
        }
        expect((await run).output).toBe(SCRIPTED_FINAL_TEXT);
        expect(live.stub.observations.toolNamesOffered).toContain(`${PLATFORM_MCP_TOOL_PREFIX}${TOOL_NAME}`);
        expect(mcp.toolCalls()).toBe(1);
        expect(live.stub.observations.erroredToolResults).toBeGreaterThan(0);
        expect(live.stub.observations.toolResultTexts.join("\n")).toMatch(/timed out|timeout/i);
        const text = checkpoints
          .map((checkpoint) => checkpointText(checkpoint, live.workspaceRoot))
          .join("\n");
        expect(checkpoints.length).toBe(1);
        expect(text).not.toContain(RUN_TOKEN);
      } finally {
        await mcp.close();
        await live.close();
      }
    },
    RUN_TIMEOUT_MS,
  );
});
