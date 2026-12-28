import { afterAll, describe, expect, it } from "bun:test";
import { existsSync, mkdtempSync, readdirSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { sha256Hex } from "./hash.js";
import { createNarrower } from "./narrow.js";
import { isPidDeadOrZombie } from "./process-end.js";
import {
  createWorkbookRecalc,
  parseRecalcRequest,
  parseToolReport,
  RECALC_LIST_LIMIT,
  type RecalcSandboxInput,
  recalcSandboxArgv,
} from "./recalc.js";
import { ValidationError } from "./run-report.js";

const TEST_ROOT = mkdtempSync(join(tmpdir(), "recalc-tests-"));

afterAll(() => {
  rmSync(TEST_ROOT, { recursive: true, force: true });
});

const parse = createNarrower((message) => new ValidationError(message));

const ORIGINAL = Buffer.from("original workbook bytes");
const EDITED = Buffer.from("edited workbook bytes");

function workbook(bytes: Buffer, sha256 = sha256Hex(bytes)): { sha256: string; bytesBase64: string } {
  return { sha256, bytesBase64: bytes.toString("base64") };
}

const TOOL_REPORT = {
  engine: "LibreOffice 25.2",
  workbook: "edited.xlsx",
  formulaCells: 3,
  poolWaitSeconds: 0,
  memoryLimitMb: 768,
  comparedWith: "the baseline workbook, recalculated by the same engine",
  changed: 1,
  changes: [{ cell: "Sheet1!B3", before: 6, after: 15, stored: 6, formula: "B1*B2", format: "0.0%" }],
  volatileCells: 1,
  volatile: ["Sheet1!G1"],
  volatileChanged: 1,
  volatileChanges: [
    {
      cell: "Sheet1!G2",
      before: 1,
      after: 2,
      stored: 1,
      formula: "IF(G1>0,B1,0)",
      format: "General",
      clock: "date" as const,
    },
  ],
  unconfirmedCells: 3,
  unconfirmed: [{ cells: "Sheet1!H2:H4", count: 3, reason: "data_table" as const }],
  watched: [
    { cell: "Sheet1!B3", before: 6, after: 15, stored: 6, formula: "B1*B2", format: "0.0%" },
    {
      cell: "Sheet1!G2",
      before: 1,
      after: 2,
      stored: 1,
      formula: "IF(G1>0,B1,0)",
      format: "General",
      volatile: true as const,
      clock: "date" as const,
    },
  ],
  errorCells: 1,
  errors: [{ cell: "Sheet1!E4", value: "#DIV/0!", format: "General" }],
  newErrors: [{ cell: "Sheet1!E4", value: "#DIV/0!", format: "General" }],
  uncalculatedCells: 1,
  uncalculated: [{ cell: "Sheet1!F3", value: 0.25, calculated: "#NAME?", format: "0%" }],
  writeBack: { cells: 1 },
  totalSeconds: 0.9,
  peakRssMb: 220,
};

describe("parseRecalcRequest", () => {
  it("decodes both workbooks once each digest matches its bytes", async () => {
    const request = await parseRecalcRequest(
      { original: workbook(ORIGINAL), edited: workbook(EDITED), format: "xlsm" },
      parse,
    );
    expect(request.original.equals(ORIGINAL)).toBe(true);
    expect(request.edited.equals(EDITED)).toBe(true);
    expect(request.format).toBe("xlsm");
    expect(request.watch).toEqual([]);
  });

  it("takes the cells to watch, each a cell with its sheet, and refuses anything else", async () => {
    const request = await parseRecalcRequest(
      { original: workbook(ORIGINAL), edited: workbook(EDITED), watch: ["Scorecard!C7", "Sheet name!AB12"] },
      parse,
    );
    expect(request.watch).toEqual(["Scorecard!C7", "Sheet name!AB12"]);
    for (const cell of ["C7", "Sheet1!C7:D9", "[1]Sheet1!C7", "--limit=5", "Sheet1!$C$7", "Sheet\n1!C7", 7]) {
      await expect(
        parseRecalcRequest({ original: workbook(ORIGINAL), edited: workbook(EDITED), watch: [cell] }, parse),
      ).rejects.toThrow("watch[0] must be a cell with its sheet, such as Sheet1!C7");
    }
    await expect(
      parseRecalcRequest(
        {
          original: workbook(ORIGINAL),
          edited: workbook(EDITED),
          watch: Array.from({ length: 101 }, () => "Sheet1!A1"),
        },
        parse,
      ),
    ).rejects.toThrow("watch names more than 100 cells");
  });

  it("refuses a workbook whose bytes do not match its sha256", async () => {
    await expect(
      parseRecalcRequest(
        { original: workbook(ORIGINAL, sha256Hex(EDITED)), edited: workbook(EDITED) },
        parse,
      ),
    ).rejects.toThrow("original.sha256 does not match the bytes sent");
  });

  it("refuses an unknown field and an unknown format", async () => {
    await expect(
      parseRecalcRequest({ original: workbook(ORIGINAL), edited: workbook(EDITED), extra: 1 }, parse),
    ).rejects.toThrow(ValidationError);
    await expect(
      parseRecalcRequest({ original: workbook(ORIGINAL), edited: workbook(EDITED), format: "ods" }, parse),
    ).rejects.toThrow("format must be one of xlsx, xlsm");
  });
});

describe("recalcSandboxArgv", () => {
  it("clears capabilities, unshares the network and binds only the call's folder and the pool", () => {
    const argv = recalcSandboxArgv({
      workDir: "/workspaces/recalc-x",
      slotsDir: "/workspaces/libreoffice-slots",
      format: "xlsx",
      watch: ["Scorecard!C7"],
      existingRoots: (root) => root === "/workspaces" || root === "/tmp",
    });
    expect(argv).toContain("--ambient-caps=-all");
    expect(argv).toContain("--unshare-net");
    expect(argv).toContain("--die-with-parent");
    const joined = argv.join(" ");
    expect(joined).toContain("--tmpfs /workspaces --tmpfs /tmp --ro-bind /workspaces/libreoffice-slots");
    expect(joined).toContain("--bind /workspaces/recalc-x /workspaces/recalc-x");
    expect(joined).not.toContain("--tmpfs /app");
    expect(argv.slice(-11)).toEqual([
      "/usr/local/bin/xlsx-recalc",
      "/workspaces/recalc-x/edited.xlsx",
      "--baseline",
      "/workspaces/recalc-x/original.xlsx",
      "--write-back",
      "/workspaces/recalc-x/written.xlsx",
      "--json",
      "/workspaces/recalc-x/report.json",
      "--limit",
      String(RECALC_LIST_LIMIT),
      "--watch=Scorecard!C7",
    ]);
  });
});

describe("parseToolReport", () => {
  it("keeps the lists and the counts, and drops what the wire does not carry", () => {
    const report = parseToolReport(TOOL_REPORT, { sha256: "a".repeat(64), sizeBytes: 10 });
    expect(report).toEqual({
      engine: "LibreOffice 25.2",
      formulaCells: 3,
      changed: 1,
      changes: TOOL_REPORT.changes,
      errorCells: 1,
      newErrors: TOOL_REPORT.newErrors,
      uncalculatedCells: 1,
      uncalculated: TOOL_REPORT.uncalculated,
      volatileCells: 1,
      volatile: ["Sheet1!G1"],
      volatileChanged: 1,
      volatileChanges: TOOL_REPORT.volatileChanges,
      unconfirmedCells: 3,
      unconfirmed: TOOL_REPORT.unconfirmed,
      watched: TOOL_REPORT.watched,
      writeBack: { sha256: "a".repeat(64), sizeBytes: 10 },
      totalSeconds: 0.9,
      poolWaitSeconds: 0,
      memoryLimitMb: 768,
    });
  });

  it("refuses a watched entry whose volatile flag is not true", () => {
    const broken = { ...TOOL_REPORT, watched: [{ ...TOOL_REPORT.watched[0], volatile: "yes" }] };
    expect(parseToolReport(broken, { sha256: "a".repeat(64), sizeBytes: 10 })).toBeUndefined();
  });

  it("refuses a change whose clock the wire does not name", () => {
    const broken = {
      ...TOOL_REPORT,
      volatileChanges: [{ ...TOOL_REPORT.volatileChanges[0], clock: "week" }],
    };
    expect(parseToolReport(broken, { sha256: "a".repeat(64), sizeBytes: 10 })).toBeUndefined();
  });

  it("refuses an unconfirmed entry whose reason the wire does not name", () => {
    const broken = { ...TOOL_REPORT, unconfirmed: [{ ...TOOL_REPORT.unconfirmed[0], reason: "other" }] };
    expect(parseToolReport(broken, { sha256: "a".repeat(64), sizeBytes: 10 })).toBeUndefined();
  });

  it("refuses a report with a malformed entry", () => {
    const broken = { ...TOOL_REPORT, changes: [{ cell: "Sheet1!B3", before: [1] }] };
    expect(parseToolReport(broken, { sha256: "a".repeat(64), sizeBytes: 10 })).toBeUndefined();
  });
});

// The sandbox seam runs a plain shell script in its place, so these cases cost no LibreOffice.
function scripted(script: string): (input: RecalcSandboxInput) => string[] {
  return (input) => ["/bin/sh", "-c", script, "sh", input.workDir, input.format];
}

function recalcWith(script: string, deadlineMs = 10_000): ReturnType<typeof createWorkbookRecalc> {
  return createWorkbookRecalc({ workRoot: TEST_ROOT, deadlineMs, argvOf: scripted(script) });
}

const REQUEST = { original: ORIGINAL, edited: EDITED, format: "xlsx" as const, watch: [] };

function never(): AbortSignal {
  return new AbortController().signal;
}

function workDirsLeft(): string[] {
  return readdirSync(TEST_ROOT).filter((name) => name.startsWith("recalc-"));
}

describe("createWorkbookRecalc", () => {
  it("returns the report and the written-back file's digest", async () => {
    const report = JSON.stringify(TOOL_REPORT).replaceAll("'", "");
    const outcome = await recalcWith(
      `cmp -s "$1/original.$2" "$1/edited.$2" && exit 9; printf 'written' > "$1/written.$2"; printf '%s' '${report}' > "$1/report.json"`,
    )(REQUEST, never());
    expect(outcome).toMatchObject({
      outcome: "recalculated",
      changed: 1,
      writeBack: { sha256: sha256Hex(Buffer.from("written")), sizeBytes: 7 },
    });
    expect(workDirsLeft()).toEqual([]);
  });

  it("names the tool's own message when the recalculation fails", async () => {
    const outcome = await recalcWith(
      "echo 'noise from LibreOffice' >&2; echo 'xlsx-recalc: could not open edited.xlsx: the package is damaged' >&2; exit 1",
    )(REQUEST, never());
    expect(outcome).toEqual({
      outcome: "unavailable",
      reason: "engine_failed",
      message: "xlsx-recalc: could not open edited.xlsx: the package is damaged",
    });
  });

  it("is unavailable when the recalculation ends without a report", async () => {
    const outcome = await recalcWith("exit 0")(REQUEST, never());
    expect(outcome).toMatchObject({ outcome: "unavailable", reason: "report_unreadable" });
  });

  it("stops a recalculation at its deadline and leaves no process behind", async () => {
    const pidFile = join(TEST_ROOT, "deadline.pid");
    const outcome = await recalcWith(`echo $$ > ${pidFile}; exec sleep 30`, 300)(REQUEST, never());
    expect(outcome).toMatchObject({ outcome: "unavailable", reason: "timeout" });
    const pid = Number(await Bun.file(pidFile).text());
    expect(isPidDeadOrZombie(pid)).toBe(true);
    expect(workDirsLeft()).toEqual([]);
  });

  it("stops at once when the caller goes away", async () => {
    const pidFile = join(TEST_ROOT, "abandoned.pid");
    const abandoned = new AbortController();
    const pending = recalcWith(`echo $$ > ${pidFile}; exec sleep 30`)(REQUEST, abandoned.signal);
    while (!existsSync(pidFile)) {
      await Bun.sleep(10);
    }
    abandoned.abort();
    expect(await pending).toEqual({ outcome: "abandoned" });
    expect(isPidDeadOrZombie(Number(await Bun.file(pidFile).text()))).toBe(true);
    expect(workDirsLeft()).toEqual([]);
  });
});
