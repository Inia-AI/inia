// A report turn edits a workbook and recalculates it in one Bash call. This runs that turn through
// the real spawner against the scripted model stub, at zero model cost, with the runtime's
// LibreOffice pool prepared, and samples the memory of every process of the run's uid: LibreOffice
// apart from the rest (the run child, the CLI and the sandbox), because each has its own budget.
import { describe, expect, it } from "bun:test";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import {
  DEFAULT_LIBREOFFICE_POOL_SIZE,
  LIBREOFFICE_PROCESS_MEMORY_MIB,
  RUN_CHILD_MEMORY_BUDGET_MIB,
  RUN_CHILD_OOM_SCORE_ADJ,
  UID_POOL_BASE,
} from "../config.js";
import { createLocalDocumentStore } from "../document-store.js";
import { prepareLibreOfficeSlots } from "../libreoffice-pool.js";
import { createLogger } from "../logger.js";
import { createRunSpawner } from "../run-spawner.js";
import { createUidPool } from "../uid-pool.js";
import { livePidsForUid } from "../uid-processes.js";
import { startLiveRun } from "./live-run.js";
import { SCRIPTED_FINAL_TEXT } from "./scripted-run-contract.js";

const RUN_TIMEOUT_MS = 180000;
const EXECUTION_ID = "report-turn-memory";
const MODEL = "claude-sonnet-5-5";
const API_KEY = "sk-ant-api03-REPORT-TURN-MEMORY";
const RUNS_UNDER_QEMU = process.env["EMULATED_PLATFORM"] === "true";
const SAMPLE_INTERVAL_MS = 10;
const KIB_PER_MIB = 1024;
const LIBREOFFICE_COMMAND = "lok.py";
// LibreOffice's own libraries alone are above this, so a peak below it means the sampler missed
// the recalculation and the test proves nothing.
const LIBREOFFICE_SEEN_FLOOR_MIB = 150;
const RECALCULATED_MARKER = "REPORT_TURN_RECALCULATED";
// Rows of two inputs and four chained formulas; 10,000 rows make LibreOffice peak above the
// largest report template measured on amd64 (285 MB).
const SYNTHETIC_ROWS = 10_000;
const MAKE_WORKBOOK = [
  "import openpyxl",
  "wb = openpyxl.Workbook(); ws = wb.active; ws.title = 'Model'",
  `for r in range(1, ${SYNTHETIC_ROWS + 1}):`,
  "    ws.cell(r, 1, r * 1.5); ws.cell(r, 2, r % 7 + 1)",
  "    ws.cell(r, 3, f'=A{r}*B{r}'); ws.cell(r, 4, f'=C{r}+D{r - 1}' if r > 1 else '=C1')",
  "    ws.cell(r, 5, f'=IF(C{r}>100,ROUND(C{r}/B{r},2),C{r})'); ws.cell(r, 6, f'=SUM(E$1:E{r})')",
  "wb.save('raw.xlsx')",
].join("\n");
const REPORT_TURN_COMMAND = [
  `python3 -I -c "${MAKE_WORKBOOK}"`,
  "xlsx-recalc raw.xlsx --write-back model.xlsx > /dev/null",
  "xlsx-edit model.xlsx edited.xlsx --set 'Model!A1' 412618 > /dev/null",
  "xlsx-recalc edited.xlsx --baseline model.xlsx --write-back final.xlsx --json report.json > /dev/null",
  `echo ${RECALCULATED_MARKER} "$(cat /proc/self/oom_score_adj)" "$(ls "$LIBREOFFICE_SLOTS" | wc -l)"`,
].join(" && ");

type MemoryPeak = { libreOfficeRssMib: number; restAnonMib: number };

function statusKib(status: string, field: string): number {
  const match = status.match(new RegExp(`^${field}:\\s+(\\d+) kB$`, "m"));
  return match?.[1] === undefined ? 0 : Number(match[1]);
}

function sampleUid(uid: number): MemoryPeak {
  let libreOfficeKib = 0;
  let restKib = 0;
  for (const pid of livePidsForUid(uid)) {
    try {
      const status = readFileSync(`/proc/${pid}/status`, "utf8");
      if (readFileSync(`/proc/${pid}/cmdline`, "utf8").includes(LIBREOFFICE_COMMAND)) {
        libreOfficeKib += statusKib(status, "VmRSS");
      } else {
        restKib += statusKib(status, "RssAnon") + statusKib(status, "RssShmem");
      }
    } catch {
      // The process exited between the listing and the read.
    }
  }
  return { libreOfficeRssMib: libreOfficeKib / KIB_PER_MIB, restAnonMib: restKib / KIB_PER_MIB };
}

describe("a report turn that edits and recalculates a workbook", () => {
  it(
    "keeps LibreOffice and the rest of the run each inside its own budget, through the runtime's pool",
    async () => {
      const live = await startLiveRun({
        name: "report-turn-memory",
        apiKey: API_KEY,
        model: MODEL,
        script: { toolCommand: REPORT_TURN_COMMAND, finalText: SCRIPTED_FINAL_TEXT },
        proxyLogger: createLogger({ level: "error" }),
      });
      const peak: MemoryPeak = { libreOfficeRssMib: 0, restAnonMib: 0 };
      const sampler = setInterval(() => {
        const sample = sampleUid(UID_POOL_BASE);
        peak.libreOfficeRssMib = Math.max(peak.libreOfficeRssMib, sample.libreOfficeRssMib);
        peak.restAnonMib = Math.max(peak.restAnonMib, sample.restAnonMib);
      }, SAMPLE_INTERVAL_MS);
      try {
        prepareLibreOfficeSlots(live.workspaceRoot, DEFAULT_LIBREOFFICE_POOL_SIZE);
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
          { executionId: EXECUTION_ID, prompt: "Run the Bash tool exactly once, then stop." },
          { deadlineMs: RUN_TIMEOUT_MS - 30_000, maxBudgetUsd: 1, maxTurns: 5 },
        );
        if (RUNS_UNDER_QEMU) {
          await expect(run).rejects.toThrow();
          return;
        }
        expect((await run).output).toBe(SCRIPTED_FINAL_TEXT);
        // The run child's out-of-memory bias reaches every command of the run, LibreOffice included,
        // so the kernel takes the run rather than the supervisor.
        // The run sees the runtime's pool: the variable names a directory holding every slot.
        expect(live.stub.observations.toolResultTexts.join("\n")).toContain(
          `${RECALCULATED_MARKER} ${RUN_CHILD_OOM_SCORE_ADJ} ${DEFAULT_LIBREOFFICE_POOL_SIZE}`,
        );
        console.info(`report turn peak MiB: ${JSON.stringify(peak)}`);
        expect(peak.libreOfficeRssMib).toBeGreaterThan(LIBREOFFICE_SEEN_FLOOR_MIB);
        expect(peak.libreOfficeRssMib).toBeLessThan(LIBREOFFICE_PROCESS_MEMORY_MIB);
        expect(peak.restAnonMib).toBeLessThan(RUN_CHILD_MEMORY_BUDGET_MIB);
      } finally {
        clearInterval(sampler);
        await live.close();
      }
    },
    RUN_TIMEOUT_MS,
  );
});
