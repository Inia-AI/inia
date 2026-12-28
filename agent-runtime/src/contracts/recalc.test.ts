// The final recalculation through the real server, the real sandbox and the real LibreOffice, at
// zero model cost: an edit's moved results, a refused digest, LibreOffice killed mid-call, and a
// cancelled call, after which no process of the call is left.
import { afterAll, describe, expect, it } from "bun:test";
import { execFileSync } from "node:child_process";
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { createAdmissionQueue } from "../admission-queue.js";
import { loadServerConfig, UID_POOL_BASE } from "../config.js";
import { sha256Hex } from "../hash.js";
import { prepareLibreOfficeSlots } from "../libreoffice-pool.js";
import type { Logger } from "../logger.js";
import { createNoopMetrics } from "../metrics.js";
import { createNarrower } from "../narrow.js";
import { createWorkbookRecalc } from "../recalc.js";
import type { RunReportResult } from "../run-report.js";
import { type RunApiServer, startServer } from "../server.js";
import { createUidPool } from "../uid-pool.js";

const CALL_TIMEOUT_MS = 120_000;
const RUNS_UNDER_QEMU = process.env["EMULATED_PLATFORM"] === "true";
const POLL_MS = 20;
const PROCESS_WAIT_MS = 30_000;
const POOL_SIZE = 4;
const LOK_SCRIPT = "lok.py";
const FIXTURE = fileURLToPath(new URL("../toolbelt-recalc.fixture.xlsx", import.meta.url));

// Whole recorded exchanges, both workbooks included. IniaAi.Platform reads a copy of this file in its
// own tests, so what it is tested against is what this endpoint answers. After a change that moves
// it, record it again with UPDATE_RECALC_REPLIES=1 and copy it there.
const RECORDED_REPLIES = fileURLToPath(new URL("recalc-replies.fixture.json", import.meta.url));
const SPREAD = fileURLToPath(new URL("../toolbelt-recalc-spread.fixture.xlsx", import.meta.url));
const SPREAD_OUTCOMES = ["Spread!B5", "Spread!B7", "Spread!B9"];
const COVENANT = fileURLToPath(new URL("../toolbelt-recalc-covenant.fixture.xlsx", import.meta.url));
const COVENANT_OUTCOMES = ["Covenant!B3", "Covenant!B6"];
const NO_VALUES = fileURLToPath(new URL("../toolbelt-recalc-novalues.fixture.xlsx", import.meta.url));

type EditStep = { cell: string; value: string; writeBack: boolean };
type RecordedEdit = { name: string; steps: readonly EditStep[] };

const SPREAD_EDITS: readonly RecordedEdit[] = [
  { name: "debt", steps: [{ cell: "Spread!B1", value: "500", writeBack: true }] },
  { name: "debtNotWrittenBack", steps: [{ cell: "Spread!B1", value: "500", writeBack: false }] },
  { name: "interest", steps: [{ cell: "Spread!B11", value: "25", writeBack: true }] },
  {
    name: "debtTwiceWrittenBackOnce",
    steps: [
      { cell: "Spread!B1", value: "500", writeBack: true },
      { cell: "Spread!B1", value: "600", writeBack: false },
    ],
  },
];
const COVENANT_EDITS: readonly RecordedEdit[] = [
  { name: "covenantDebt", steps: [{ cell: "Covenant!B1", value: "900", writeBack: true }] },
  { name: "covenantInterest", steps: [{ cell: "Covenant!B4", value: "25", writeBack: true }] },
  {
    name: "covenantDebtTakenBack",
    steps: [
      { cell: "Covenant!B1", value: "450", writeBack: true },
      { cell: "Covenant!B1", value: "400", writeBack: false },
      { cell: "Covenant!B4", value: "25", writeBack: false },
    ],
  },
];
// The engine's version and the timings differ between hosts; nothing else in a reply may.
const STABLE_ENGINE = "LibreOffice";

const ROOT = mkdtempSync(join(tmpdir(), "recalc-contract-"));
const WORK_ROOT = mkdtempSync(join(ROOT, "work-"));

const ENV: Record<string, string> = {
  CLAUDE_CODE_USE_BEDROCK: "1",
  ANTHROPIC_MODEL: "us.anthropic.claude-sonnet-4-6",
  AGENT_RUNTIME_AMBIENT_CREDENTIALS: "true",
  AUTH_DISABLED: "true",
  AWS_REGION: "us-west-2",
  AGENT_RUNTIME_CHECKPOINT_ROOT: join(ROOT, "checkpoints"),
  AGENT_RUNTIME_DOCUMENT_ROOT: join(ROOT, "documents"),
};
const SLOTS = prepareLibreOfficeSlots(ROOT, 2);
const servers: RunApiServer[] = [];

afterAll(async () => {
  await Promise.all(
    servers.map(
      (server) =>
        new Promise<void>((resolve) => {
          server.close(() => resolve());
          server.closeAllConnections();
        }),
    ),
  );
  rmSync(ROOT, { recursive: true, force: true });
});

function silentLogger(): Logger {
  const noop = (): void => {};
  const logger: Logger = { debug: noop, info: noop, warn: noop, error: noop, with: () => logger };
  return logger;
}

async function launch(): Promise<string> {
  const uidPool = createUidPool({ baseUid: UID_POOL_BASE, size: POOL_SIZE });
  const server = startServer(
    { ...loadServerConfig(ENV), port: 0 },
    {
      runReportFn: (): Promise<RunReportResult> => Promise.reject(new Error("no runs here")),
      uidPool,
      admission: createAdmissionQueue({ poolSize: POOL_SIZE }, { freeSlots: () => uidPool.available() }),
      logger: silentLogger(),
      metrics: createNoopMetrics(),
      recalc: createWorkbookRecalc({ workRoot: WORK_ROOT, slotsDir: SLOTS }),
    },
  );
  servers.push(server);
  await new Promise<void>((resolve) => server.once("listening", () => resolve()));
  const address = server.address();
  if (address === null || typeof address === "string") {
    throw new Error("the server did not bind a port");
  }
  return `http://127.0.0.1:${address.port}`;
}

function edited(): Buffer {
  const out = join(ROOT, "edited.xlsx");
  execFileSync("/usr/local/bin/xlsx-edit", [FIXTURE, out, "--set", "Sheet1!B1", "5"]);
  return readFileSync(out);
}

function editedBySteps(workbook: string, edit: RecordedEdit): Buffer {
  let current = workbook;
  for (const [index, step] of edit.steps.entries()) {
    const out = join(ROOT, `${edit.name}-${index}.xlsx`);
    execFileSync("/usr/local/bin/xlsx-edit", [current, out, "--set", step.cell, step.value]);
    current = out;
    if (step.writeBack) {
      current = join(ROOT, `${edit.name}-${index}-written.xlsx`);
      execFileSync("/usr/local/bin/xlsx-recalc", [out, "--baseline", workbook, "--write-back", current]);
    }
  }
  return readFileSync(current);
}

const narrowReply = createNarrower((message) => new Error(message));

function body(
  original: Buffer,
  edit: Buffer,
  sha256OfEdit = sha256Hex(edit),
  watch: readonly string[] = ["Sheet1!C3"],
): string {
  return JSON.stringify({
    original: { sha256: sha256Hex(original), bytesBase64: original.toString("base64") },
    edited: { sha256: sha256OfEdit, bytesBase64: edit.toString("base64") },
    format: "xlsx",
    watch,
  });
}

function post(baseUrl: string, payload: string, signal?: AbortSignal): Promise<Response> {
  return fetch(`${baseUrl}/v1/recalc`, {
    method: "POST",
    headers: { "content-type": "application/json", connection: "close" },
    body: payload,
    ...(signal === undefined ? {} : { signal }),
  });
}

type CallProcess = { pid: number; parentPid: number; command: string };

// Every process whose command line names this test's work root: the sandbox and LibreOffice inside it.
function callProcesses(): CallProcess[] {
  const found: CallProcess[] = [];
  for (const entry of readdirSync("/proc")) {
    const pid = Number(entry);
    if (!Number.isInteger(pid)) {
      continue;
    }
    try {
      const command = readFileSync(`/proc/${pid}/cmdline`, "utf8").replaceAll("\0", " ");
      const stat = readFileSync(`/proc/${pid}/stat`, "utf8");
      const fields = stat.slice(stat.lastIndexOf(") ") + 2).split(" ");
      if (command.includes(WORK_ROOT) && fields[0] !== "Z") {
        found.push({ pid, parentPid: Number(fields[1]), command });
      }
    } catch {
      // The process ended between the listing and the read.
    }
  }
  return found;
}

async function until<T>(read: () => T | undefined, what: string): Promise<T> {
  const started = Date.now();
  while (Date.now() - started < PROCESS_WAIT_MS) {
    const value = read();
    if (value !== undefined) {
      return value;
    }
    await Bun.sleep(POLL_MS);
  }
  throw new Error(`timed out waiting for ${what}`);
}

// The outer LibreOffice process of the call: the lok.py process whose parent is not one.
function outerLibreOffice(): CallProcess | undefined {
  const processes = callProcesses().filter((process) => process.command.includes(LOK_SCRIPT));
  const pids = new Set(processes.map((process) => process.pid));
  return processes.find((process) => !pids.has(process.parentPid));
}

describe("POST /v1/recalc", () => {
  it(
    "returns the results one edited input moved, each with the value the file stores and its formula",
    async () => {
      const baseUrl = await launch();
      const original = readFileSync(FIXTURE);
      const response = await post(baseUrl, body(original, edited()));
      expect(response.status).toBe(200);
      const reply: unknown = await response.json();
      if (RUNS_UNDER_QEMU) {
        expect(reply).toMatchObject({ outcome: "unavailable", reason: "engine_failed" });
        expect(readdirSync(WORK_ROOT)).toEqual([]);
        return;
      }
      expect(reply).toMatchObject({ outcome: "recalculated", changed: 6, newErrors: [], uncalculated: [] });
      expect(reply).toHaveProperty(
        "changes",
        expect.arrayContaining([
          { cell: "Sheet1!B3", before: 6, after: 15, stored: 6, formula: "B1*B2", format: "General" },
        ]),
      );
      expect(reply).toHaveProperty("watched", [
        { cell: "Sheet1!C3", before: 60, after: 150, stored: 60, formula: "B3*10", format: "General" },
      ]);
      expect(reply).toHaveProperty("volatile", expect.arrayContaining([expect.stringMatching(/^Sheet1!/)]));
      expect(readdirSync(WORK_ROOT)).toEqual([]);
    },
    CALL_TIMEOUT_MS,
  );

  it.skipIf(RUNS_UNDER_QEMU)(
    "answers each recorded edit as recalc-replies.fixture.json records it",
    async () => {
      const baseUrl = await launch();
      const record = async (workbook: string, edits: readonly RecordedEdit[], watch: readonly string[]) => {
        const original = readFileSync(workbook);
        const exchanges: Record<string, unknown> = {};
        for (const edit of edits) {
          const bytes = editedBySteps(workbook, edit);
          const response = await post(baseUrl, body(original, bytes, sha256Hex(bytes), watch));
          expect(response.status).toBe(200);
          const reply = narrowReply.asRecord(await response.json(), "reply");
          exchanges[edit.name] = {
            edited: bytes.toString("base64"),
            reply: { ...reply, engine: STABLE_ENGINE, totalSeconds: 0, poolWaitSeconds: 0 },
          };
        }
        return { original: original.toString("base64"), watch, exchanges };
      };
      const recording = {
        ...(await record(SPREAD, SPREAD_EDITS, SPREAD_OUTCOMES)),
        covenant: await record(COVENANT, COVENANT_EDITS, COVENANT_OUTCOMES),
      };
      if (process.env["UPDATE_RECALC_REPLIES"] === "1") {
        writeFileSync(RECORDED_REPLIES, `${JSON.stringify(recording, null, 2)}\n`);
      }
      const recorded: unknown = JSON.parse(readFileSync(RECORDED_REPLIES, "utf8"));
      expect(recorded).toEqual(recording);
    },
    CALL_TIMEOUT_MS,
  );

  it.skipIf(RUNS_UNDER_QEMU)(
    "names the results an edit that was taken back left, dated or not, and where the original stores none",
    async () => {
      const baseUrl = await launch();
      const unconfirmed = async (workbook: string, steps: readonly EditStep[]) => {
        const bytes = editedBySteps(workbook, { name: "taken-back", steps });
        const response = await post(baseUrl, body(readFileSync(workbook), bytes));
        return narrowReply.asRecord(await response.json(), "reply")["unconfirmed"];
      };
      const left = (cell: string) => ({ cells: cell, count: 1, reason: "not_reproduced" });
      expect(
        await unconfirmed(SPREAD, [
          { cell: "Spread!B1", value: "500", writeBack: true },
          { cell: "Spread!B1", value: "400", writeBack: false },
          { cell: "Spread!B11", value: "25", writeBack: false },
        ]),
      ).toEqual([
        ...["Spread!B13", "Spread!B4", "Spread!B5", "Spread!E1"].map(left),
        { cells: "Spread!B10", count: 1, reason: "random" },
      ]);
      expect(
        await unconfirmed(NO_VALUES, [
          { cell: "Sheet1!B1", value: "5", writeBack: true },
          { cell: "Sheet1!B1", value: "2", writeBack: false },
        ]),
      ).toEqual(["C3", "B3", "C1", "D1", "F2", "H1"].map((cell) => left(`Sheet1!${cell}`)));
    },
    CALL_TIMEOUT_MS,
  );

  it.skipIf(RUNS_UNDER_QEMU)(
    "names an outcome that reads a cell it cannot calculate though its result agrees, and only when the edit reaches it",
    async () => {
      const baseUrl = await launch();
      const original = readFileSync(COVENANT);
      const unconfirmed = async (cell: string) => {
        const bytes = editedBySteps(COVENANT, {
          name: "covenant",
          steps: [{ cell, value: "900", writeBack: true }],
        });
        const response = await post(baseUrl, body(original, bytes, sha256Hex(bytes), COVENANT_OUTCOMES));
        return narrowReply.asRecord(await response.json(), "reply")["unconfirmed"];
      };
      expect(await unconfirmed("Covenant!B1")).toEqual([
        { cells: "Covenant!B3", count: 1, reason: "reads_unconfirmed" },
      ]);
      expect(await unconfirmed("Covenant!B4")).toEqual([]);
    },
    CALL_TIMEOUT_MS,
  );

  it(
    "refuses a workbook whose bytes do not match its sha256",
    async () => {
      const baseUrl = await launch();
      const original = readFileSync(FIXTURE);
      const response = await post(baseUrl, body(original, edited(), sha256Hex(original)));
      expect(response.status).toBe(400);
      expect(await response.json()).toEqual({ error: "edited.sha256 does not match the bytes sent" });
    },
    CALL_TIMEOUT_MS,
  );

  // Under emulation the sandbox cannot make its user namespace, so LibreOffice never starts and
  // there is nothing to kill or cancel; the first test covers the refusal there.
  it.skipIf(RUNS_UNDER_QEMU)(
    "answers recalculation unavailable when LibreOffice is killed mid-call",
    async () => {
      const baseUrl = await launch();
      const pending = post(baseUrl, body(readFileSync(FIXTURE), edited()));
      const target = await until(outerLibreOffice, "LibreOffice to start");
      process.kill(target.pid, "SIGKILL");
      const response = await pending;
      expect(response.status).toBe(200);
      expect(await response.json()).toMatchObject({ outcome: "unavailable", reason: "engine_failed" });
      await until(() => (callProcesses().length === 0 ? true : undefined), "the call's processes to end");
    },
    CALL_TIMEOUT_MS,
  );

  it.skipIf(RUNS_UNDER_QEMU)(
    "stops the sandbox when the caller cancels, and leaves no process behind",
    async () => {
      const baseUrl = await launch();
      const cancel = new AbortController();
      const pending = post(baseUrl, body(readFileSync(FIXTURE), edited()), cancel.signal).catch(
        (error: unknown) => error,
      );
      await until(outerLibreOffice, "LibreOffice to start");
      cancel.abort();
      expect(await pending).toBeInstanceOf(Error);
      await until(() => (callProcesses().length === 0 ? true : undefined), "the call's processes to end");
      await until(() => (readdirSync(WORK_ROOT).length === 0 ? true : undefined), "the call's folder to go");
    },
    CALL_TIMEOUT_MS,
  );
});
