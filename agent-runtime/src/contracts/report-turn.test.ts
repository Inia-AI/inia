// A report conversation's turn as the platform sends it: a chat-class start with report-shaped
// documents and no MCP server, then a continuation that resumes the same session with the out/
// file the platform re-carries. Real HTTP server, real admission queue, real spawner, run child,
// sandbox and CLI, against the scripted Anthropic stub through the key holder. Zero model cost.
import { describe, expect, it } from "bun:test";
import { join } from "node:path";
import { createAdmissionQueue } from "../admission-queue.js";
import { createLocalCheckpointStore } from "../checkpoint-store.js";
import {
  DEFAULT_LIBREOFFICE_POOL_SIZE,
  DEFAULT_RETAINED_OUTPUT_RESERVATION_BYTES,
  RETAINED_OUTPUT_WORST_CASE_BYTES,
  RUN_BUDGET_CEILING_USD,
  RUN_DEADLINE_CEILING_MS,
  type ServerConfig,
  UID_POOL_BASE,
} from "../config.js";
import { createLocalDocumentStore } from "../document-store.js";
import { RUNTIME_ENVIRONMENT_SECTION } from "../environment-section.js";
import { sha256Hex } from "../hash.js";
import { createLogger } from "../logger.js";
import { jsonLineSink } from "../loopback-test-helpers.js";
import { isRecord } from "../narrow.js";
import { createRunFilesView } from "../run-files.js";
import { createRunSpawner } from "../run-spawner.js";
import { type RunApiServer, startServer } from "../server.js";
import { createPoolUidTreeRemover } from "../setpriv.js";
import { createUidPool } from "../uid-pool.js";
import { ARTIFACTS_DIR_NAME, attemptRunDirAccess, TRACES_DIR_NAME } from "../workspace-layout.js";
import { startLiveRun } from "./live-run.js";

const TEST_TIMEOUT_MS = 240000;
const FIRST_TURN = "report-turn-1";
const SECOND_TURN = "report-turn-2";
const MODEL = "claude-sonnet-5-5";
const API_KEY = "sk-ant-api03-REPORT-TURN";
const REPORT_ID = "4f0c2a";
const CALLER_SYSTEM_PROMPT = "ENG1159_CALLER_SYSTEM_PROMPT: you answer questions about one report.";
const FIRST_PROMPT = "ENG1159_FIRST_QUESTION: what drove revenue?";
const SECOND_PROMPT = "ENG1159_SECOND_QUESTION: and the margin?";
const FINAL_TEXT = "ENG1159_FINAL_ANSWER";
const PARAGRAPH_TEXT = "ENG1159_PARAGRAPH Revenue rose to 412.";
const PAGE_TEXT = "ENG1159_PAGE_TEXT Note 14. Lease liabilities.";
const RECARRIED_TEXT = "ENG1159_RECARRIED_ANSWER";
const EGRESS_OPEN = "ENG1159_EGRESS_OPEN";
const EGRESS_REFUSED = "ENG1159_EGRESS_REFUSED";
const PROXY_OPEN = "ENG1159_PROXY_OPEN";
const PROXY_REFUSED = "ENG1159_PROXY_REFUSED";
const PAGES_NAME = `report-${REPORT_ID}.in.annual.pdf.pages.txt`;

const RUNS_UNDER_QEMU = process.env["EMULATED_PLATFORM"] === "true";

type Staged = { name: string; text: string; mediaType: string };

// The files a report turn stages, flat names as the platform's stager writes them.
const REPORT_FILES: Staged[] = [
  {
    name: "report.json",
    text: JSON.stringify({
      sections: [{ id: "s1", title: "Results", paragraphs: [{ id: "p1", text: PARAGRAPH_TEXT }] }],
    }),
    mediaType: "application/json",
  },
  {
    name: "data.json",
    text: JSON.stringify([{ name: "data-1", json: { revenue: 412 } }]),
    mediaType: "application/json",
  },
  {
    name: `report-${REPORT_ID}.documents.json`,
    text: JSON.stringify({
      documents: [{ role: "input", name: "annual.pdf", text: PAGES_NAME, pageMarker: "a1b2c3" }],
    }),
    mediaType: "application/json",
  },
  {
    name: PAGES_NAME,
    text: `annual.pdf (input), 1 pages\n\n=== a1b2c3 page 1 ===\n${PAGE_TEXT}\n`,
    mediaType: "text/plain",
  },
  {
    name: `report-${REPORT_ID}.in.annual.pdf`,
    text: "%PDF-1.7 a stand-in original",
    mediaType: "application/pdf",
  },
];

function documentsBody(): Record<string, unknown>[] {
  return REPORT_FILES.map((file) => ({
    name: file.name,
    contentBase64: Buffer.from(file.text).toString("base64"),
    mediaType: file.mediaType,
  }));
}

// The same command each turn: list out/ before writing to it, read the staged files, try to reach
// an outside host directly and through the sandbox's proxy, then leave two files in out/.
const TOOL_COMMAND = [
  "ls -A out 2>/dev/null | sed 's/^/OUT:/'",
  "cat out/answer.md 2>/dev/null",
  "cat docs/report.json",
  `cat docs/${PAGES_NAME}`,
  `timeout 5 bash -c 'echo > /dev/tcp/1.1.1.1/443' 2>/dev/null && echo ${EGRESS_OPEN} || echo ${EGRESS_REFUSED}`,
  `timeout 10 curl -s -m 5 -o /dev/null https://example.com 2>/dev/null && echo ${PROXY_OPEN} || echo ${PROXY_REFUSED}`,
  "mkdir -p out && echo first-turn > out/answer.md && echo scratch > out/scratch.md",
].join("; ");

function reportTurnConfig(scratch: string): ServerConfig {
  return {
    port: 0,
    logLevel: "debug",
    auth: { disabled: true },
    modelProvider: { provider: "anthropic", proxy: { apiKey: API_KEY } },
    bodyLimitBytes: 8 * 1024 * 1024,
    inflightUploadBudgetBytes: 384 * 1024 * 1024,
    retainedInputBudgetBytes: 64 * 1024 * 1024,
    retainedOutputBudgetBytes: Number.MAX_SAFE_INTEGER,
    documentBudgetBytes: 4 * 1024 * 1024,
    requestPhaseTimeoutMs: 10_000,
    fuses: {
      deadlineMs: { defaultValue: 600_000, ceiling: RUN_DEADLINE_CEILING_MS },
      maxBudgetUsd: { defaultValue: 1, ceiling: RUN_BUDGET_CEILING_USD },
      maxTurns: { defaultValue: 10, ceiling: 10 },
      maxRetainedOutputBytes: {
        defaultValue: DEFAULT_RETAINED_OUTPUT_RESERVATION_BYTES,
        ceiling: RETAINED_OUTPUT_WORST_CASE_BYTES,
      },
    },
    pauseGraceMinutes: 0,
    admissionClasses: {
      chatReservedSlots: 0,
      chatMaxSlots: 1,
      chatBorrowHeadroomSlots: 0,
    },
    libreOfficePoolSize: DEFAULT_LIBREOFFICE_POOL_SIZE,
    checkpointRoot: join(scratch, "checkpoints"),
    documentRoot: join(scratch, "documents"),
    subprocessEnv: {},
    allowedModels: [MODEL],
    pinnedModel: MODEL,
    buildIdentity: { version: "0.0.0-test", revision: "testrev" },
  };
}

async function settled(baseUrl: string, executionId: string): Promise<Record<string, unknown>> {
  for (;;) {
    const response = await fetch(`${baseUrl}/v1/runs/${executionId}`, { headers: { connection: "close" } });
    const body: unknown = await response.json();
    if (isRecord(body) && body["status"] !== "running" && body["status"] !== "queued") {
      return body;
    }
    // Waits on purpose: the monitor route is the platform's own polling surface.
    await Bun.sleep(250);
  }
}

function sessionIdOf(monitor: Record<string, unknown>): unknown {
  return isRecord(monitor["result"]) ? monitor["result"]["sessionId"] : undefined;
}

describe("a report turn and its continuation", () => {
  it(
    "admits a chat turn with no network that reads the report files, then resumes it with exactly the re-carried out/ file",
    async () => {
      const lines: Record<string, unknown>[] = [];
      const logger = createLogger({ level: "debug", sink: jsonLineSink(lines) });
      const live = await startLiveRun({
        name: "report-turn",
        apiKey: API_KEY,
        model: MODEL,
        script: { toolCommand: TOOL_COMMAND, finalText: FINAL_TEXT, restartsOnEachPrompt: true },
        proxyLogger: logger,
      });
      const { stub } = live;
      let server: RunApiServer | undefined;
      try {
        const config = reportTurnConfig(live.scratch);
        const pool = createUidPool({ baseUid: UID_POOL_BASE, size: 1 });
        const admission = createAdmissionQueue(
          { poolSize: 1, ...config.admissionClasses },
          { freeSlots: () => pool.available() },
        );
        pool.onFreed(() => admission.notifySlotFreed());
        const checkpointStore = createLocalCheckpointStore(config.checkpointRoot);
        const documentStore = createLocalDocumentStore(config.documentRoot);
        const spawnRun = createRunSpawner({
          pool,
          workspaceRoot: live.workspaceRoot,
          tmpRoot: live.tmpRoot,
          subprocessEnv: live.subprocessEnv,
          modelProvider: config.modelProvider,
          buildIdentity: config.buildIdentity,
          pauseGraceMs: 60_000,
          checkpointStore,
          documentStore,
          logger,
        });
        const runFiles = createRunFilesView({
          artifactsRoot: join(live.workspaceRoot, ARTIFACTS_DIR_NAME),
          traceRoot: join(live.workspaceRoot, TRACES_DIR_NAME),
          removeTree: createPoolUidTreeRemover({ pool, parentAccess: attemptRunDirAccess }),
        });
        server = startServer(config, {
          runReportFn: spawnRun,
          uidPool: pool,
          checkpointStore,
          documentStore,
          runFiles,
          admission,
          logger,
        });
        const listening = server;
        await new Promise<void>((resolve) => listening.once("listening", () => resolve()));
        const address = listening.address();
        if (address === null || typeof address === "string") {
          throw new Error("server did not bind to a port");
        }
        const baseUrl = `http://127.0.0.1:${address.port}`;
        const start = (body: Record<string, unknown>): Promise<Response> =>
          fetch(`${baseUrl}/v1/runs`, {
            method: "POST",
            headers: { "content-type": "application/json", connection: "close" },
            body: JSON.stringify({
              admissionClass: "chat",
              maxBudgetUsd: 3,
              deadlineMs: 600_000,
              systemPrompt: CALLER_SYSTEM_PROMPT,
              documents: documentsBody(),
              ...body,
            }),
          });

        const first = await start({ executionId: FIRST_TURN, prompt: FIRST_PROMPT });
        expect(first.status).toBe(202);
        const firstRun = await settled(baseUrl, FIRST_TURN);
        if (RUNS_UNDER_QEMU) {
          expect(firstRun["status"]).toBe("failed");
          return;
        }
        expect(firstRun["status"]).toBe("succeeded");
        expect(firstRun["mcpServerUrl"]).toBeNull();
        const firstSession = sessionIdOf(firstRun);
        expect(typeof firstSession).toBe("string");
        const started = lines.filter((line) => line["event"] === "run_started");
        expect(started.map((line) => [line["executionId"], line["admissionClass"]])).toEqual([
          [FIRST_TURN, "chat"],
        ]);

        const firstTexts = stub.observations.toolResultTexts.join("\n");
        expect(firstTexts).toContain(PARAGRAPH_TEXT);
        expect(firstTexts).toContain(PAGE_TEXT);
        expect(firstTexts).toContain(EGRESS_REFUSED);
        expect(firstTexts).not.toContain(EGRESS_OPEN);
        expect(firstTexts).toContain(PROXY_REFUSED);
        expect(firstTexts).not.toContain(PROXY_OPEN);
        expect(firstTexts).not.toContain("OUT:");
        expect(stub.observations.toolNamesOffered).toEqual(["Bash", "Read"]);
        for (const systemText of stub.observations.systemTexts) {
          const sectionAt = systemText.indexOf(RUNTIME_ENVIRONMENT_SECTION);
          expect(sectionAt).toBeGreaterThanOrEqual(0);
          expect(systemText.indexOf(CALLER_SYSTEM_PROMPT)).toBeGreaterThan(sectionAt);
        }

        // The platform takes the session bundle and one of the two out/ files, then sends the next turn.
        const bundleResponse = await fetch(`${baseUrl}/v1/runs/${FIRST_TURN}/checkpoint`, {
          headers: { connection: "close" },
        });
        expect(bundleResponse.status).toBe(200);
        const bundle = Buffer.from(await bundleResponse.arrayBuffer());
        const listing: unknown = await (
          await fetch(`${baseUrl}/v1/runs/${FIRST_TURN}/files`, { headers: { connection: "close" } })
        ).json();
        const outPaths =
          isRecord(listing) && Array.isArray(listing["files"])
            ? listing["files"].map((file) => (isRecord(file) ? file["path"] : undefined))
            : [];
        expect(outPaths).toContain("out/answer.md");
        expect(outPaths).toContain("out/scratch.md");
        const recarried = Buffer.from(RECARRIED_TEXT);
        const second = await start({
          executionId: SECOND_TURN,
          prompt: SECOND_PROMPT,
          continuation: {
            sessionBundle: { sha256: sha256Hex(bundle), bytesBase64: bundle.toString("base64") },
            outFiles: [
              {
                path: "answer.md",
                contentBase64: recarried.toString("base64"),
                sha256: sha256Hex(recarried),
              },
            ],
          },
        });
        expect(second.status).toBe(202);
        const secondRun = await settled(baseUrl, SECOND_TURN);
        expect(secondRun["status"]).toBe("succeeded");
        expect(sessionIdOf(secondRun)).toBe(firstSession);

        const allTexts = stub.observations.toolResultTexts.join("\n");
        expect(allTexts).toContain("OUT:answer.md");
        expect(allTexts).not.toContain("OUT:scratch.md");
        expect(allTexts).toContain(RECARRIED_TEXT);
        expect(
          lines.filter((line) => line["event"] === "run_started").map((line) => line["admissionClass"]),
        ).toEqual(["chat", "chat"]);

        // Both turns logged ids, counts, lengths and timings: no prompt, document text, tool output or answer.
        const logText = JSON.stringify(lines);
        for (const content of [
          CALLER_SYSTEM_PROMPT,
          FIRST_PROMPT,
          SECOND_PROMPT,
          PARAGRAPH_TEXT,
          PAGE_TEXT,
          RECARRIED_TEXT,
          EGRESS_REFUSED,
          FINAL_TEXT,
        ]) {
          expect(logText).not.toContain(content);
        }
      } finally {
        server?.close();
        server?.closeAllConnections();
        await live.close();
      }
    },
    TEST_TIMEOUT_MS,
  );
});
