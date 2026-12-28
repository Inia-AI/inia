import { type ChildProcess, spawn } from "node:child_process";
import { closeSync, existsSync } from "node:fs";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { MS_PER_SECOND, RUN_CHILD_OOM_SCORE_ADJ, SANDBOX_DENIED_READ_ROOTS } from "./config.js";
import { openSizedFileOrUndefined, readSizedFile } from "./fs-read.js";
import { sha256Hex } from "./hash.js";
import { LIBREOFFICE_SLOTS_ENV_VAR } from "./libreoffice-pool.js";
import { isRecord, type Narrower, withNullsAsAbsent } from "./narrow.js";
import { awaitProcessEnd } from "./process-end.js";
import { decodeBoundedBase64, parseRequiredSha256 } from "./run-documents.js";
import { SDK_BWRAP_ARGV_PREFIX, SDK_BWRAP_ARGV_SUFFIX } from "./sandbox-probe.js";

// The final recalculation of a report agent's workbook edit (ADR 0171): the original and the edited
// workbook arrive with their digests, xlsx-recalc compares them in a fresh sandbox with no network,
// and the lists travel back in the reply. Nothing a run can write takes part.

export const RECALC_DEADLINE_MS = 60_000;
// The toolbelt's own package limit (lok.py MAX_PACKAGE_MB): a larger file is refused there anyway.
export const RECALC_MAX_WORKBOOK_BYTES = 20 * 1024 * 1024;
// Each list of the reply holds at most this many entries; its count says how many there were.
export const RECALC_LIST_LIMIT = 1_000;
// The cells a caller may name for the reply to report always, moved or not and past the limit.
export const RECALC_MAX_WATCHED = 100;
// A sheet name as Excel allows it (at most 31 characters, none of []:*?/\) and a cell reference.
const WATCHED_CELL = /^[^[\]:*?/\\]{1,31}![A-Z]{1,3}[1-9][0-9]{0,6}$/u;
const FIRST_PRINTABLE_CODE = 0x20;
const BASE64_EXPANSION = 4 / 3;
const RECALC_BODY_ENVELOPE_BYTES = 64 * 1024;
export const RECALC_BODY_LIMIT_BYTES =
  Math.ceil(2 * RECALC_MAX_WORKBOOK_BYTES * BASE64_EXPANSION) + RECALC_BODY_ENVELOPE_BYTES;

export const RECALC_FORMATS = ["xlsx", "xlsm"] as const;
export type RecalcFormat = (typeof RECALC_FORMATS)[number];

export const RECALC_UNAVAILABLE_REASONS = ["timeout", "engine_failed", "report_unreadable"] as const;
export type RecalcUnavailableReason = (typeof RECALC_UNAVAILABLE_REASONS)[number];

export type RecalcRequest = { original: Buffer; edited: Buffer; format: RecalcFormat; watch: string[] };

export type RecalcCellValue = number | string | boolean | null | { error: string };

/** What can make a result differ between two calculations of one workbook: the date alone, or the time. */
export const RECALC_CLOCKS = ["date", "time"] as const;
export type RecalcClock = (typeof RECALC_CLOCKS)[number];

export type RecalcChange = {
  cell: string;
  before: RecalcCellValue;
  after: RecalcCellValue;
  stored: RecalcCellValue;
  formula: string | null;
  format: string;
  clock?: RecalcClock;
};

/** A watched cell; `volatile` when a volatile function feeds it, its before and after from the same recalculation. */
export type RecalcWatched = RecalcChange & { volatile?: true };

export type RecalcError = { cell: string; value: string; format: string };

export type RecalcUncalculated = { cell: string; value: RecalcCellValue; calculated: string; format: string };

/**
 * Why a stored result could not be confirmed though it is no error: a what-if data table the edit
 * moved, whose cells no write-back refreshes; a random number, new on each calculation; a result the
 * edit reaches that LibreOffice did not give for the original either; or a result that reads such a
 * cell, or one LibreOffice cannot calculate, and may agree with the stored one by chance.
 */
export const RECALC_UNCONFIRMED_REASONS = [
  "data_table",
  "random",
  "not_reproduced",
  "reads_unconfirmed",
] as const;
export type RecalcUnconfirmedReason = (typeof RECALC_UNCONFIRMED_REASONS)[number];

/** `cells` is one cell or, for a data table, its range; `count` how many cells that is. */
export type RecalcUnconfirmed = { cells: string; count: number; reason: RecalcUnconfirmedReason };

export type RecalcReport = {
  engine: string;
  formulaCells: number;
  changed: number;
  changes: RecalcChange[];
  errorCells: number;
  newErrors: RecalcError[];
  uncalculatedCells: number;
  uncalculated: RecalcUncalculated[];
  volatileCells: number;
  volatile: string[];
  volatileChanged: number;
  volatileChanges: RecalcChange[];
  unconfirmedCells: number;
  unconfirmed: RecalcUnconfirmed[];
  watched: RecalcWatched[];
  writeBack: { sha256: string; sizeBytes: number };
  totalSeconds: number;
  poolWaitSeconds: number;
  memoryLimitMb: number;
};

export type RecalcOutcome =
  | ({ outcome: "recalculated" } & RecalcReport)
  | { outcome: "unavailable"; reason: RecalcUnavailableReason; message: string }
  | { outcome: "abandoned" };

export type RecalcFn = (request: RecalcRequest, abandoned: AbortSignal) => Promise<RecalcOutcome>;

const REQUEST_FIELDS: readonly string[] = ["original", "edited", "format", "watch"];
const WORKBOOK_FIELDS: readonly string[] = ["sha256", "bytesBase64"];

async function parseWorkbook(value: unknown, label: string, parse: Narrower): Promise<Buffer> {
  const raw = parse.asRecord(value, label);
  parse.rejectUnknownFields(raw, WORKBOOK_FIELDS, label);
  const record = withNullsAsAbsent(raw);
  const declared = parseRequiredSha256(record, parse, label);
  const decoded = await decodeBoundedBase64({
    contentBase64: parse.requirePossiblyEmptyString(record, "bytesBase64", label),
    label: `${label}.bytesBase64`,
    maxBytes: RECALC_MAX_WORKBOOK_BYTES,
    parse,
  });
  if (decoded.sha256 !== declared) {
    parse.fail(`${label}.sha256 does not match the bytes sent`);
  }
  return decoded.bytes;
}

export async function parseRecalcRequest(body: unknown, parse: Narrower): Promise<RecalcRequest> {
  const raw = parse.asRecord(body, "request body");
  parse.rejectUnknownFields(raw, REQUEST_FIELDS);
  const record = withNullsAsAbsent(raw);
  const formatValue = record["format"] ?? RECALC_FORMATS[0];
  const format = RECALC_FORMATS.find((candidate) => candidate === formatValue);
  if (format === undefined) {
    parse.fail(`format must be one of ${RECALC_FORMATS.join(", ")}`);
  }
  return {
    original: await parseWorkbook(record["original"], "original", parse),
    edited: await parseWorkbook(record["edited"], "edited", parse),
    format,
    watch: parseWatch(record["watch"], parse),
  };
}

function parseWatch(value: unknown, parse: Narrower): string[] {
  if (value === undefined) {
    return [];
  }
  if (!Array.isArray(value)) {
    parse.fail("watch must be an array of cells");
  }
  if (value.length > RECALC_MAX_WATCHED) {
    parse.fail(`watch names more than ${RECALC_MAX_WATCHED} cells`);
  }
  return value.map((cell, index) => {
    if (
      typeof cell !== "string" ||
      !WATCHED_CELL.test(cell) ||
      [...cell].some((character) => character.charCodeAt(0) < FIRST_PRINTABLE_CODE)
    ) {
      parse.fail(`watch[${index}] must be a cell with its sheet, such as Sheet1!C7`);
    }
    return cell;
  });
}

const RECALC_BINARY = "/usr/local/bin/xlsx-recalc";
const ORIGINAL_NAME = "original";
const EDITED_NAME = "edited";
const WRITTEN_NAME = "written";
const REPORT_NAME = "report.json";
const WORK_DIR_PREFIX = "recalc-";
const SANDBOX_PATH = "/usr/local/bin:/usr/bin:/bin";
const SANDBOX_HOME = "/tmp";
const SANDBOX_LANG = "C.UTF-8";
const MAX_REPORT_BYTES = 16 * 1024 * 1024;
const MAX_STDERR_CHARS = 64 * 1024;
const MAX_MESSAGE_CHARS = 500;
const TOOL_MESSAGE_PREFIX = "xlsx-recalc:";
// bwrap refuses a process that holds capabilities but is not setuid, and the supervisor holds two.
const CAPABILITY_CLEARING_ARGV: readonly string[] = [
  "setpriv",
  "--inh-caps=-all",
  "--ambient-caps=-all",
  "--",
];
// The bias the run child gives itself, so an out-of-memory kill takes this call and never the supervisor.
const OOM_BIAS_SCRIPT = `echo ${RUN_CHILD_OOM_SCORE_ADJ} > /proc/self/oom_score_adj 2>/dev/null; exec "$@"`;

export type RecalcSandboxInput = {
  workDir: string;
  slotsDir?: string;
  format: RecalcFormat;
  watch: readonly string[];
  existingRoots?: (root: string) => boolean;
};

export function recalcSandboxArgv(input: RecalcSandboxInput): string[] {
  const existing = input.existingRoots ?? existsSync;
  const file = (name: string): string => join(input.workDir, `${name}.${input.format}`);
  return [
    "/bin/sh",
    "-c",
    OOM_BIAS_SCRIPT,
    "sh",
    ...CAPABILITY_CLEARING_ARGV,
    "bwrap",
    ...SDK_BWRAP_ARGV_PREFIX,
    ...SANDBOX_DENIED_READ_ROOTS.filter(existing).flatMap((root) => ["--tmpfs", root]),
    ...(input.slotsDir === undefined ? [] : ["--ro-bind", input.slotsDir, input.slotsDir]),
    "--bind",
    input.workDir,
    input.workDir,
    ...SDK_BWRAP_ARGV_SUFFIX,
    "--chdir",
    input.workDir,
    "--",
    RECALC_BINARY,
    file(EDITED_NAME),
    "--baseline",
    file(ORIGINAL_NAME),
    "--write-back",
    file(WRITTEN_NAME),
    "--json",
    join(input.workDir, REPORT_NAME),
    "--limit",
    String(RECALC_LIST_LIMIT),
    ...input.watch.map((cell) => `--watch=${cell}`),
  ];
}

export type SpawnRecalcSandbox = (argv: string[], env: Record<string, string>) => ChildProcess;

// Its own process group, so one signal reaches the sandbox's outer process; bwrap's
// --die-with-parent and its pid namespace take everything inside with it.
const spawnDetached: SpawnRecalcSandbox = ([command = "", ...args], env) =>
  spawn(command, args, { stdio: ["ignore", "ignore", "pipe"], env, detached: true });

export type WorkbookRecalcDeps = {
  workRoot: string;
  slotsDir?: string;
  deadlineMs?: number;
  spawnSandbox?: SpawnRecalcSandbox;
  argvOf?: (input: RecalcSandboxInput) => string[];
};

function killGroup(child: ChildProcess): void {
  if (child.pid === undefined) {
    return;
  }
  try {
    process.kill(-child.pid, "SIGKILL");
  } catch {
    // Already gone: the group has no member left to signal.
  }
}

function toolMessage(stderr: string): string | undefined {
  const lines = stderr
    .split("\n")
    .map((line) => line.trim())
    .filter((line) => line.startsWith(TOOL_MESSAGE_PREFIX));
  const last = lines.at(-1);
  return last === undefined ? undefined : last.slice(0, MAX_MESSAGE_CHARS);
}

function unavailable(reason: RecalcUnavailableReason, message: string): RecalcOutcome {
  return { outcome: "unavailable", reason, message };
}

export function createWorkbookRecalc(deps: WorkbookRecalcDeps): RecalcFn {
  const deadlineMs = deps.deadlineMs ?? RECALC_DEADLINE_MS;
  const spawnSandbox = deps.spawnSandbox ?? spawnDetached;
  const argvOf = deps.argvOf ?? recalcSandboxArgv;
  return async (request, abandoned) => {
    if (abandoned.aborted) {
      return { outcome: "abandoned" };
    }
    const workDir = await mkdtemp(join(deps.workRoot, WORK_DIR_PREFIX));
    try {
      await writeFile(join(workDir, `${ORIGINAL_NAME}.${request.format}`), request.original);
      await writeFile(join(workDir, `${EDITED_NAME}.${request.format}`), request.edited);
      const env: Record<string, string> = {
        PATH: SANDBOX_PATH,
        HOME: SANDBOX_HOME,
        LANG: SANDBOX_LANG,
        ...(deps.slotsDir === undefined ? {} : { [LIBREOFFICE_SLOTS_ENV_VAR]: deps.slotsDir }),
      };
      const child = spawnSandbox(
        argvOf({
          workDir,
          format: request.format,
          watch: request.watch,
          ...(deps.slotsDir === undefined ? {} : { slotsDir: deps.slotsDir }),
        }),
        env,
      );
      const ending = awaitProcessEnd(child);
      let stderr = "";
      child.stderr?.setEncoding("utf8");
      child.stderr?.on("data", (chunk: string) => {
        if (stderr.length < MAX_STDERR_CHARS) {
          stderr += chunk.slice(0, MAX_STDERR_CHARS - stderr.length);
        }
      });
      let stoppedBy: "deadline" | "abandoned" | undefined;
      const stop = (cause: "deadline" | "abandoned"): void => {
        stoppedBy ??= cause;
        killGroup(child);
      };
      const timer = setTimeout(() => stop("deadline"), deadlineMs);
      const onAbandoned = (): void => stop("abandoned");
      abandoned.addEventListener("abort", onAbandoned, { once: true });
      const end = await ending.finally(() => {
        clearTimeout(timer);
        abandoned.removeEventListener("abort", onAbandoned);
      });
      if (stoppedBy === "abandoned") {
        return { outcome: "abandoned" };
      }
      if (stoppedBy === "deadline") {
        return unavailable(
          "timeout",
          `the recalculation did not finish in ${deadlineMs / MS_PER_SECOND} seconds and was stopped`,
        );
      }
      if (end.kind !== "ended" || end.code !== 0) {
        const how =
          end.kind === "failed"
            ? `could not start: ${end.error.message}`
            : end.kind === "lost"
              ? end.reason
              : end.signal === null
                ? `exited with status ${String(end.code)}`
                : `was killed by ${end.signal}`;
        return unavailable("engine_failed", toolMessage(stderr) ?? `the recalculation ${how}`);
      }
      const report = readRecalcReport(workDir, request.format);
      if (report === undefined) {
        return unavailable(
          "report_unreadable",
          "the recalculation finished but wrote no report that could be read",
        );
      }
      return { outcome: "recalculated", ...report };
    } finally {
      await rm(workDir, { recursive: true, force: true });
    }
  };
}

function readOwnFile(path: string, maxBytes: number): Buffer | undefined {
  const file = openSizedFileOrUndefined(path);
  if (file === undefined) {
    return undefined;
  }
  try {
    return file.sizeBytes > maxBytes ? undefined : readSizedFile(file);
  } finally {
    closeSync(file.fd);
  }
}

function readRecalcReport(workDir: string, format: RecalcFormat): RecalcReport | undefined {
  const reportBytes = readOwnFile(join(workDir, REPORT_NAME), MAX_REPORT_BYTES);
  const written = readOwnFile(join(workDir, `${WRITTEN_NAME}.${format}`), RECALC_MAX_WORKBOOK_BYTES);
  if (reportBytes === undefined || written === undefined) {
    return undefined;
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(reportBytes.toString("utf8"));
  } catch {
    return undefined;
  }
  return parseToolReport(parsed, { sha256: sha256Hex(written), sizeBytes: written.length });
}

function cellValue(value: unknown): RecalcCellValue | undefined {
  if (
    value === null ||
    typeof value === "number" ||
    typeof value === "string" ||
    typeof value === "boolean"
  ) {
    return value;
  }
  if (isRecord(value) && typeof value["error"] === "string") {
    return { error: value["error"] };
  }
  return undefined;
}

function stringOf(value: unknown): string | undefined {
  return typeof value === "string" ? value : undefined;
}

function countOf(value: unknown): number | undefined {
  return typeof value === "number" && Number.isFinite(value) && value >= 0 ? value : undefined;
}

function entries<T>(
  value: unknown,
  read: (entry: Record<string, unknown>) => T | undefined,
): T[] | undefined {
  if (!Array.isArray(value)) {
    return undefined;
  }
  const out: T[] = [];
  for (const entry of value) {
    const parsedEntry = isRecord(entry) ? read(entry) : undefined;
    if (parsedEntry === undefined) {
      return undefined;
    }
    out.push(parsedEntry);
  }
  return out;
}

function stringList(value: unknown): string[] | undefined {
  if (!Array.isArray(value)) {
    return undefined;
  }
  const out: string[] = [];
  for (const entry of value) {
    if (typeof entry !== "string") {
      return undefined;
    }
    out.push(entry);
  }
  return out;
}

function watchedOf(entry: Record<string, unknown>): RecalcWatched | undefined {
  const change = changeOf(entry);
  if (change === undefined || entry["volatile"] === undefined) {
    return change;
  }
  return entry["volatile"] === true ? { ...change, volatile: true } : undefined;
}

function changeOf(entry: Record<string, unknown>): RecalcChange | undefined {
  const cell = stringOf(entry["cell"]);
  const before = cellValue(entry["before"]);
  const after = cellValue(entry["after"]);
  const stored = cellValue(entry["stored"]);
  const format = stringOf(entry["format"]);
  const formula = entry["formula"] === null ? null : stringOf(entry["formula"]);
  const clock = RECALC_CLOCKS.find((known) => known === entry["clock"]);
  if (
    cell === undefined ||
    before === undefined ||
    after === undefined ||
    stored === undefined ||
    format === undefined ||
    formula === undefined ||
    (clock === undefined && entry["clock"] !== undefined)
  ) {
    return undefined;
  }
  return { cell, before, after, stored, formula, format, ...(clock === undefined ? {} : { clock }) };
}

function errorOf(entry: Record<string, unknown>): RecalcError | undefined {
  const cell = stringOf(entry["cell"]);
  const value = stringOf(entry["value"]);
  const format = stringOf(entry["format"]);
  return cell === undefined || value === undefined || format === undefined
    ? undefined
    : { cell, value, format };
}

function uncalculatedOf(entry: Record<string, unknown>): RecalcUncalculated | undefined {
  const cell = stringOf(entry["cell"]);
  const value = cellValue(entry["value"]);
  const calculated = stringOf(entry["calculated"]);
  const format = stringOf(entry["format"]);
  return cell === undefined || value === undefined || calculated === undefined || format === undefined
    ? undefined
    : { cell, value, calculated, format };
}

function unconfirmedOf(entry: Record<string, unknown>): RecalcUnconfirmed | undefined {
  const cells = stringOf(entry["cells"]);
  const count = countOf(entry["count"]);
  const reason = RECALC_UNCONFIRMED_REASONS.find((candidate) => candidate === entry["reason"]);
  return cells === undefined || count === undefined || reason === undefined
    ? undefined
    : { cells, count, reason };
}

// Only the fields the wire carries are taken, each checked: the tool's report is the sandbox's output.
export function parseToolReport(
  value: unknown,
  writeBack: { sha256: string; sizeBytes: number },
): RecalcReport | undefined {
  if (!isRecord(value)) {
    return undefined;
  }
  const engine = stringOf(value["engine"]);
  const formulaCells = countOf(value["formulaCells"]);
  const changed = countOf(value["changed"]);
  const errorCells = countOf(value["errorCells"]);
  const uncalculatedCells = countOf(value["uncalculatedCells"]);
  const volatileCells = countOf(value["volatileCells"]);
  const volatileChanged = countOf(value["volatileChanged"]);
  const unconfirmedCells = countOf(value["unconfirmedCells"]);
  const totalSeconds = countOf(value["totalSeconds"]);
  const poolWaitSeconds = countOf(value["poolWaitSeconds"]);
  const memoryLimitMb = countOf(value["memoryLimitMb"]);
  const changes = entries(value["changes"], changeOf);
  const newErrors = entries(value["newErrors"], errorOf);
  const uncalculated = entries(value["uncalculated"], uncalculatedOf);
  const volatile = stringList(value["volatile"]);
  const volatileChanges = entries(value["volatileChanges"], changeOf);
  const unconfirmed = entries(value["unconfirmed"], unconfirmedOf);
  const watched = entries(value["watched"], watchedOf);
  if (
    engine === undefined ||
    formulaCells === undefined ||
    changed === undefined ||
    errorCells === undefined ||
    uncalculatedCells === undefined ||
    volatileCells === undefined ||
    volatileChanged === undefined ||
    unconfirmedCells === undefined ||
    totalSeconds === undefined ||
    poolWaitSeconds === undefined ||
    memoryLimitMb === undefined ||
    changes === undefined ||
    newErrors === undefined ||
    uncalculated === undefined ||
    volatile === undefined ||
    volatileChanges === undefined ||
    unconfirmed === undefined ||
    watched === undefined
  ) {
    return undefined;
  }
  return {
    engine,
    formulaCells,
    changed,
    changes,
    errorCells,
    newErrors,
    uncalculatedCells,
    uncalculated,
    volatileCells,
    volatile,
    volatileChanged,
    volatileChanges,
    unconfirmedCells,
    unconfirmed,
    watched,
    writeBack,
    totalSeconds,
    poolWaitSeconds,
    memoryLimitMb,
  };
}
