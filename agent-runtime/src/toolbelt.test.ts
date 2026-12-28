import { describe, expect, it } from "bun:test";
import { execFile, execFileSync, spawnSync } from "node:child_process";
import { X509Certificate } from "node:crypto";
import { chmodSync, existsSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { getCACertificates } from "node:tls";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { EXPECTED_CLAUDE_CODE_VERSION } from "./claude-code-pin.js";
import {
  LIBREOFFICE_PROCESS_MEMORY_MIB,
  RUN_CHILD_OOM_SCORE_ADJ,
  RUN_CHILD_TASK_LIMIT,
  UID_POOL_BASE,
} from "./config.js";
import { sha256Hex } from "./hash.js";
import {
  LIBREOFFICE_RETRY_SLOTS,
  LIBREOFFICE_SLOT_PREFIX,
  LIBREOFFICE_SLOTS_ENV_VAR,
} from "./libreoffice-pool.js";
import { createNarrower } from "./narrow.js";
import { biasOomScoreAdj } from "./oom.js";
import { RECALC_MAX_WORKBOOK_BYTES } from "./recalc.js";
import { buildQueryOptions, RUN_GIT_IDENTITY_ENV } from "./run-report.js";
import { SANDBOX_PROBE_BWRAP_ARGV, SDK_BWRAP_ARGV_PREFIX, SDK_BWRAP_ARGV_SUFFIX } from "./sandbox-probe.js";
import { privilegeDropArgs, runAsUid } from "./setpriv.js";
import { waitForUidIdle } from "./uid-processes.js";

const PYTHON_IMPORTS = [
  "docx",
  "markitdown",
  "openpyxl",
  "pandas",
  "pdf2image",
  "pdfminer.high_level",
  "pdfplumber",
  "pypdf",
  "reportlab",
  "xlrd",
];

const REQUIRED_BINARIES: [string, string][] = [
  ["soffice", "--version"],
  ["pandoc", "--version"],
  ["pdftotext", "-v"],
  ["qpdf", "--version"],
  ["git", "--version"],
  ["jq", "--version"],
  ["python3", "--version"],
  ["curl", "--version"],
  ["fc-list", "--version"],
];

const REQUIRED_FONT_FAMILIES = [
  "Carlito",
  "Caladea",
  "DejaVu Sans",
  "Liberation Sans",
  "Liberation Serif",
  "Liberation Mono",
  "Noto Sans CJK",
];

const METRIC_TWINS: [string, string][] = [
  ["Arial", "Liberation Sans"],
  ["Times New Roman", "Liberation Serif"],
  ["Courier New", "Liberation Mono"],
  ["Calibri", "Carlito"],
  ["Cambria", "Caladea"],
];

const GENERIC_FAMILIES: [string, string][] = [
  ["sans-serif", "DejaVu Sans"],
  ["serif", "DejaVu Serif"],
  ["monospace", "DejaVu Sans Mono"],
];

const MICROSOFT_CORE_FAMILIES = [
  "Andale Mono",
  "Arial",
  "Arial Black",
  "Comic Sans MS",
  "Courier New",
  "Georgia",
  "Impact",
  "Times New Roman",
  "Trebuchet MS",
  "Verdana",
  "Webdings",
];

const CACHED_FONT_DIRECTORIES = [
  "/usr/share/fonts/opentype/noto",
  "/usr/share/fonts/truetype/crosextra",
  "/usr/share/fonts/truetype/liberation",
];

const FONT_CACHE_VALID_MARKER = "skipping, existing cache is valid";
const FONT_CACHE_STALE_MARKER = "failed to write cache";
const FONT_CACHE_UNWRITABLE_ERROR = "No writable cache directories";

const ROUNDTRIP_MARKER = "TOOLBELT_ROUNDTRIP_MARKER_7391";

// markitdown backslash-escapes markdown specials (including underscores), so this marker avoids them.
const MARKITDOWN_MARKER = "TOOLBELTMARKITDOWNMARKER7391";

const MARKITDOWN_HEADING_MARKER = "TOOLBELTMARKITDOWNHEADING7391";

const PAGE_RENDER_DPI = 50;

const DARK_PIXEL_CEILING = 128;

const LEGACY_WORKBOOK_MARKER = "TOOLBELTLEGACYXLSMARKER7391";

// Synthetic: openpyxl wrote one marker cell and soffice saved it as BIFF8 (ADR 0139).
const LEGACY_WORKBOOK_FIXTURE = fileURLToPath(
  new URL("toolbelt-legacy-workbook.fixture.xls", import.meta.url),
);

const GETENT_KEY_NOT_FOUND = 2;

const SOFFICE_LAUNCHER_PATH = "/usr/lib/libreoffice/program/soffice";

const LOK_SCRIPT_PATH = "/usr/local/lib/lok/lok.py";

const SOFFICE_PROFILE_FLAG = "-env:UserInstallation=";

const SOFFICE_REAL_CONVERT_LINE = "using filter";

const LIBREOFFICEKIT_CONVERT_LINE = "using LibreOfficeKit";

const SANDBOX_RUNTIME_VARIABLE = "SANDBOX_RUNTIME";

const ROUNDTRIP_TIMEOUT_MS = 120000;

const SANDBOX_BINARIES: [string, string][] = [
  ["bwrap", "--version"],
  ["socat", "-V"],
];

const SANDBOX_BINARY = "bwrap";

const EMULATED_ARM64_TIMEOUT_MS = 60000;

const CAPABILITY_CLEARING_ARGS = ["--inh-caps=-all", "--ambient-caps=-all", "--"];

const RUNS_UNDER_QEMU = process.env["EMULATED_PLATFORM"] === "true";

const QEMU_NAMESPACE_ERROR = "kernel does not support user namespaces";

const COMPROMISED_ROOT_SUBJECT = "CN=emSign ECC Root CA - G3";

const SYSTEM_TRUST_BUNDLE = "/etc/ssl/certs/ca-certificates.crt";

const CERTIFI_BUNDLE_SCRIPT = "import certifi; print(certifi.where())";

const PEM_CERTIFICATE = /-----BEGIN CERTIFICATE-----[^-]+-----END CERTIFICATE-----/g;

const MIN_TRUSTED_ROOTS = 100;

// Mozilla dropped these eMudhra roots after the October 2026 key leak. Bun's store follows Mozilla;
// the system store and certifi still ship the last two.
const ROOTS_MOZILLA_DROPPED = [
  COMPROMISED_ROOT_SUBJECT,
  "CN=emSign Root CA - C1",
  "CN=emSign ECC Root CA - C3",
];

const TRUST_STORES: [string, () => string[]][] = [
  ["the system trust store", () => pemCertificatesIn(SYSTEM_TRUST_BUNDLE)],
  ["certifi's bundle", certifiCertificates],
  ["Bun's default store", () => getCACertificates("default")],
];

function certifiCertificates(): string[] {
  return pemCertificatesIn(
    execFileSync("python3", ["-c", CERTIFI_BUNDLE_SCRIPT], { encoding: "utf8" }).trim(),
  );
}

function installedFontFamilies(): string[] {
  return execFileSync("fc-list", [":", "family"], { encoding: "utf8" })
    .split(/[\n,]/)
    .map((family) => family.trim());
}

function pemCertificatesIn(bundlePath: string): string[] {
  return readFileSync(bundlePath, "utf8").match(PEM_CERTIFICATE) ?? [];
}

function namesCompromisedRoot(subject: string): boolean {
  return subject.split("\n").includes(COMPROMISED_ROOT_SUBJECT);
}

function subjectsOf(certificates: string[]): string[] {
  return certificates.map((pem) => new X509Certificate(pem).subject);
}

function commonNameOf(subject: string): string | undefined {
  return subject.split("\n").find((part) => part.startsWith("CN="));
}

function withWorkDir(prefix: string, run: (workDir: string) => void): void {
  const workDir = mkdtempSync(join(tmpdir(), prefix));
  try {
    run(workDir);
  } finally {
    rmSync(workDir, { recursive: true, force: true });
  }
}

describe("toolbelt", () => {
  it(
    "imports every required python package",
    () => {
      const script = `import ${PYTHON_IMPORTS.join(", ")}; print("ok")`;
      const output = execFileSync("python3", ["-c", script], { encoding: "utf8" });
      expect(output.trim()).toBe("ok");
    },
    EMULATED_ARM64_TIMEOUT_MS,
  );

  for (const [binary, versionFlag] of REQUIRED_BINARIES) {
    it(`has ${binary} available`, () => {
      expect(() => execFileSync(binary, [versionFlag], { stdio: "pipe" })).not.toThrow();
    });
  }

  it("resolves the docx npm package from any working directory", () => {
    const script = "const d = require('docx'); console.log(typeof d.Document);";
    const output = execFileSync("bun", ["-e", script], { encoding: "utf8", cwd: "/tmp" });
    expect(output.trim()).toBe("function");
  });

  it("has every required font family installed", () => {
    const installed = installedFontFamilies();
    for (const family of REQUIRED_FONT_FAMILIES) {
      expect(installed.some((name) => name.startsWith(family))).toBe(true);
    }
  });

  for (const [requested, resolvesTo] of [...METRIC_TWINS, ...GENERIC_FAMILIES]) {
    it(`resolves ${requested} to ${resolvesTo}`, () => {
      const resolved = execFileSync("fc-match", ["-f", "%{family[0]}", requested], { encoding: "utf8" });
      expect(resolved).toBe(resolvesTo);
    });
  }

  it("installs no Microsoft core font", () => {
    const installed = installedFontFamilies();
    expect(MICROSOFT_CORE_FAMILIES.filter((family) => installed.includes(family))).toEqual([]);
  });

  // A stale system cache makes every fontconfig user (each soffice start in every sandbox)
  // rescan the whole font tree and try to write caches it has nowhere to keep.
  it("ships a system fontconfig cache that is valid for every font directory as the run uid", () => {
    const report = spawnSync("fc-cache", ["--verbose"], { encoding: "utf8" });
    const lines = report.stdout.split("\n");
    expect(lines.filter((line) => line.includes(FONT_CACHE_STALE_MARKER))).toEqual([]);
    for (const directory of CACHED_FONT_DIRECTORIES) {
      expect(lines.some((line) => line.startsWith(`${directory}: ${FONT_CACHE_VALID_MARKER}`))).toBe(true);
    }
    expect(report.stderr).not.toContain(FONT_CACHE_UNWRITABLE_ERROR);
  });

  it(
    "renders a docx to pdf and extracts its text back (python-docx -> soffice -> pdftotext)",
    () => {
      withWorkDir("toolbelt-roundtrip-", (workDir) => {
        const docxPath = join(workDir, "roundtrip.docx");
        const pdfPath = join(workDir, "roundtrip.pdf");
        const createDocx = [
          "import docx",
          "d = docx.Document()",
          `d.add_paragraph("${ROUNDTRIP_MARKER}")`,
          `d.save("${docxPath}")`,
        ].join("; ");
        execFileSync("python3", ["-c", createDocx], { stdio: "pipe" });
        execFileSync(
          "soffice",
          [
            "--headless",
            `-env:UserInstallation=file://${workDir}/lo-profile`,
            "--convert-to",
            "pdf",
            "--outdir",
            workDir,
            docxPath,
          ],
          { stdio: "pipe" },
        );
        const extracted = execFileSync("pdftotext", [pdfPath, "-"], { encoding: "utf8" });
        expect(extracted).toContain(ROUNDTRIP_MARKER);
      });
    },
    ROUNDTRIP_TIMEOUT_MS,
  );

  // A legacy .xls must be readable with no LibreOffice at all: inside a run the SDK's own
  // seccomp filter denies the unix socket soffice needs, whatever profile it is given (ADR 0139).
  it(
    "opens a legacy xls with xlrd and with markitdown, and reads its cell back",
    () => {
      const readXls = `import xlrd; print(xlrd.open_workbook("${LEGACY_WORKBOOK_FIXTURE}").sheet_by_index(0).cell_value(0, 0))`;
      expect(execFileSync("python3", ["-c", readXls], { encoding: "utf8" })).toContain(
        LEGACY_WORKBOOK_MARKER,
      );
      expect(execFileSync("markitdown", [LEGACY_WORKBOOK_FIXTURE], { encoding: "utf8" })).toContain(
        LEGACY_WORKBOOK_MARKER,
      );
    },
    ROUNDTRIP_TIMEOUT_MS,
  );

  it("routes the soffice launcher through the profile wrapper", () => {
    expect(readFileSync(SOFFICE_LAUNCHER_PATH, "utf8").includes(SOFFICE_PROFILE_FLAG)).toBe(true);
    expect(existsSync(`${SOFFICE_LAUNCHER_PATH}.real`)).toBe(true);
  });

  // Outside a run the wrapper never reaches LibreOfficeKit: the packaged launcher converts.
  it(
    "soffice outside a run is unchanged",
    () => {
      withWorkDir("toolbelt-soffice-outside-", (workDir) => {
        const docxPath = join(workDir, "outside.docx");
        const createDocx = `import docx; d = docx.Document(); d.add_paragraph("${ROUNDTRIP_MARKER}"); d.save("${docxPath}")`;
        execFileSync("python3", ["-c", createDocx], { stdio: "pipe" });
        const outsideEnv = Object.fromEntries(
          Object.entries(process.env).filter(([name]) => name !== SANDBOX_RUNTIME_VARIABLE),
        );
        const output = execFileSync(
          "soffice",
          [
            "--headless",
            `${SOFFICE_PROFILE_FLAG}file://${workDir}/lo-profile`,
            "--convert-to",
            "pdf",
            "--outdir",
            workDir,
            docxPath,
          ],
          { encoding: "utf8", env: outsideEnv, timeout: ROUNDTRIP_TIMEOUT_MS },
        );
        expect(output).toContain(SOFFICE_REAL_CONVERT_LINE);
        expect(output).not.toContain(LIBREOFFICEKIT_CONVERT_LINE);
        expect(
          execFileSync("pdftotext", [join(workDir, "outside.pdf"), "-"], { encoding: "utf8" }),
        ).toContain(ROUNDTRIP_MARKER);
      });
    },
    ROUNDTRIP_TIMEOUT_MS,
  );

  it(
    "converts a pdf built by the toolbelt through markitdown, and renders its page through Pillow",
    () => {
      withWorkDir("toolbelt-markitdown-pdf-", (workDir) => {
        const pdfPath = join(workDir, "roundtrip.pdf");
        const createPdf = [
          "from reportlab.pdfgen import canvas",
          `c = canvas.Canvas("${pdfPath}")`,
          `c.drawString(72, 720, "${MARKITDOWN_MARKER}")`,
          "c.save()",
        ].join("; ");
        execFileSync("python3", ["-c", createPdf], { stdio: "pipe" });
        const converted = execFileSync("markitdown", [pdfPath], { encoding: "utf8" });
        expect(converted).toContain(MARKITDOWN_MARKER);
        const renderPage = [
          "from pdf2image import convert_from_path",
          `page = convert_from_path("${pdfPath}", dpi=${PAGE_RENDER_DPI})[0]`,
          'print(page.mode, page.convert("L").getextrema()[0])',
        ].join("; ");
        const [mode, darkestGrey] = execFileSync("python3", ["-c", renderPage], { encoding: "utf8" })
          .trim()
          .split(" ");
        expect(mode).toBe("RGB");
        expect(Number(darkestGrey)).toBeLessThan(DARK_PIXEL_CEILING);
      });
    },
    ROUNDTRIP_TIMEOUT_MS,
  );

  it(
    "converts an xlsx built by the toolbelt through markitdown and gets its text back",
    () => {
      withWorkDir("toolbelt-markitdown-xlsx-", (workDir) => {
        const xlsxPath = join(workDir, "roundtrip.xlsx");
        const createXlsx = [
          "import openpyxl",
          "wb = openpyxl.Workbook()",
          `wb.active["A1"] = "${MARKITDOWN_MARKER}"`,
          `wb.save("${xlsxPath}")`,
        ].join("; ");
        execFileSync("python3", ["-c", createXlsx], { stdio: "pipe" });
        const converted = execFileSync("markitdown", [xlsxPath], { encoding: "utf8" });
        expect(converted).toContain(MARKITDOWN_MARKER);
      });
    },
    ROUNDTRIP_TIMEOUT_MS,
  );

  it(
    "converts a docx built by the toolbelt through markitdown into markdown with its heading and text",
    () => {
      withWorkDir("toolbelt-markitdown-docx-", (workDir) => {
        const docxPath = join(workDir, "roundtrip.docx");
        const createDocx = [
          "import docx",
          "d = docx.Document()",
          `d.add_heading("${MARKITDOWN_HEADING_MARKER}", level=1)`,
          `d.add_paragraph("${MARKITDOWN_MARKER}")`,
          `d.save("${docxPath}")`,
        ].join("; ");
        execFileSync("python3", ["-c", createDocx], { stdio: "pipe" });
        const converted = execFileSync("markitdown", [docxPath], { encoding: "utf8" });
        expect(converted.split("\n")).toContain(`# ${MARKITDOWN_HEADING_MARKER}`);
        expect(converted).toContain(MARKITDOWN_MARKER);
      });
    },
    ROUNDTRIP_TIMEOUT_MS,
  );
});

describe("trusted roots", () => {
  for (const [store, readStore] of TRUST_STORES) {
    it(
      `trusts no root named ${COMPROMISED_ROOT_SUBJECT}, whose eMudhra intermediates leaked their keys, in ${store}`,
      () => {
        const subjects = subjectsOf(readStore());
        expect(subjects.length).toBeGreaterThan(MIN_TRUSTED_ROOTS);
        expect(subjects.filter(namesCompromisedRoot)).toEqual([]);
      },
      EMULATED_ARM64_TIMEOUT_MS,
    );
  }

  it("trusts none of the eMudhra roots Mozilla dropped in Bun's default store", () => {
    const commonNames = subjectsOf(getCACertificates("default")).map(commonNameOf);
    expect(commonNames.filter((name) => name !== undefined && ROOTS_MOZILLA_DROPPED.includes(name))).toEqual(
      [],
    );
  });
});

// bun/uv-installed trees only — dpkg-managed trees ship correct modes by construction
const EXECUTABLE_TREES = ["/opt", "/app/node_modules", "/usr/local/lib/lok"];

const GROUP_OR_WORLD_WRITABLE = "/go+w";

const PERMISSION_BITS = 0o7777;

const ROOT_ID = 0;

const LOK_FILE_MODES: [string, number][] = [
  ["/usr/local/lib/lok/lok.py", 0o644],
  ["/usr/local/bin/xlsx-recalc", 0o755],
  ["/usr/local/bin/xlsx-edit", 0o755],
];

describe("image permissions", () => {
  for (const tree of EXECUTABLE_TREES) {
    it(`leaves nothing under ${tree} group- or world-writable, so it cannot be rewritten in place`, () => {
      const writable = execFileSync("find", [tree, "!", "-type", "l", "-perm", GROUP_OR_WORLD_WRITABLE], {
        encoding: "utf8",
      });
      expect(writable.trim()).toBe("");
    });
  }

  it("ships lok.py, xlsx-recalc and xlsx-edit root-owned and read-only", () => {
    for (const [path, mode] of LOK_FILE_MODES) {
      const stats = statSync(path);
      expect([path, stats.mode & PERMISSION_BITS, stats.uid, stats.gid]).toEqual([
        path,
        mode,
        ROOT_ID,
        ROOT_ID,
      ]);
    }
  });

  it("ships prlimit, without which no run can be spawned under its task cap", () => {
    expect(() => execFileSync("prlimit", ["--version"], { encoding: "utf8" })).not.toThrow();
  });

  it("runs LibreOffice under the pool, the names and the memory limit the runtime budgets for", () => {
    const lok = readFileSync(LOK_SCRIPT_PATH, "utf8");
    expect(lok).toContain(`\nPROCESS_MEMORY_LIMIT_MB = ${LIBREOFFICE_PROCESS_MEMORY_MIB}\n`);
    expect(lok).toContain(`\nPOOL_ENV = "${LIBREOFFICE_SLOTS_ENV_VAR}"\n`);
    expect(lok).toContain(`\nSLOT_PREFIX = "${LIBREOFFICE_SLOT_PREFIX}"\n`);
    expect(lok).toContain(`\nRETRY_SLOTS = ${LIBREOFFICE_RETRY_SLOTS}\n`);
    expect(lok).toContain(`\nMAX_PACKAGE_MB = ${RECALC_MAX_WORKBOOK_BYTES / BYTES_PER_MIB}\n`);
  });

  it("lets a process bias itself toward the OOM killer, which the run child does at entry", () => {
    expect(biasOomScoreAdj()).toBe(true);
    expect(readFileSync("/proc/self/oom_score_adj", "utf8").trim()).toBe(String(RUN_CHILD_OOM_SCORE_ADJ));
  });

  it("ships no setuid or setgid binaries, so privilege re-gain has nothing to exec", () => {
    // explicit trees, not "/" — a full-root walk as non-root trips unreadable dirs and masks find's exit code
    const suid = execFileSync("find", ["/usr", "/opt", "/app", "-xdev", "-type", "f", "-perm", "/6000"], {
      encoding: "utf8",
    });
    expect(suid.trim()).toBe("");
  });
});

const SANDBOX_CONVERT_MARKER = "ENG97_SANDBOX_CONVERT_MARKER";

const WORLD_WRITABLE_MODE = 0o777;

const PDF_MAGIC = "%PDF-";

const SANDBOX_CAPABILITY_TIMEOUT_MS = 180000;

const BARRIER_POLL_LIMIT = 100;

const execFileAsync = promisify(execFile);

// allowRead and the SDK's own /tmp/claude-<uid> rebind are deliberately not reconstructed here —
// the argv shim covers those (docs/adr/0065-tmp-joins-the-denied-roots-which-is-exactly-what-makes.md)
function sandboxMountArgs(workspacePath: string, alsoWritable: readonly string[]): string[] {
  const options = buildQueryOptions({
    maxBudgetUsd: 1,
    maxTurns: 1,
    abortController: new AbortController(),
    env: {},
    workspacePath,
  });
  const filesystem = options.sandbox?.filesystem;
  const args = [...SDK_BWRAP_ARGV_PREFIX];
  // this test runs without compose's tmpfs mounts, so /workspaces is absent here
  for (const root of (filesystem?.denyRead ?? []).filter((root) => existsSync(root))) {
    args.push("--tmpfs", root);
  }
  for (const writablePath of [...(filesystem?.allowWrite ?? []), ...alsoWritable]) {
    args.push("--bind", writablePath, writablePath);
  }
  args.push(...SDK_BWRAP_ARGV_SUFFIX);
  return args;
}

function runInSandbox(
  workspacePath: string,
  script: string,
  alsoWritable: readonly string[] = [],
  runUid?: number,
  env?: Record<string, string | undefined>,
): Promise<string> {
  return execFileAsync(
    "setpriv",
    [
      ...(runUid === undefined ? CAPABILITY_CLEARING_ARGS : [...privilegeDropArgs(runUid), "--"]),
      SANDBOX_BINARY,
      ...sandboxMountArgs(workspacePath, alsoWritable),
      "--",
      "/bin/sh",
      "-c",
      script,
    ],
    { encoding: "utf8", ...(env === undefined ? {} : { env }) },
  ).then((result) => result.stdout);
}

// Synthetic workbooks written by scripts/fixtures/make-recalc-workbooks.py, which lists what each holds.
const RECALC_WORKBOOK_FIXTURE = fileURLToPath(new URL("toolbelt-recalc.fixture.xlsx", import.meta.url));

const RECALC_MACRO_WORKBOOK_FIXTURE = fileURLToPath(new URL("toolbelt-recalc.fixture.xlsm", import.meta.url));

const RECALC_SPREAD_FIXTURE = fileURLToPath(new URL("toolbelt-recalc-spread.fixture.xlsx", import.meta.url));
const RECALC_READS_FIXTURE = fileURLToPath(new URL("toolbelt-recalc-reads.fixture.xlsx", import.meta.url));

const RECALC_NO_VALUES_FIXTURE = fileURLToPath(
  new URL("toolbelt-recalc-novalues.fixture.xlsx", import.meta.url),
);

const MACRO_DOCUMENT_FIXTURE = fileURLToPath(new URL("toolbelt-macro.fixture.ods", import.meta.url));

// The fixture's Basic macro writes this file when the document-open event runs it.
const MACRO_MARKER_PATH = "/tmp/macro-ran.marker";

const INPUT_CELL_B1 = '<c r="B1"><v>2</v></c>';

const EDITED_CELL_B1 = '<c r="B1"><v>5</v></c>';

// D4 reads NOW() through D3; as a rating aged by the date, it scores B1 while the date is set.
const NOW_FED_CELL_D4 = '<c r="D4"><f>D3+1</f><v>46001.5</v></c>';

const AGED_RATING_D4 = '<c r="D4"><f>IF(D3&gt;0,B1*10,0)</f><v>20</v></c>';

const SHARED_FORMULA_CHILD_C2 = '<c r="C2"><f t="shared" si="0"/><v>30</v></c>';

const CONSTANT_C2 = '<c r="C2"><v>30</v></c>';

const UNTOUCHED_MACRO_WORKBOOK_PARTS = [
  "[Content_Types].xml",
  "xl/_rels/workbook.xml.rels",
  "xl/vbaProject.bin",
  "xl/drawings/drawing1.xml",
  "xl/calcChain.xml",
  "xl/tables/table1.xml",
  "xl/sharedStrings.xml",
  "customXml/item1.xml",
];

const SANDBOX_SCRIPT_VARIABLE = "SANDBOXED_SCRIPT";

// The SDK's own filter refuses socket(AF_UNIX) with EPERM (ADR 0139). The bwrap reconstruction
// here has no seccomp step, so this shim installs that one rule through libseccomp and then runs
// the test's script: what LibreOffice meets below is what it meets inside a real run.
const UNIX_SOCKET_DENIAL_SHIM = [
  "import ctypes, os",
  "class Compare(ctypes.Structure):",
  "    _fields_ = [('arg', ctypes.c_uint), ('op', ctypes.c_int), ('a', ctypes.c_uint64), ('b', ctypes.c_uint64)]",
  "lib = ctypes.CDLL('libseccomp.so.2')",
  "lib.seccomp_init.restype = ctypes.c_void_p",
  "lib.seccomp_rule_add_array.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_int, ctypes.c_uint, ctypes.c_void_p]",
  "lib.seccomp_load.argtypes = [ctypes.c_void_p]",
  "allow_all, eperm, equal, af_unix = 0x7FFF0000, 0x00050001, 4, 1",
  "context = lib.seccomp_init(allow_all)",
  "socket_call = lib.seccomp_syscall_resolve_name(b'socket')",
  "assert lib.seccomp_rule_add_array(context, eperm, socket_call, 1, ctypes.byref(Compare(0, equal, af_unix, 0))) == 0",
  "assert lib.seccomp_load(context) == 0",
  `os.execv('/bin/sh', ['/bin/sh', '-c', os.environ['${SANDBOX_SCRIPT_VARIABLE}']])`,
].join("\n");

// Prints one INSPECT line of JSON per package: its parts in order with their digests, the formula
// cells with no stored result, calcPr, where calcChain is still named, the sheet with every result
// stripped (canonical XML), the x14 extension, and B3 as openpyxl reads the stored values.
const INSPECT_PACKAGE = [
  "import hashlib, json, sys, warnings, zipfile",
  "import openpyxl",
  "from lxml import etree",
  "warnings.simplefilter('ignore')",
  "M = '{http://schemas.openxmlformats.org/spreadsheetml/2006/main}'",
  "def canonical(element):",
  "    return hashlib.sha256(etree.tostring(element, method='c14n')).hexdigest()",
  "for path in sys.argv[1:]:",
  "    with zipfile.ZipFile(path) as zf:",
  "        names = zf.namelist()",
  "        sheet = etree.fromstring(zf.read('xl/worksheets/sheet1.xml'))",
  "        missing = [c.get('r') for c in sheet.iter(M + 'c') if c.find(M + 'f') is not None and c.find(M + 'v') is None]",
  "        extension = sheet.find(M + 'extLst')",
  "        for cell in sheet.iter(M + 'c'):",
  "            if cell.find(M + 'f') is not None:",
  "                for value in cell.findall(M + 'v'):",
  "                    cell.remove(value)",
  "                cell.attrib.pop('t', None)",
  "        calc = etree.fromstring(zf.read('xl/workbook.xml')).find(M + 'calcPr')",
  "        report = {",
  "            'parts': names,",
  "            'sha': {name: hashlib.sha256(zf.read(name)).hexdigest() for name in names},",
  "            'missingValues': missing,",
  "            'calcPr': dict(calc.attrib) if calc is not None else None,",
  "            'calcChainTyped': b'calcChain' in zf.read('[Content_Types].xml'),",
  "            'calcChainRelated': b'calcChain' in zf.read('xl/_rels/workbook.xml.rels'),",
  "            'sheetWithoutResults': canonical(sheet),",
  "            'extension': canonical(extension) if extension is not None else None,",
  "        }",
  "    report['B3'] = openpyxl.load_workbook(path, data_only=True)['Sheet1']['B3'].value",
  "    print('INSPECT ' + json.dumps(report))",
].join("\n");

// Copies a package with one exact, unique byte change in its sheet part and every entry's
// ZipInfo kept, which is the edit an agent makes to a cell.
const EDIT_SHEET = [
  "import sys, zipfile",
  "source, target, old, new = sys.argv[1:5]",
  "with zipfile.ZipFile(source) as src, zipfile.ZipFile(target, 'w') as dst:",
  "    for info in src.infolist():",
  "        data = src.read(info.filename)",
  "        if info.filename == 'xl/worksheets/sheet1.xml':",
  "            assert data.count(old.encode()) == 1, old",
  "            data = data.replace(old.encode(), new.encode())",
  "        dst.writestr(info, data, compress_type=info.compress_type)",
].join("\n");

// Prints one CELLS line of JSON per package: every cell of sheet1 as canonical XML without its
// namespace declarations, keyed by its reference, and the sheet with sheetData removed, so a test
// can name exactly which cells changed.
const SHEET_CELLS = [
  "import json, re, sys, zipfile",
  "from lxml import etree",
  "M = '{http://schemas.openxmlformats.org/spreadsheetml/2006/main}'",
  "def bare(cell):",
  "    return re.sub(r' xmlns(:[A-Za-z0-9]+)?=\"[^\"]*\"', '', etree.tostring(cell, method='c14n').decode())",
  "for path in sys.argv[1:]:",
  "    with zipfile.ZipFile(path) as zf:",
  "        sheet = etree.fromstring(zf.read('xl/worksheets/sheet1.xml'))",
  "    cells = {c.get('r'): bare(c) for c in sheet.iter(M + 'c')}",
  "    rows = [r.get('r') for r in sheet.iter(M + 'row')]",
  "    total = len(list(sheet.iter(M + 'c')))",
  "    sheet.remove(sheet.find(M + 'sheetData'))",
  "    print('CELLS ' + json.dumps({'cells': cells, 'rows': rows, 'total': total,",
  "                                 'rest': etree.tostring(sheet, method='c14n').decode()}))",
].join("\n");

const CONSTANT_F3 = '<c r="F3"><v>7</v></c>';

const EMPTY_FORMATTED_F3 = '<c r="F3" s="0"/>';

// The Python program that writes the workbook argv names: one sheet S, whose row elements program puts in `rows`.
const sheetWriter = (program: readonly string[]): string =>
  [
    "import sys, zipfile",
    "main = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'",
    "rel = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'",
    "pkg = 'http://schemas.openxmlformats.org/package/2006/'",
    "kind = 'application/vnd.openxmlformats-officedocument.spreadsheetml.'",
    ...program,
    "with zipfile.ZipFile(sys.argv[1], 'w', zipfile.ZIP_DEFLATED) as z:",
    '    z.writestr(\'[Content_Types].xml\', f\'<Types xmlns="{pkg}content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Override PartName="/xl/workbook.xml" ContentType="{kind}sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="{kind}worksheet+xml"/></Types>\')',
    '    z.writestr(\'_rels/.rels\', f\'<Relationships xmlns="{pkg}relationships"><Relationship Id="rId1" Type="{rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>\')',
    '    z.writestr(\'xl/workbook.xml\', f\'<workbook xmlns="{main}" xmlns:r="{rel}"><sheets><sheet name="S" sheetId="1" r:id="rId1"/></sheets></workbook>\')',
    '    z.writestr(\'xl/_rels/workbook.xml.rels\', f\'<Relationships xmlns="{pkg}relationships"><Relationship Id="rId1" Type="{rel}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>\')',
    "    z.writestr('xl/worksheets/sheet1.xml', f'<worksheet xmlns=\"{main}\"><sheetData>' + ''.join(rows) + '</sheetData></worksheet>')",
  ].join("\n");

// Writes a workbook of 30,000 rows, each with a rolling sum and a rolling average of the sums, and one
// result, J1, stored as no engine gives it.
const ROLLING_SUMS = sheetWriter([
  "sums = [min(i, 12) for i in range(1, 30001)]",
  "def row(i):",
  "    near = sums[max(0, i - 4):i]",
  "    extra = '<c r=\"H1\"><v>1</v></c><c r=\"J1\"><f>IF(H1&gt;0,1,0)</f><v>7</v></c>' if i == 1 else ''",
  '    return (f\'<row r="{i}"><c r="A{i}"><v>1</v></c><c r="B{i}"><f>SUM(A{max(1, i - 11)}:A{i})*$H$1</f><v>{sums[i - 1]}</v></c>\'',
  "            f'<c r=\"C{i}\"><f>AVERAGE(B{max(1, i - 3)}:B{i})</f><v>{sum(near) / len(near)}</v></c>{extra}</row>')",
  "rows = map(row, range(1, 30001))",
]);

// E2:E3 is a data table over B1. Its formula E1 counts the breaches in A2, which no engine here can
// calculate, so every result agrees with the stored one whether or not there is a breach.
const FED_TABLE = sheetWriter([
  "rows = [",
  '    \'<row r="1"><c r="A1"><v>400</v></c><c r="B1"><v>160</v></c><c r="E1"><f>IF(COUNTIF(A2:A2,"Breach")&gt;0,2,1)*B1</f><v>160</v></c></row>\',',
  '    \'<row r="2"><c r="A2" t="str"><f>_xlfn.NOSUCHFUNCTION(A1)</f><v>OK</v></c><c r="D2"><v>100</v></c><c r="E2"><f t="dataTable" ref="E2:E3" dt2D="0" dtr="0" r1="B1"/><v>100</v></c></row>\',',
  '    \'<row r="3"><c r="A3"><f>E3*2</f><v>400</v></c><c r="D3"><v>200</v></c><c r="E3"><v>200</v></c></row>\',',
  "]",
]);

// A2 stores #N/A where LibreOffice, which lacks its function, gives #NAME?. A3:A6 read it in the ways
// that turn an error into a result, and A7 reads the edited cell alone.
const STORED_ERROR = sheetWriter([
  "readers = [('IF(IFERROR(A2,\"none\")=\"Breach\",2,1)', 1), ('IF(ISERROR(A2),1,2)', 1), ('COUNTIF(A2:A2,\"Breach\")', 0), ('_xlfn.AGGREGATE(3,6,A2:A2)', 0), ('A1*2', 800)]",
  'rows = [\'<row r="1"><c r="A1"><v>400</v></c></row>\', \'<row r="2"><c r="A2" t="e"><f>_xlfn.NOSUCHFUNCTION(A1)</f><v>#N/A</v></c></row>\']',
  'rows += [f\'<row r="{i}"><c r="A{i}"><f>{formula}</f><v>{stored}</v></c></row>\' for i, (formula, stored) in enumerate(readers, 3)]',
]);

// Prints one READ line of JSON: the named cells of the first sheet as openpyxl reads their stored values.
const READ_CELLS = [
  "import json, sys, warnings",
  "import openpyxl",
  "warnings.simplefilter('ignore')",
  "sheet = openpyxl.load_workbook(sys.argv[1], data_only=True).worksheets[0]",
  "print('READ ' + json.dumps({ref: sheet[ref].value for ref in sys.argv[2:]}))",
].join("\n");

const SANDBOX_HELPER_ENV = {
  UNIX_SOCKET_DENIAL_SHIM,
  INSPECT_PACKAGE,
  EDIT_SHEET,
  SHEET_CELLS,
  READ_CELLS,
};

const CELLS = 'python3 -I -c "$SHEET_CELLS"';

const READ = 'python3 -I -c "$READ_CELLS"';

const PARTS_AN_INPUT_EDIT_REWRITES = ["xl/workbook.xml", "xl/worksheets/sheet1.xml"];

// One sheet-part change per refusal case, made with EDIT before xlsx-edit sees the file.
const SHEET_END = "</sheetData>";

const PROTECTED_SHEET = '</sheetData><sheetProtection sheet="1"/>';

const MERGED_B5_C5 = '</sheetData><mergeCells count="1"><mergeCell ref="B5:C5"/></mergeCells>';

const PLAIN_FORMULA_F2 = '<c r="F2"><f>B1+100</f>';

const ARRAY_FORMULA_F2_F3 = '<c r="F2"><f t="array" ref="F2:F3">B1:B2+100</f>';

const DATA_TABLE_F2_F3 = '<c r="F2"><f t="dataTable" ref="F2:F3" dt2D="0" dtr="0" r1="B1"/>';

const SHARED_MASTER_C1 = '<f t="shared" ref="C1:C3" si="0">B1*10</f>';

const SHARED_MASTER_C1_WHOLE_COLUMN = '<f t="shared" ref="C1:C3" si="0">B1*10+SUM(B:B)</f>';

const ROW_1 = '<row r="1">';

const ROW_1_WITH_TWO_SPANS = '<row r="1" spans="2:3 5:8">';

const UNIX_SOCKET_DENIED_ENTRY = 'exec python3 -I -c "$UNIX_SOCKET_DENIAL_SHIM"';

const INSPECT = 'python3 -I -c "$INSPECT_PACKAGE"';

const EDIT = 'python3 -I -c "$EDIT_SHEET"';

// Timing and memory differ between two runs of the same input; nothing else in a report may.
const UNSTABLE_REPORT_FIELDS =
  ".poolWaitSeconds, .bootSeconds, .loadAndRecalcSeconds, .saveSeconds, .totalSeconds, .peakRssMb";

const CSV_WITH_FILTER_OPTIONS =
  "csv:Text - txt - csv (StarCalc):44,34,76,1,,0,false,true,false,false,false,-1";

const CSV_OPTIONS_REFUSAL = "CSV filter options";

const PLAIN_CONVERT_ONLY_REFUSAL = "only a plain";

const PEAK_RSS_CEILING_MB = 400;

const GENERAL_FORMAT = "General";

const PERCENT_FORMAT = "0.0%";

// A pool of two slots in the workspace, as the runtime prepares one for the whole container.
const POOL_DIR = "slots";

const POOL_SLOTS = 2;

const SLOTS_HELD_SECONDS = 2;

const ROW_1_END = '</row><row r="2">';

// One array formula over 26 million cells: LibreOffice runs out of its memory limit building it.
const HUGE_ARRAY_FORMULA_I1 = '<c r="I1"><f t="array" ref="I1:Z1000000">ROW(I1:Z1000000)*2</f></c>';

// 1.8 million array cells: more than one LibreOffice process may use, less than two.
const LARGE_ARRAY_FORMULA_I1 = '<c r="I1"><f t="array" ref="I1:Z100000">ROW(I1:Z100000)*2</f></c>';

const BYTES_PER_MIB = 1024 * 1024;

// Imports lok.py as the module it is, so a probe calls its functions directly.
const LOAD_LOK = [
  "import importlib.util, sys",
  `spec = importlib.util.spec_from_file_location('lok', '${LOK_SCRIPT_PATH}')`,
  "lok = importlib.util.module_from_spec(spec); sys.modules['lok'] = lok; spec.loader.exec_module(lok)",
].join("\n");

// A sheet of 200,000 rows, each a number and a formula. Read as a stream with its formula cells kept,
// it needs about 120 MB; read as one tree, about 450 MB.
const STREAM_READ_ROWS = 200_000;

const STREAM_READ_LIMIT_MB = 200;

const STREAM_READ_PROBE = [
  "import sys, zipfile",
  "M = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'",
  "R = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'",
  "if sys.argv[1] == 'make':",
  "    with zipfile.ZipFile('rows.xlsx', 'w', zipfile.ZIP_DEFLATED) as z:",
  '        z.writestr(\'xl/workbook.xml\', f\'<workbook xmlns="{M}" xmlns:r="{R}"><sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets></workbook>\')',
  '        z.writestr(\'xl/_rels/workbook.xml.rels\', \'<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="\' + R + \'/worksheet" Target="worksheets/sheet1.xml"/></Relationships>\')',
  `        z.writestr('xl/worksheets/sheet1.xml', f'<worksheet xmlns="{M}"><sheetData>' + ''.join(f'<row r="{r}"><c r="A{r}"><v>{r}</v></c><c r="B{r}"><f>A{r}*2</f><v>{r * 2}</v></c></row>' for r in range(1, ${STREAM_READ_ROWS} + 1)) + '</sheetData></worksheet>')`,
  "    sys.exit(0)",
  LOAD_LOK,
  "if sys.argv[1] == 'stream':",
  "    cells = lok.formula_cells(lok.Path('rows.xlsx'))",
  "    values = lok.all_values(lok.Path('rows.xlsx'), cells)",
  "    print('READ', len(values['Sheet1']))",
  "else:",
  "    from lxml import etree",
  "    with zipfile.ZipFile('rows.xlsx') as z:",
  "        root = etree.fromstring(z.read('xl/worksheets/sheet1.xml'))",
  "    print('READ', sum(1 for c in root.iter(lok.Q + 'c') if c.find(lok.Q + 'f') is not None))",
].join("\n");

const TAKE_TWO_SLOTS = [
  LOAD_LOK,
  `held, waited = lok.take_slots(${LIBREOFFICE_RETRY_SLOTS})`,
  "print('TOOK', len(held), waited)",
].join("\n");

const ROW_4_END = '<c r="D4"><f>D3+1</f><v>46001.5</v></c>';

// A function LibreOffice does not know, holding the number Excel stored, in the 0.0% format.
const UNCALCULABLE_F3 = '<c r="F3" s="1"><f>_xlfn.NOSUCHFUNCTION(B1)</f><v>0.25</v></c>';

const DIVIDE_BY_B1_E4 = '<c r="E4" s="1"><f>1/B1</f><v>0.5</v></c>';

// G1 already has an x14 list over $E$2:$E$3 (a, b); G2 to G5 get an inline list, a range, the
// defined name Choices and a list this tool cannot read.
const LIST_VALIDATIONS =
  '<dataValidations count="4">' +
  '<dataValidation type="list" sqref="G2"><formula1>"Yes,No"</formula1></dataValidation>' +
  '<dataValidation type="list" sqref="G3"><formula1>$E$2:$E$3</formula1></dataValidation>' +
  '<dataValidation type="list" sqref="G4"><formula1>Choices</formula1></dataValidation>' +
  '<dataValidation type="list" sqref="G5"><formula1>OFFSET($E$2,0,0,2,1)</formula1></dataValidation>' +
  "</dataValidations>";

// Writes three packages over one limit each: 21 MB on disk, 150 MB unpacked from a few hundred
// kilobytes, and 1,002 parts.
const OVERSIZED_PACKAGES = [
  "import os, zipfile",
  "def package(name, parts, method=zipfile.ZIP_DEFLATED):",
  "    with zipfile.ZipFile(name, 'w', method) as zf:",
  "        zf.writestr('xl/workbook.xml', '<workbook/>')",
  "        for part, data in parts:",
  "            zf.writestr(part, data)",
  "package('large.xlsx', [('xl/media/image1.bin', os.urandom(21 * 1024 * 1024 - 400))], zipfile.ZIP_STORED)",
  "package('bomb.xlsx', [('xl/worksheets/sheet1.xml', bytes(150 * 1024 * 1024))])",
  "package('parts.xlsx', [(f'xl/media/image{i}.bin', b'x') for i in range(1001)])",
].join("\n");

const PARALLEL_RECALCULATIONS = 4;

const TIMEOUT_EXIT = 124;

const UID_IDLE_SETTLE_MS = 1000;

type SandboxScript = (script: string, env?: Record<string, string>) => Promise<string>;

function labelledLines(output: string, label: string): string[] {
  return output
    .split("\n")
    .filter((line) => line.startsWith(`${label} `))
    .map((line) => line.slice(label.length + 1));
}

function labelledLine(output: string, label: string): string {
  const [line] = labelledLines(output, label);
  if (line === undefined) {
    throw new Error(`no ${label} line in the sandbox output:\n${output}`);
  }
  return line;
}

const narrowReport = createNarrower((message) => new Error(message));

function inspected(output: string): Record<string, unknown>[] {
  return labelledLines(output, "INSPECT").map((line) => narrowReport.asRecord(JSON.parse(line), "INSPECT"));
}

type SheetCells = { cells: Record<string, unknown>; rows: unknown; total: unknown; rest: unknown };

function sheetCells(output: string): SheetCells[] {
  return labelledLines(output, "CELLS").map((line) => {
    const report = narrowReport.asRecord(JSON.parse(line), "CELLS");
    return {
      cells: narrowReport.asRecord(report["cells"], "cells"),
      rows: report["rows"],
      total: report["total"],
      rest: report["rest"],
    };
  });
}

function digestOf(inspection: Record<string, unknown> | undefined, part: string): unknown {
  return narrowReport.asRecord(inspection?.["sha"], "sha")[part];
}

// A leased-uid workspace holding copies of the named fixtures, and a runner that executes a
// script there under the reconstructed sandbox with unix sockets refused, as a run sees it.
async function inRecalcSandbox(
  fixtures: Record<string, string>,
  body: (run: SandboxScript) => Promise<void>,
): Promise<void> {
  const staging = mkdtempSync(join(tmpdir(), "sandbox-recalc-"));
  chmodSync(staging, WORLD_WRITABLE_MODE);
  const workspace = join(staging, "workspace");
  const run: SandboxScript = (script, env = {}) =>
    runInSandbox(workspace, UNIX_SOCKET_DENIED_ENTRY, [], UID_POOL_BASE, {
      ...process.env,
      ...SANDBOX_HELPER_ENV,
      ...env,
      [SANDBOX_SCRIPT_VARIABLE]: `cd ${workspace} && ${script}`,
    });
  try {
    await runAsUid(UID_POOL_BASE, ["mkdir", "-m", "700", workspace]);
    for (const [name, fixture] of Object.entries(fixtures)) {
      await runAsUid(UID_POOL_BASE, ["cp", fixture, join(workspace, name)]);
    }
    if (RUNS_UNDER_QEMU) {
      await expect(run("true")).rejects.toThrow(QEMU_NAMESPACE_ERROR);
      return;
    }
    await body(run);
  } finally {
    await runAsUid(UID_POOL_BASE, ["rm", "-rf", workspace]);
    rmSync(staging, { recursive: true, force: true });
  }
}

describe("toolbelt inside the run sandbox", () => {
  it(
    "converts a docx to pdf under the sandbox mount shape a run executes with",
    async () => {
      const workspace = mkdtempSync(join(tmpdir(), "sandbox-convert-"));
      try {
        const script = [
          `cd ${workspace}`,
          `python3 -c "import docx; d=docx.Document(); d.add_paragraph('${SANDBOX_CONVERT_MARKER}'); d.save('in.docx')"`,
          "soffice --headless --convert-to pdf --outdir . in.docx >/dev/null 2>&1",
          "head -c 5 in.pdf",
          "pdftotext in.pdf -",
        ].join(" && ");
        if (RUNS_UNDER_QEMU) {
          await expect(runInSandbox(workspace, script)).rejects.toThrow(QEMU_NAMESPACE_ERROR);
          return;
        }
        const output = await runInSandbox(workspace, script);
        expect(output).toContain(PDF_MAGIC);
        expect(output).toContain(SANDBOX_CONVERT_MARKER);
      } finally {
        rmSync(workspace, { recursive: true, force: true });
      }
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  // A run executes as a leased uid that is a number handed to setpriv, never an image user, so
  // LibreOffice finds no passwd entry and cannot resolve a profile directory by itself.
  it(
    "converts a legacy xls and a docx as a run uid with no passwd entry, under the sandbox mount shape",
    async () => {
      expect(spawnSync("getent", ["passwd", String(UID_POOL_BASE)]).status).toBe(GETENT_KEY_NOT_FOUND);
      const staging = mkdtempSync(join(tmpdir(), "sandbox-leased-"));
      chmodSync(staging, WORLD_WRITABLE_MODE);
      const workspace = join(staging, "workspace");
      try {
        await runAsUid(UID_POOL_BASE, ["mkdir", "-m", "700", workspace]);
        await runAsUid(UID_POOL_BASE, ["cp", LEGACY_WORKBOOK_FIXTURE, join(workspace, "legacy.xls")]);
        const script = [
          `cd ${workspace}`,
          `python3 -c "import docx; d=docx.Document(); d.add_paragraph('${SANDBOX_CONVERT_MARKER}'); d.save('in.docx')"`,
          "soffice --headless --convert-to xlsx --outdir converted legacy.xls",
          "soffice --headless --convert-to pdf --outdir . in.docx",
          `python3 -c "import openpyxl; print(openpyxl.load_workbook('converted/legacy.xlsx').active['A1'].value)"`,
          "pdftotext in.pdf -",
        ].join(" && ");
        if (RUNS_UNDER_QEMU) {
          await expect(runInSandbox(workspace, script, [], UID_POOL_BASE)).rejects.toThrow(
            QEMU_NAMESPACE_ERROR,
          );
          return;
        }
        const output = await runInSandbox(workspace, script, [], UID_POOL_BASE);
        expect(output).toContain(LEGACY_WORKBOOK_MARKER);
        expect(output).toContain(SANDBOX_CONVERT_MARKER);
      } finally {
        await runAsUid(UID_POOL_BASE, ["rm", "-rf", workspace]);
        rmSync(staging, { recursive: true, force: true });
      }
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "commits with git as a run uid with no passwd entry and no readable HOME, using the run's identity",
    async () => {
      const staging = mkdtempSync(join(tmpdir(), "sandbox-git-"));
      chmodSync(staging, WORLD_WRITABLE_MODE);
      const workspace = join(staging, "workspace");
      const withoutIdentity = { PATH: process.env["PATH"] ?? "", HOME: "/nonexistent-home" };
      const runEnv = buildQueryOptions({
        maxBudgetUsd: 1,
        maxTurns: 1,
        abortController: new AbortController(),
        env: withoutIdentity,
        workspacePath: workspace,
      }).env;
      const script = [
        `cd ${workspace}`,
        "rm -rf .git",
        "git init -q",
        "echo draft > note.txt",
        "git add note.txt",
        "git commit -q -m first",
        "git log -1 --format=%an",
      ].join(" && ");
      try {
        await runAsUid(UID_POOL_BASE, ["mkdir", "-m", "700", workspace]);
        if (RUNS_UNDER_QEMU) {
          await expect(runInSandbox(workspace, script, [], UID_POOL_BASE, runEnv)).rejects.toThrow(
            QEMU_NAMESPACE_ERROR,
          );
          return;
        }
        await expect(runInSandbox(workspace, script, [], UID_POOL_BASE, withoutIdentity)).rejects.toThrow(
          "Author identity unknown",
        );
        const output = await runInSandbox(workspace, script, [], UID_POOL_BASE, runEnv);
        expect(output.trim()).toBe(RUN_GIT_IDENTITY_ENV.GIT_AUTHOR_NAME);
      } finally {
        await runAsUid(UID_POOL_BASE, ["rm", "-rf", workspace]);
        rmSync(staging, { recursive: true, force: true });
      }
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "gives every sandbox a private /tmp, so concurrent runs never see each other's",
    async () => {
      const outsideMarker = join("/tmp", `outside-${process.pid}.marker`);
      writeFileSync(outsideMarker, "outside");
      const first = mkdtempSync(join(tmpdir(), "sandbox-tmp-a-"));
      const second = mkdtempSync(join(tmpdir(), "sandbox-tmp-b-"));
      // barrier: without it a pass could mean "never overlapped" rather than "couldn't see each other"
      const barrier = mkdtempSync(join(tmpdir(), "sandbox-barrier-"));
      try {
        const runSandbox = (workspace: string, own: string, other: string): Promise<string> => {
          const script = [
            `touch /tmp/${own}`,
            `touch ${barrier}/${own}.ready`,
            `i=0; while [ ! -f ${barrier}/${other}.ready ] && [ $i -lt ${BARRIER_POLL_LIMIT} ]; do sleep 0.1; i=$((i+1)); done`,
            `echo "TMP $(ls /tmp | tr '\\n' ' ')"`,
            `echo "BARRIER $(ls ${barrier} | tr '\\n' ' ')"`,
          ].join(" && ");
          return runInSandbox(workspace, script, [barrier]);
        };
        if (RUNS_UNDER_QEMU) {
          await expect(runSandbox(first, "run-a", "run-b")).rejects.toThrow(QEMU_NAMESPACE_ERROR);
          return;
        }
        const [outputA, outputB] = await Promise.all([
          runSandbox(first, "run-a", "run-b"),
          runSandbox(second, "run-b", "run-a"),
        ]);
        const sectionOf = (output: string, label: string): string =>
          output.split("\n").find((line) => line.startsWith(`${label} `)) ?? "";
        const tmpA = sectionOf(outputA, "TMP");
        const tmpB = sectionOf(outputB, "TMP");
        expect(sectionOf(outputA, "BARRIER")).toContain("run-b.ready");
        expect(sectionOf(outputB, "BARRIER")).toContain("run-a.ready");
        expect(tmpA).toContain("run-a");
        expect(tmpA).not.toContain("run-b");
        expect(tmpB).toContain("run-b");
        expect(tmpB).not.toContain("run-a");
        expect(tmpA).not.toContain("outside");
        expect(tmpB).not.toContain("outside");
      } finally {
        rmSync(outsideMarker, { force: true });
        rmSync(first, { recursive: true, force: true });
        rmSync(second, { recursive: true, force: true });
        rmSync(barrier, { recursive: true, force: true });
      }
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "recalculates a workbook inside the run sandbox with unix sockets refused",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            "python3 -c 'import socket; socket.socket(socket.AF_UNIX)' 2>&1 | grep -q PermissionError && echo UNIX_SOCKET_REFUSED yes",
            "xlsx-recalc in.xlsx --values --json r.json > summary.json",
            'echo "REPORT $(jq -c . r.json)"',
          ].join(" && "),
        );
        expect(labelledLine(output, "UNIX_SOCKET_REFUSED")).toBe("yes");
        const report: unknown = JSON.parse(labelledLine(output, "REPORT"));
        expect(report).toMatchObject({ errorCells: 0, values: { Sheet1: { B3: 6 } } });
        expect(report).toHaveProperty("engine", expect.stringMatching(/^LibreOffice /));
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "always reports a watched formula cell past --limit, and leaves out a watched cell no formula computes",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsx edited.xlsx '${INPUT_CELL_B1}' '${EDITED_CELL_B1}'`,
            "xlsx-recalc edited.xlsx --baseline in.xlsx --json r.json --limit 1 --watch=Sheet1!C3 --watch=Sheet1!B1 > /dev/null",
            'echo "REPORT $(jq -c . r.json)"',
          ].join(" && "),
        );
        const report: unknown = JSON.parse(labelledLine(output, "REPORT"));
        expect(report).toMatchObject({
          changed: 6,
          watched: [
            {
              cell: "Sheet1!C3",
              before: 60,
              after: 150,
              stored: 60,
              formula: "B3*10",
              format: GENERAL_FORMAT,
            },
          ],
        });
        expect(report).toHaveProperty("changes", [expect.anything()]);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "reports a watched cell that a volatile function feeds, flagged, with its before and after from the same recalculation",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsx base.xlsx '${NOW_FED_CELL_D4}' '${AGED_RATING_D4}'`,
            `${EDIT} base.xlsx edited.xlsx '${INPUT_CELL_B1}' '${EDITED_CELL_B1}'`,
            "xlsx-recalc edited.xlsx --baseline base.xlsx --json r.json --watch=Sheet1!D4 > /dev/null",
            'echo "REPORT $(jq -c . r.json)"',
          ].join(" && "),
        );
        const report: unknown = JSON.parse(labelledLine(output, "REPORT"));
        expect(report).toMatchObject({
          watched: [
            { cell: "Sheet1!D4", before: 20, after: 50, formula: "IF(D3>0,B1*10,0)", volatile: true },
          ],
        });
        expect(report).toHaveProperty("volatile", expect.arrayContaining(["Sheet1!D4"]));
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "lists exactly the results an edit moved against a baseline",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsx edited.xlsx '${INPUT_CELL_B1}' '${EDITED_CELL_B1}'`,
            "xlsx-recalc edited.xlsx --baseline in.xlsx --json r.json > /dev/null",
            'echo "REPORT $(jq -c . r.json)"',
          ].join(" && "),
        );
        const report: unknown = JSON.parse(labelledLine(output, "REPORT"));
        expect(report).toMatchObject({ changed: 6, volatileCells: 2, newErrors: [], uncalculated: [] });
        expect(report).toHaveProperty(
          "changes",
          expect.arrayContaining([
            { cell: "Sheet1!B3", before: 6, after: 15, stored: 6, formula: "B1*B2", format: GENERAL_FORMAT },
            {
              cell: "Sheet1!C1",
              before: 20,
              after: 50,
              stored: 20,
              formula: "B1*10",
              format: GENERAL_FORMAT,
            },
            {
              cell: "Sheet1!C3",
              before: 60,
              after: 150,
              stored: 60,
              formula: "B3*10",
              format: GENERAL_FORMAT,
            },
            {
              cell: "Sheet1!D1",
              before: 4,
              after: 10,
              stored: 4,
              formula: "_xlfn.LET(_xlpm.x,B1,_xlpm.x*2)",
              format: GENERAL_FORMAT,
            },
            {
              cell: "Sheet1!F2",
              before: 102,
              after: 105,
              stored: 102,
              formula: "B1+100",
              format: GENERAL_FORMAT,
            },
            {
              cell: "Sheet1!H1",
              before: 102,
              after: 105,
              stored: 102,
              formula: '_xlfn.XLOOKUP("a",Table1[Key],Table1[Val])',
              format: GENERAL_FORMAT,
              clock: "time",
            },
          ]),
        );
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "write-back refreshes only stored results and keeps every other part byte-identical",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsm edited.xlsm '${INPUT_CELL_B1}' '${EDITED_CELL_B1}'`,
            "xlsx-recalc edited.xlsm --baseline in.xlsm --write-back out.xlsm --json r.json > /dev/null",
            "xlsx-recalc out.xlsm --json again.json > /dev/null",
            'echo "AGAIN $(jq -c . again.json)"',
            `${INSPECT} edited.xlsm out.xlsm`,
          ].join(" && "),
        );
        const [edited, written] = inspected(output);
        expect(written?.["parts"]).toEqual(edited?.["parts"]);
        for (const part of UNTOUCHED_MACRO_WORKBOOK_PARTS) {
          expect(digestOf(written, part)).toEqual(expect.any(String));
          expect(digestOf(written, part)).toBe(digestOf(edited, part));
        }
        expect(written?.["extension"]).toEqual(expect.any(String));
        expect(written?.["extension"]).toBe(edited?.["extension"]);
        expect(written?.["sheetWithoutResults"]).toBe(edited?.["sheetWithoutResults"]);
        expect(written?.["B3"]).toBe(15);
        expect(JSON.parse(labelledLine(output, "AGAIN"))).toMatchObject({ changed: 0 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "write-back fills every missing stored value, not only moved ones",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_NO_VALUES_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsx edited.xlsx '${INPUT_CELL_B1}' '${EDITED_CELL_B1}'`,
            "xlsx-recalc edited.xlsx --baseline in.xlsx --write-back out.xlsx --json r.json > /dev/null",
            `${INSPECT} edited.xlsx out.xlsx`,
          ].join(" && "),
        );
        const [edited, written] = inspected(output);
        expect(edited?.["missingValues"]).toHaveLength(10);
        expect(written?.["missingValues"]).toEqual([]);
        expect(written?.["B3"]).toBe(15);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "write-back drops a stale calculation chain and sets full calculation on load",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsm edited.xlsm '${SHARED_FORMULA_CHILD_C2}' '${CONSTANT_C2}'`,
            "xlsx-recalc edited.xlsm --baseline in.xlsm --write-back out.xlsm --json r.json > /dev/null",
            `${INSPECT} out.xlsm`,
          ].join(" && "),
        );
        const [written] = inspected(output);
        expect(written?.["parts"]).not.toContain("xl/calcChain.xml");
        expect(written?.["calcChainTyped"]).toBe(false);
        expect(written?.["calcChainRelated"]).toBe(false);
        expect(written?.["calcPr"]).toMatchObject({ fullCalcOnLoad: "1" });
        expect(digestOf(written, "xl/vbaProject.bin")).toEqual(expect.any(String));
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit changes one input cell in place and leaves every other part byte-identical",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsm out.xlsm --set Sheet1!B1 5 > edit.json",
            'echo "EDIT $(jq -c . edit.json)"',
            `${EDIT} in.xlsm by-hand.xlsm '${INPUT_CELL_B1}' '${EDITED_CELL_B1}'`,
            `${INSPECT} in.xlsm out.xlsm by-hand.xlsm`,
            `${CELLS} in.xlsm out.xlsm`,
            "xlsx-recalc out.xlsm --baseline in.xlsm --json r.json > /dev/null",
            'echo "REPORT $(jq -c . r.json)"',
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "EDIT"))).toMatchObject({
          edits: [{ cell: "Sheet1!B1", before: { value: 2 }, after: { value: 5 } }],
          partsRewritten: PARTS_AN_INPUT_EDIT_REWRITES,
          partsDropped: [],
        });
        const [original, edited, byHand] = inspected(output);
        expect(edited?.["parts"]).toEqual(original?.["parts"]);
        for (const part of narrowReport.requireArray(original?.["parts"], "parts")) {
          if (typeof part === "string" && !PARTS_AN_INPUT_EDIT_REWRITES.includes(part)) {
            expect([part, digestOf(edited, part)]).toEqual([part, digestOf(original, part)]);
          }
        }
        expect(edited?.["sheetWithoutResults"]).toBe(byHand?.["sheetWithoutResults"]);
        expect(edited?.["extension"]).toBe(original?.["extension"]);
        expect(edited?.["calcPr"]).toMatchObject({ fullCalcOnLoad: "1" });
        const [before, after] = sheetCells(output);
        const changed = Object.keys(after?.cells ?? {}).filter(
          (ref) => after?.cells[ref] !== before?.cells[ref],
        );
        expect(changed).toEqual(["B1"]);
        expect(after?.rest).toBe(before?.rest);
        expect(JSON.parse(labelledLine(output, "REPORT"))).toMatchObject({ changed: 6 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit writes a formula with no stored result, and xlsx-recalc fills it",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsm edited.xlsm --set Sheet1!F3 '=B3*100' > edit.json",
            'echo "EDIT $(jq -c . edit.json)"',
            "xlsx-recalc edited.xlsm --baseline in.xlsm --write-back out.xlsm --json r.json > /dev/null",
            `${INSPECT} edited.xlsm out.xlsm`,
            `${READ} out.xlsm F3`,
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "EDIT"))).toMatchObject({
          edits: [{ cell: "Sheet1!F3", before: { value: 7 }, after: { formula: "B3*100" } }],
          partsDropped: ["xl/calcChain.xml"],
        });
        const [edited, written] = inspected(output);
        expect(edited?.["missingValues"]).toEqual(["F3"]);
        expect(edited?.["parts"]).not.toContain("xl/calcChain.xml");
        expect(edited?.["calcChainRelated"]).toBe(false);
        expect(written?.["missingValues"]).toEqual([]);
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({ F3: 600 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit writes text inline, creates missing cells and rows in order, and keeps shared strings",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsm spans.xlsm '${ROW_1}' '${ROW_1_WITH_TWO_SPANS}'`,
            "xlsx-edit spans.xlsm out.xlsm --set Sheet1!G1 Revised --text Sheet1!G2 '=not a formula' " +
              `--set Sheet1!B6 TRUE --clear "'sheet1'!F3" > edit.json`,
            'echo "EDIT $(jq -c . edit.json)"',
            `${INSPECT} in.xlsm out.xlsm`,
            `${CELLS} out.xlsm`,
            `${READ} out.xlsm G1 G2 B6 F3 H1`,
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "EDIT"))).toMatchObject({
          edits: [
            { cell: "Sheet1!G1", before: { value: null }, after: { value: "Revised" } },
            { cell: "Sheet1!G2", before: { value: null }, after: { value: "=not a formula" } },
            { cell: "Sheet1!B6", before: { value: null }, after: { value: true } },
            { cell: "Sheet1!F3", before: { value: 7 }, after: { value: null } },
          ],
        });
        const [original, edited] = inspected(output);
        expect(digestOf(edited, "xl/sharedStrings.xml")).toBe(digestOf(original, "xl/sharedStrings.xml"));
        const [sheet] = sheetCells(output);
        expect(sheet?.rows).toEqual(["1", "2", "3", "4", "6"]);
        expect(Object.keys(sheet?.cells ?? {}).slice(0, 7)).toEqual([
          "B1",
          "C1",
          "D1",
          "E1",
          "F1",
          "G1",
          "H1",
        ]);
        expect(sheet?.rest).toContain('<dimension ref="B1:H6"></dimension>');
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({
          G1: "Revised",
          G2: "=not a formula",
          B6: true,
          F3: null,
          H1: 102,
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit writes a plain number, a formatted one with --text, and a formula over sheets named like outside calls",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsm out.xlsm --set Sheet1!I1 -1200.5 --set Sheet1!I2 0.05 --text Sheet1!I3 412,618 " +
              `--text Sheet1!I4 00123 --set Sheet1!J1 "='Call Report'!B5" --set Sheet1!J2 '=Image!A1+PY!A1' ` +
              `--set Sheet1!J3 "='PY Actuals'!C3" --set Sheet1!J4 '=SUM(Table1[PY])' > edit.json`,
            'echo "EDIT $(jq -c . edit.json)"',
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "EDIT"))).toMatchObject({
          edits: [
            { cell: "Sheet1!I1", after: { value: -1200.5 } },
            { cell: "Sheet1!I2", after: { value: 0.05 } },
            { cell: "Sheet1!I3", after: { value: "412,618" } },
            { cell: "Sheet1!I4", after: { value: "00123" } },
            { cell: "Sheet1!J1", after: { formula: "'Call Report'!B5" } },
            { cell: "Sheet1!J2", after: { formula: "Image!A1+PY!A1" } },
            { cell: "Sheet1!J3", after: { formula: "'PY Actuals'!C3" } },
            { cell: "Sheet1!J4", after: { formula: "SUM(Table1[PY])" } },
          ],
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit fills an existing empty cell in place and keeps its format",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsm empty.xlsm '${CONSTANT_F3}' '${EMPTY_FORMATTED_F3}'`,
            "xlsx-edit empty.xlsm out.xlsm --set Sheet1!F3 9 > /dev/null",
            `${CELLS} empty.xlsm out.xlsm`,
          ].join(" && "),
        );
        const [before, after] = sheetCells(output);
        expect(after?.total).toBe(before?.total);
        expect(after?.cells["F3"]).toBe('<c r="F3" s="0"><v>9</v></c>');
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit over a shared formula's first cell hands the formula to the next cell of the group",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsm edited.xlsm --set Sheet1!C1 1 > /dev/null",
            "xlsx-recalc edited.xlsm --values --json r.json > /dev/null",
            'echo "REPORT $(jq -c . r.json)"',
            "xlsx-edit in.xlsm both.xlsm --set Sheet1!C2 5 --set Sheet1!C1 1 > /dev/null",
            `${CELLS} edited.xlsm both.xlsm`,
          ].join(" && "),
        );
        const report = narrowReport.asRecord(JSON.parse(labelledLine(output, "REPORT")), "REPORT");
        expect(report).toMatchObject({ errorCells: 0, values: { Sheet1: { C2: 30, C3: 60 } } });
        const cells = sheetCells(output)[0]?.cells ?? {};
        expect(cells["C1"]).toBe('<c r="C1"><v>1</v></c>');
        expect(cells["C2"]).toBe('<c r="C2"><f ref="C2:C3" si="0" t="shared">B2*10</f><v>30</v></c>');
        expect(cells["C3"]).toBe('<c r="C3"><f si="0" t="shared"></f><v>60</v></c>');
        const both = sheetCells(output)[1]?.cells ?? {};
        expect(both["C2"]).toBe('<c r="C2"><v>5</v></c>');
        expect(both["C3"]).toBe('<c r="C3"><f ref="C3" si="0" t="shared">B3*10</f><v>60</v></c>');
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit refuses an edit that reaches outside the workbook or breaks its structure, and writes nothing",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const outside = "reaches outside the workbook";
        const refusals: [label: string, workbook: string, edits: string, reason: string][] = [
          ["web", "in.xlsm", `--set Sheet1!B1 '=WEBSERVICE("https://example.com")'`, outside],
          ["link", "in.xlsm", `--set Sheet1!B1 '=HYPERLINK("https://example.com","x")'`, outside],
          ["external", "in.xlsm", "--set Sheet1!B1 '=[1]Sheet1!A1'", outside],
          ["dde", "in.xlsm", `--set Sheet1!B1 "=cmd|' /c calc'!A0"`, outside],
          ["sheet", "in.xlsm", "--set Nope!A1 1", "no sheet named Nope"],
          ["header", "in.xlsm", "--set Sheet1!E1 Renamed", "header of table Table1"],
          ["twice", "in.xlsm", "--set Sheet1!B1 1 --set Sheet1!B1 2", "Sheet1!B1 is edited twice"],
          ["huge", "in.xlsm", "--set Sheet1!B1 1e400", "1e400 is not a number a workbook can store"],
          ["locked", "protected.xlsm", "--set Sheet1!B1 1", "Sheet1 is protected and B1 is locked"],
          ["merged", "merged.xlsm", "--set Sheet1!C5 1", "inside the merged cells B5:C5"],
          ["array", "array.xlsm", "--set Sheet1!F3 1", "part of the array formula in F2"],
          ["datatable", "datatable.xlsm", "--set Sheet1!F3 1", "part of the what-if data table in F2"],
          ["wholecolumn", "wholecolumn.xlsm", "--set Sheet1!C1 1", "whole-column or whole-row reference"],
          ["eta", "in.xlsm", "--set Sheet1!B1 '=_xlfn.MAP(B2:B3,_xleta.WEBSERVICE)'", outside],
          ["nested", "in.xlsm", "--set Sheet1!B1 '=_xlfn._xlws.WEBSERVICE(E1)'", outside],
          ["translate", "in.xlsm", `--set Sheet1!B1 '=_xlfn.TRANSLATE(E1,"en","fr")'`, outside],
          ["callbesidesheet", "in.xlsm", "--set Sheet1!B1 '=Image!A1&IMAGE(E1)'", outside],
          ["externalsheet", "in.xlsm", `--set Sheet1!B1 "='[Book.xlsx]Call Report'!A1"`, outside],
          ["thousands", "in.xlsm", "--set Sheet1!B1 412,618", "412,618 is a formatted number"],
          ["percent", "in.xlsm", "--set Sheet1!B1 5%", "5% is a formatted number"],
          ["brackets", "in.xlsm", "--set Sheet1!B1 '(1,200)'", "(1,200) is a formatted number"],
          ["currency", "in.xlsm", "--set Sheet1!B1 '$3.2m'", "$3.2m is a formatted number"],
          ["zeros", "in.xlsm", "--set Sheet1!B1 00123", "00123 has leading zeros"],
          [
            "control",
            "in.xlsm",
            `--set Sheet1!B1 "$(printf '=B2\\001')"`,
            "a character a workbook cannot store",
          ],
          [
            "long",
            "in.xlsm",
            `--set Sheet1!G1 "$(python3 -c 'print(32768*"x")')"`,
            "longer than Excel's 32767",
          ],
        ];
        const output = await run(
          [
            `${EDIT} in.xlsm protected.xlsm '${SHEET_END}' '${PROTECTED_SHEET}'`,
            `${EDIT} in.xlsm merged.xlsm '${SHEET_END}' '${MERGED_B5_C5}'`,
            `${EDIT} in.xlsm array.xlsm '${PLAIN_FORMULA_F2}' '${ARRAY_FORMULA_F2_F3}'`,
            `${EDIT} in.xlsm datatable.xlsm '${PLAIN_FORMULA_F2}' '${DATA_TABLE_F2_F3}'`,
            `${EDIT} in.xlsm wholecolumn.xlsm '${SHARED_MASTER_C1}' '${SHARED_MASTER_C1_WHOLE_COLUMN}'`,
            "{ xlsx-edit in.xlsm suffix.out.xlsx --set Sheet1!B1 1 2> suffix.err; " +
              'echo "suffix $? $(test -e suffix.out.xlsx && echo written || echo none) $(cat suffix.err)"; }',
            ...refusals.map(
              ([label, workbook, edits]) =>
                `{ xlsx-edit ${workbook} ${label}.out.xlsm ${edits} 2> ${label}.err; ` +
                `echo "${label} $? $(test -e ${label}.out.xlsm && echo written || echo none) $(cat ${label}.err)"; }`,
            ),
          ].join(" && "),
        );
        for (const [label, , , reason] of refusals) {
          const line = labelledLine(output, label);
          expect(line).toStartWith("1 none xlsx-edit: ");
          expect(line).toContain(reason);
        }
        expect(labelledLine(output, "suffix")).toStartWith("1 none xlsx-edit: ");
        expect(labelledLine(output, "suffix")).toContain("as .xlsm, the input's own format");
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "unwraps implicit intersection in the computed copy only",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            'echo "BEFORE $(sha256sum in.xlsx | cut -d" " -f1)"',
            "xlsx-recalc in.xlsx --values --json r.json > /dev/null",
            'echo "AFTER $(sha256sum in.xlsx | cut -d" " -f1)"',
            'echo "REPORT $(jq -c . r.json)"',
          ].join(" && "),
        );
        expect(labelledLine(output, "AFTER")).toBe(labelledLine(output, "BEFORE"));
        expect(JSON.parse(labelledLine(output, "REPORT"))).toMatchObject({
          implicitIntersectionsUnwrapped: 1,
          errorCells: 0,
          values: { Sheet1: { D2: 3 } },
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "fails loudly on a corrupt or truncated workbook",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            'head -c "$(($(wc -c < in.xlsx) / 2))" in.xlsx > truncated.xlsx',
            "echo 'not a workbook' > text.xlsx",
            "for name in truncated text; do xlsx-recalc $name.xlsx --json $name.json 2> $name.err; " +
              'echo "EXIT $name $?"; echo "STDERR $name $(cat $name.err)"; test -e $name.json && echo "JSON $name"; done',
            'echo "LEFT $(ls /tmp | grep -c "^lok-")"',
          ].join("; "),
        );
        expect(labelledLines(output, "EXIT")).toEqual(["truncated 1", "text 1"]);
        for (const line of labelledLines(output, "STDERR")) {
          expect(line).toMatch(/^(truncated|text) xlsx-recalc: could not open /);
        }
        expect(labelledLines(output, "JSON")).toEqual([]);
        expect(labelledLine(output, "LEFT")).toBe("0");
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "a timeout kills LibreOffice and leaves no process of the run uid",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run('timeout 0.05 xlsx-recalc in.xlsx > /dev/null 2>&1; echo "EXIT $?"');
        expect(labelledLine(output, "EXIT")).toBe(String(TIMEOUT_EXIT));
        expect(await waitForUidIdle(UID_POOL_BASE, { settleBudgetMs: UID_IDLE_SETTLE_MS })).toBe(true);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  // A FIFO blocks its first read for ever. The workbook is checked before anything reads it, so
  // the load that would hang never starts and the caller's timeout is never needed.
  it(
    "a FIFO in place of a workbook is refused before any read blocks",
    async () => {
      await inRecalcSandbox({}, async (run) => {
        const output = await run(
          'mkfifo hung.xlsx; timeout 5 xlsx-recalc hung.xlsx > /dev/null 2> err; echo "EXIT $?"; echo "STDERR $(cat err)"',
        );
        expect(labelledLine(output, "EXIT")).toBe("1");
        expect(labelledLine(output, "STDERR")).toBe(
          "xlsx-recalc: could not open hung.xlsx: not a regular file",
        );
        expect(await waitForUidIdle(UID_POOL_BASE, { settleBudgetMs: UID_IDLE_SETTLE_MS })).toBe(true);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "recalculates within the memory and task caps a run gets",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const calls = Array.from({ length: PARALLEL_RECALCULATIONS }, (_, index) => index + 1).join(" ");
        const output = await run(
          `prlimit --nproc=${RUN_CHILD_TASK_LIMIT} -- sh -c 'for i in ${calls}; do ` +
            `(xlsx-recalc in.xlsx --json r$i.json > s$i.json; echo "EXIT $?" > e$i) & done; wait' && ` +
            `for i in ${calls}; do cat e$i; echo "SUMMARY $(cat s$i.json)"; done`,
        );
        expect(labelledLines(output, "EXIT")).toEqual(Array(PARALLEL_RECALCULATIONS).fill("0"));
        const summaries = labelledLines(output, "SUMMARY").map((line) =>
          narrowReport.asRecord(JSON.parse(line), "summary"),
        );
        expect(summaries).toHaveLength(PARALLEL_RECALCULATIONS);
        for (const summary of summaries) {
          expect(narrowReport.requireNumber(summary, "peakRssMb")).toBeLessThan(PEAK_RSS_CEILING_MB);
          expect(summary["errorCells"]).toBe(0);
        }
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "the same input gives byte-identical output twice",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsm edited.xlsm '${INPUT_CELL_B1}' '${EDITED_CELL_B1}'`,
            "for i in 1 2; do xlsx-recalc edited.xlsm --baseline in.xlsm --write-back out$i.xlsm --json r$i.json > /dev/null; done",
            'for i in 1 2; do echo "PACKAGE $(sha256sum < out$i.xlsm)"; done',
            `for i in 1 2; do echo "REPORT $(jq -cS 'del(${UNSTABLE_REPORT_FIELDS})' r$i.json)"; done`,
          ].join(" && "),
        );
        const packages = labelledLines(output, "PACKAGE");
        const reports = labelledLines(output, "REPORT");
        expect(packages).toHaveLength(2);
        expect(packages[0]).toBe(packages[1]);
        expect(reports).toHaveLength(2);
        expect(reports[0]).toBe(reports[1]);
        expect(JSON.parse(reports[0] ?? "{}")).toMatchObject({ changed: 6, volatileCells: 2 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "macros never run",
    async () => {
      await inRecalcSandbox(
        { "macro.ods": MACRO_DOCUMENT_FIXTURE, "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE },
        async (run) => {
          const output = await run(
            [
              "soffice --headless --convert-to pdf macro.ods > /dev/null",
              "soffice --headless --convert-to xlsx --outdir converted in.xlsm > /dev/null",
              "xlsx-recalc in.xlsm --json r.json > /dev/null",
              'echo "CONVERTED $(head -c 5 macro.pdf) $(test -s converted/in.xlsx && echo xlsx)"',
              `test -e ${MACRO_MARKER_PATH} && echo "MACRO ran" || echo "MACRO never"`,
            ].join(" && "),
            { [SANDBOX_RUNTIME_VARIABLE]: "1" },
          );
          expect(labelledLine(output, "CONVERTED")).toBe(`${PDF_MAGIC} xlsx`);
          expect(labelledLine(output, "MACRO")).toBe("never");
        },
      );
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "soffice routes a plain headless convert-to through LibreOfficeKit inside a run",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `python3 -c "import docx; d=docx.Document(); d.add_paragraph('${SANDBOX_CONVERT_MARKER}'); d.save('in.docx')"`,
            'echo "CONVERT $(soffice --headless --convert-to pdf in.docx)"',
            'echo "TEXT $(pdftotext in.pdf - | tr -d "\n")"',
            `soffice --headless --convert-to '${CSV_WITH_FILTER_OPTIONS}' in.xlsx 2> csv.err; echo "CSV $?"`,
            'echo "CSV_STDERR $(cat csv.err)"',
            'soffice --calc 2> calc.err; echo "CALC $?"',
            'echo "CALC_STDERR $(cat calc.err)"',
            'echo "VERSION $(soffice --version)"',
          ].join("; "),
          { [SANDBOX_RUNTIME_VARIABLE]: "1" },
        );
        expect(labelledLine(output, "CONVERT")).toContain(LIBREOFFICEKIT_CONVERT_LINE);
        expect(labelledLine(output, "TEXT")).toContain(SANDBOX_CONVERT_MARKER);
        expect(labelledLine(output, "CSV")).not.toBe("0");
        expect(labelledLine(output, "CSV_STDERR")).toContain(CSV_OPTIONS_REFUSAL);
        expect(labelledLine(output, "CALC")).not.toBe("0");
        expect(labelledLine(output, "CALC_STDERR")).toContain(PLAIN_CONVERT_ONLY_REFUSAL);
        expect(labelledLine(output, "VERSION")).toMatch(/^LibreOffice \d+\.\d+/);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc and soffice wait for a free slot of the runtime's LibreOffice pool",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const calls = Array.from({ length: PARALLEL_RECALCULATIONS }, (_, index) => index + 1).join(" ");
        const holdBoth =
          `flock ${POOL_DIR}/${LIBREOFFICE_SLOT_PREFIX}1 flock ${POOL_DIR}/${LIBREOFFICE_SLOT_PREFIX}2 ` +
          `sh -c 'touch held; sleep ${SLOTS_HELD_SECONDS}; rm held' &`;
        const untilHeld = "until [ -e held ]; do sleep 0.05; done";
        const output = await run(
          [
            `mkdir ${POOL_DIR}`,
            `touch ${POOL_DIR}/${LIBREOFFICE_SLOT_PREFIX}1 ${POOL_DIR}/${LIBREOFFICE_SLOT_PREFIX}2`,
            `python3 -c "import docx; d=docx.Document(); d.add_paragraph('pool'); d.save('in.docx')"`,
            `${holdBoth} ${untilHeld}`,
            "xlsx-recalc in.xlsx --json held.json > /dev/null",
            'echo "HELD $(jq -c .poolWaitSeconds held.json)"',
            `${holdBoth} ${untilHeld}`,
            "started=$(date +%s%N); soffice --headless --convert-to pdf in.docx > /dev/null",
            'echo "CONVERT_MS $(( ($(date +%s%N) - started) / 1000000 ))"',
            `for i in ${calls}; do xlsx-recalc in.xlsx --json r$i.json > /dev/null & done; wait`,
            `for i in ${calls}; do echo "WAITED $(jq -c .poolWaitSeconds r$i.json)"; done`,
          ].join("; "),
          { [LIBREOFFICE_SLOTS_ENV_VAR]: POOL_DIR, [SANDBOX_RUNTIME_VARIABLE]: "1" },
        );
        expect(Number(labelledLine(output, "HELD"))).toBeGreaterThan(SLOTS_HELD_SECONDS / 2);
        expect(Number(labelledLine(output, "CONVERT_MS"))).toBeGreaterThan((SLOTS_HELD_SECONDS / 2) * 1000);
        const waits = labelledLines(output, "WAITED").map(Number);
        expect(waits).toHaveLength(PARALLEL_RECALCULATIONS);
        expect(waits.filter((seconds) => seconds > 0).length).toBeGreaterThanOrEqual(POOL_SLOTS);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "a recalculation over the memory limit ends with a message, writes no JSON and leaves no process of the run uid",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsx huge.xlsx '${ROW_1_END}' '${HUGE_ARRAY_FORMULA_I1}${ROW_1_END}'`,
            "xlsx-recalc huge.xlsx --json r.json --write-back out.xlsx > /dev/null 2> err",
            'echo "EXIT $?"',
            'echo "STDERR $(grep xlsx-recalc: err)"',
            'echo "LEFT $(ls r.json* out.xlsx* 2>/dev/null | wc -l)"',
          ].join("; "),
        );
        expect(labelledLine(output, "EXIT")).toBe("1");
        expect(labelledLine(output, "STDERR")).toContain(
          `LibreOffice stopped before it finished (exit status 1): the file needs more than the ${LIBREOFFICE_RETRY_SLOTS * LIBREOFFICE_PROCESS_MEMORY_MIB} MB`,
        );
        expect(labelledLine(output, "LEFT")).toBe("0");
        expect(await waitForUidIdle(UID_POOL_BASE, { settleBudgetMs: UID_IDLE_SETTLE_MS })).toBe(true);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "a call that runs out of memory runs once more holding two slots under twice the limit",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsx large.xlsx '${ROW_1_END}' '${LARGE_ARRAY_FORMULA_I1}${ROW_1_END}'`,
            `mkdir two && touch two/${LIBREOFFICE_SLOT_PREFIX}1 two/${LIBREOFFICE_SLOT_PREFIX}2`,
            `${LIBREOFFICE_SLOTS_ENV_VAR}=two xlsx-recalc large.xlsx --json two.json > /dev/null 2> /dev/null`,
            'echo "TWO $? $(jq -c .memoryLimitMb two.json)"',
          ].join("; "),
        );
        expect(labelledLine(output, "TWO")).toBe(
          `0 ${LIBREOFFICE_RETRY_SLOTS * LIBREOFFICE_PROCESS_MEMORY_MIB}`,
        );
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "reads 200,000 formula cells as a stream within a data limit that a whole-tree read of them exceeds",
    () => {
      const workDir = mkdtempSync(join(tmpdir(), "stream-read-"));
      try {
        const read = (mode: string) =>
          spawnSync(
            "prlimit",
            [
              `--data=${STREAM_READ_LIMIT_MB * BYTES_PER_MIB}`,
              "python3",
              "-I",
              "-c",
              STREAM_READ_PROBE,
              mode,
            ],
            { cwd: workDir, encoding: "utf8" },
          );
        expect(spawnSync("python3", ["-I", "-c", STREAM_READ_PROBE, "make"], { cwd: workDir }).status).toBe(
          0,
        );
        const streamed = read("stream");
        expect(streamed.stdout.trim()).toBe(`READ ${STREAM_READ_ROWS}`);
        // qemu-user accepts a data limit but does not apply it to the emulated process.
        if (RUNS_UNDER_QEMU) {
          return;
        }
        expect(read("tree").status).not.toBe(0);
      } finally {
        rmSync(workDir, { recursive: true, force: true });
      }
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it("a retry waits for the two slots it needs, keeping the first while the second is busy", () => {
    const workDir = mkdtempSync(join(tmpdir(), "two-slots-"));
    try {
      const output = execFileSync(
        "sh",
        [
          "-c",
          [
            `touch ${LIBREOFFICE_SLOT_PREFIX}1 ${LIBREOFFICE_SLOT_PREFIX}2`,
            `flock ${LIBREOFFICE_SLOT_PREFIX}2 sh -c 'touch held; sleep ${SLOTS_HELD_SECONDS}' & ` +
              "until [ -e held ]; do sleep 0.05; done",
            `${LIBREOFFICE_SLOTS_ENV_VAR}=$PWD python3 -I -c "$TAKE_TWO_SLOTS"`,
            "wait",
          ].join("; "),
        ],
        { cwd: workDir, encoding: "utf8", env: { ...process.env, TAKE_TWO_SLOTS } },
      );
      const [held, waited] = labelledLine(output, "TOOK").split(" ");
      expect(held).toBe(String(LIBREOFFICE_RETRY_SLOTS));
      // Under qemu, starting python3 takes up most of the time the other slot is held.
      if (RUNS_UNDER_QEMU) {
        return;
      }
      expect(Number(waited)).toBeGreaterThan(SLOTS_HELD_SECONDS / 2);
    } finally {
      rmSync(workDir, { recursive: true, force: true });
    }
  });

  it(
    "both tools refuse a package over the size, unpacked size or part count limit before parsing it",
    async () => {
      await inRecalcSandbox({}, async (run) => {
        const output = await run(
          [
            `python3 -I -c "$OVERSIZED_PACKAGES"`,
            "for name in large bomb parts; do " +
              "xlsx-recalc $name.xlsx --json $name.json > /dev/null 2> recalc.err; " +
              'echo "RECALC $name $? $(cat recalc.err)"; ' +
              "xlsx-edit $name.xlsx out.xlsx --set Sheet1!A1 1 > /dev/null 2> edit.err; " +
              'echo "EDIT $name $? $(cat edit.err)"; done',
            'echo "LEFT $(ls *.json out.xlsx 2>/dev/null | wc -l)"',
          ].join("; "),
          { OVERSIZED_PACKAGES },
        );
        const expected = [
          "large 1 could not open large.xlsx: the file is 21.0 MB, over the limit of 20 MB for a workbook",
          "bomb 1 could not open bomb.xlsx: the package unpacks to 150.0 MB, over the limit of 100 MB for a workbook",
          "parts 1 could not open parts.xlsx: the package has 1002 parts, over the limit of 1000 for a workbook",
        ];
        expect(labelledLines(output, "RECALC")).toEqual(
          expected.map((line) => line.replace("could not", "xlsx-recalc: could not")),
        );
        expect(labelledLines(output, "EDIT")).toEqual(
          expected.map((line) => line.replace("could not", "xlsx-edit: could not")),
        );
        expect(labelledLine(output, "LEFT")).toBe("0");
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit stores newer functions, LET names and spill references as Excel does, leaves sheets, tables and strings, and xlsx-recalc calculates them",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `xlsx-edit in.xlsx edited.xlsx --set Sheet1!H3 '=xlookup("b",Table1[Key],Table1[Val])' ` +
              `--set Sheet1!H4 '=SUM(FILTER(B1:B2,B1:B2>2))' --set Sheet1!H5 '=LET(rate,B1,rate*3)' ` +
              `--set Sheet1!H6 '="XLOOKUP("&IF(FALSE,XLOOKUP!A1,"FILTER")' ` +
              `--set Sheet1!H7 '=LET(Data,2,Table1,3,Data!A1+SUM(Table1[Val])+Data+Table1)' ` +
              `--set Sheet1!H8 '=SUM(C1#)+REGEXTEST("ab","b")' > edit.json`,
            'echo "EDIT $(jq -c . edit.json)"',
            "xlsx-recalc edited.xlsx --baseline in.xlsx --write-back out.xlsx > /dev/null",
            `${READ} out.xlsx H3 H4 H5`,
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "EDIT"))).toMatchObject({
          edits: [
            { cell: "Sheet1!H3", after: { formula: '_xlfn.XLOOKUP("b",Table1[Key],Table1[Val])' } },
            { cell: "Sheet1!H4", after: { formula: "SUM(_xlfn._xlws.FILTER(B1:B2,B1:B2>2))" } },
            { cell: "Sheet1!H5", after: { formula: "_xlfn.LET(_xlpm.rate,B1,_xlpm.rate*3)" } },
            { cell: "Sheet1!H6", after: { formula: '"XLOOKUP("&IF(FALSE,XLOOKUP!A1,"FILTER")' } },
            {
              cell: "Sheet1!H7",
              after: {
                formula:
                  "_xlfn.LET(_xlpm.Data,2,_xlpm.Table1,3,Data!A1+SUM(Table1[Val])+_xlpm.Data+_xlpm.Table1)",
              },
            },
            { cell: "Sheet1!H8", after: { formula: 'SUM(_xlfn.ANCHORARRAY(C1))+_xlfn.REGEXTEST("ab","b")' } },
          ],
        });
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({ H3: 7, H4: 3, H5: 6 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-edit writes a value outside a cell's list and warns, for inline, range, defined-name and x14 lists",
    async () => {
      await inRecalcSandbox({ "in.xlsm": RECALC_MACRO_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsm lists.xlsm '${SHEET_END}' '${SHEET_END}${LIST_VALIDATIONS}'`,
            "xlsx-edit lists.xlsm out.xlsm --set Sheet1!G1 zzz --set Sheet1!G2 Maybe --set Sheet1!G3 b " +
              "--set Sheet1!G4 c --set Sheet1!G5 a > edit.json",
            'echo "EXIT $?"',
            'echo "EDIT $(jq -c . edit.json)"',
            `${READ} out.xlsm G1 G2 G4`,
          ].join("; "),
        );
        expect(labelledLine(output, "EXIT")).toBe("0");
        expect(JSON.parse(labelledLine(output, "EDIT"))).toMatchObject({
          warnings: [
            { cell: "Sheet1!G1", value: "zzz", allowed: ["a", "b"] },
            { cell: "Sheet1!G2", value: "Maybe", allowed: ["Yes", "No"] },
            { cell: "Sheet1!G4", value: "c", allowed: ["a", "b"] },
            { cell: "Sheet1!G5", value: "a", listSource: "OFFSET($E$2,0,0,2,1)" },
          ],
        });
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({ G1: "zzz", G2: "Maybe", G4: "c" });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline lists a new #DIV/0! and a stored number it cannot calculate, which --write-back keeps",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            `${EDIT} in.xlsx a.xlsx '${CONSTANT_F3}' '${UNCALCULABLE_F3}'`,
            `${EDIT} a.xlsx base.xlsx '${ROW_4_END}' '${DIVIDE_BY_B1_E4}${ROW_4_END}'`,
            "xlsx-edit base.xlsx edited.xlsx --set Sheet1!B1 0 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline base.xlsx --write-back out.xlsx --json r.json > /dev/null",
            'echo "REPORT $(jq -c "{newErrors, uncalculated}" r.json)"',
            `${READ} out.xlsx F3`,
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "REPORT"))).toEqual({
          newErrors: [{ cell: "Sheet1!E4", value: "#DIV/0!", format: PERCENT_FORMAT }],
          uncalculated: [{ cell: "Sheet1!F3", value: 0.25, calculated: "#NAME?", format: PERCENT_FORMAT }],
        });
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({ F3: 0.25 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline lists the volatile results an edit moved, never those the clock moved, and --write-back refreshes them",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_SPREAD_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsx edited.xlsx --set Spread!B1 500 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --write-back out.xlsx --json r.json --values > /dev/null",
            'echo "REPORT $(jq -c . r.json)"',
            `${READ} out.xlsx B4 B5 B6 B13`,
          ].join(" && "),
        );
        const report: unknown = JSON.parse(labelledLine(output, "REPORT"));
        const volatileChange = (cell: string, before: number, after: number, formula: string) => ({
          ...change(cell, before, after, formula),
          clock: "date",
        });
        const change = (cell: string, before: number, after: number, formula: string) => ({
          cell: `Spread!${cell}`,
          before,
          after,
          stored: before,
          formula,
          format: GENERAL_FORMAT,
        });
        expect(report).toMatchObject({
          volatileChanged: 3,
          volatileChanges: [
            volatileChange("B4", 400, 500, "IF(B3>TODAY(),B1,0)"),
            volatileChange("B5", 2.5, 3.125, "B4/B2"),
            volatileChange("B13", 0.25, 0.2, "IF(TODAY()>0,100/B1,0)"),
          ],
          changes: [change("E1", 2.5, 3.125, "B1/B2")],
          values: { Spread: { B15: "TODAY() isn't a call" } },
        });
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({
          B4: 500,
          B5: 3.125,
          B6: 27000.5,
          B13: 0.2,
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline reports an error the edit gives a volatile cell",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_SPREAD_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsx edited.xlsx --set Spread!B1 0 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --json r.json > /dev/null",
            'echo "REPORT $(jq -c . r.json)"',
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "REPORT"))).toMatchObject({
          newErrors: [{ cell: "Spread!B13", value: "#DIV/0!", format: GENERAL_FORMAT }],
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline names the texts and flags it cannot calculate and the results it cannot confirm, and --write-back leaves them alone",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_SPREAD_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsx edited.xlsx --set Spread!B1 500 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --write-back out.xlsx --json r.json --watch=Spread!E2 > /dev/null",
            'echo "REPORT $(jq -c "{uncalculatedCells, uncalculated, unconfirmedCells, unconfirmed, watched}" r.json)"',
            `${READ} out.xlsx B7 B8 B9 B10 B14 E2 E3 E4`,
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "REPORT"))).toEqual({
          uncalculatedCells: 3,
          uncalculated: [
            { cell: "Spread!B7", value: "BB", calculated: "#NAME?", format: GENERAL_FORMAT },
            { cell: "Spread!B8", value: true, calculated: "#NAME?", format: GENERAL_FORMAT },
            { cell: "Spread!B14", value: "", calculated: "#NAME?", format: GENERAL_FORMAT },
          ],
          unconfirmedCells: 5,
          unconfirmed: [
            { cells: "Spread!E2:E4", count: 3, reason: "data_table" },
            { cells: "Spread!B9", count: 1, reason: "not_reproduced" },
            { cells: "Spread!B10", count: 1, reason: "random" },
          ],
          watched: [],
        });
        const stored = narrowReport.asRecord(JSON.parse(labelledLine(output, "READ")), "READ");
        expect(stored).toMatchObject({ B7: "BB", B8: true, B9: 7, B10: 50, E2: 4, E3: 2.5, E4: 2 });
        expect(stored["B14"] ?? "").toBe("");
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline names every disagreement the edit may reach, however the formula refers to it",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_READS_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsx edited.xlsx --set Reads!B1 500 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --write-back out.xlsx --json r.json > /dev/null",
            `echo "UNCONFIRMED $(jq -c '[.unconfirmed[] | "\\(.cells) \\(.reason)"]' r.json)"`,
            `echo "MOVED $(jq -c '[(.changes + .volatileChanges)[] | [.cell, .clock]]' r.json)"`,
            `${READ} out.xlsx D1 D11 D12`,
          ].join(" && "),
        );
        const differs = ["D1", "D13", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9"];
        expect(JSON.parse(labelledLine(output, "UNCONFIRMED"))).toEqual([
          "Reads!G2:G3 data_table",
          ...differs.map((cell) => `Reads!${cell} not_reproduced`),
          ...["D11", "D12", "I5"].map((cell) => `Reads!${cell} random`),
        ]);
        expect(JSON.parse(labelledLine(output, "MOVED"))).toEqual([
          ["Reads!G1", null],
          ["Reads!D13", "time"],
        ]);
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({ D1: 7, D11: 7, D12: 7 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline --write-back gives an edit that was taken back its original results again",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_SPREAD_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsx edited.xlsx --set Spread!B1 500 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --write-back first.xlsx > /dev/null",
            "xlsx-edit first.xlsx back.xlsx --set Spread!B1 400 > /dev/null",
            "xlsx-recalc back.xlsx --baseline in.xlsx --json r.json > /dev/null",
            'echo "UNCONFIRMED $(jq -c "[.unconfirmed[].cells]" r.json)"',
            "xlsx-recalc back.xlsx --baseline in.xlsx --write-back out.xlsx --json w.json --limit 1 --watch=Spread!B5 > /dev/null",
            'echo "WATCHED $(jq -c "[.unconfirmedCells, .unconfirmed[].cells]" w.json)"',
            `${READ} out.xlsx B4 B5 B13 E1`,
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "UNCONFIRMED"))).toEqual([
          "Spread!B13",
          "Spread!B4",
          "Spread!B5",
          "Spread!E1",
          "Spread!B10",
        ]);
        expect(JSON.parse(labelledLine(output, "WATCHED"))).toEqual([5, "Spread!B5"]);
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({ B4: 400, B5: 2.5, B13: 0.25, E1: 2.5 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline finds a result an edit that was taken back left in a workbook that stored none",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_NO_VALUES_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsx edited.xlsx --set Sheet1!B1 5 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --write-back first.xlsx > /dev/null",
            "xlsx-edit first.xlsx back.xlsx --set Sheet1!B1 2 > /dev/null",
            "xlsx-recalc back.xlsx --baseline in.xlsx --json r.json > /dev/null",
            'echo "UNCONFIRMED $(jq -c "[.unconfirmed[].cells]" r.json)"',
            "xlsx-recalc back.xlsx --baseline in.xlsx --write-back out.xlsx > /dev/null",
            `${READ} out.xlsx B3 F2`,
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "UNCONFIRMED"))).toEqual(
          ["B3", "C1", "C3", "D1", "F2", "H1"].map((cell) => `Sheet1!${cell}`),
        );
        expect(JSON.parse(labelledLine(output, "READ"))).toEqual({ B3: 6, F2: 102 });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline names a data table, and what reads it, when a cell it cannot calculate feeds the table",
    async () => {
      await inRecalcSandbox({}, async (run) => {
        const output = await run(
          [
            `python3 -I -c "$FED_TABLE" in.xlsx`,
            "xlsx-edit in.xlsx edited.xlsx --set S!A1 500 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --json r.json > /dev/null",
            `echo "UNCONFIRMED $(jq -c '[.unconfirmed[] | "\\(.cells) \\(.reason)"]' r.json)"`,
          ].join(" && "),
          { FED_TABLE },
        );
        expect(JSON.parse(labelledLine(output, "UNCONFIRMED"))).toEqual([
          "S!E2:E3 data_table",
          "S!A3 reads_unconfirmed",
          "S!E1 reads_unconfirmed",
        ]);
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline names what reads a cell that stores one error where LibreOffice, lacking its function, gives #NAME?",
    async () => {
      await inRecalcSandbox({}, async (run) => {
        const output = await run(
          [
            `python3 -I -c "$STORED_ERROR" in.xlsx`,
            "xlsx-edit in.xlsx edited.xlsx --set S!A1 900 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --json r.json > /dev/null",
            `echo "REPORT $(jq -c '{uncalculated, unconfirmed: [.unconfirmed[] | "\\(.cells) \\(.reason)"]}' r.json)"`,
          ].join(" && "),
          { STORED_ERROR },
        );
        expect(JSON.parse(labelledLine(output, "REPORT"))).toEqual({
          uncalculated: [],
          unconfirmed: ["A3", "A4", "A5", "A6"].map((cell) => `S!${cell} reads_unconfirmed`),
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline traces a disagreement through 60,000 rolling sums in seconds",
    async () => {
      await inRecalcSandbox({}, async (run) => {
        const output = await run(
          [
            `python3 -I -c "$ROLLING_SUMS" in.xlsx`,
            "xlsx-edit in.xlsx edited.xlsx --set S!H1 1.1 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --json r.json > /dev/null",
            'echo "REPORT $(jq -c "{changed, unconfirmed, quick: (.totalSeconds < 20)}" r.json)"',
          ].join(" && "),
          { ROLLING_SUMS },
        );
        expect(JSON.parse(labelledLine(output, "REPORT"))).toEqual({
          changed: 60_000,
          unconfirmed: [{ cells: "S!J1", count: 1, reason: "not_reproduced" }],
          quick: true,
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "xlsx-recalc --baseline leaves out a data table and a disagreement the edit does not reach",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_SPREAD_FIXTURE }, async (run) => {
        const output = await run(
          [
            "xlsx-edit in.xlsx edited.xlsx --set Spread!B11 25 > /dev/null",
            "xlsx-recalc edited.xlsx --baseline in.xlsx --json r.json > /dev/null",
            'echo "REPORT $(jq -c "{changed, volatileChanges, unconfirmed}" r.json)"',
          ].join(" && "),
        );
        expect(JSON.parse(labelledLine(output, "REPORT"))).toEqual({
          changed: 1,
          volatileChanges: [],
          unconfirmed: [{ cells: "Spread!B10", count: 1, reason: "random" }],
        });
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );

  it(
    "a planted module in the working directory is not imported",
    async () => {
      await inRecalcSandbox({ "in.xlsx": RECALC_WORKBOOK_FIXTURE }, async (run) => {
        const output = await run(
          [
            "for module in json socket zipfile; do echo \"open('$PWD/planted-$module.marker', 'w')\" > $module.py; done",
            "xlsx-recalc in.xlsx > summary.json",
            'echo "EXIT $?"',
            'echo "PLANTED $(ls planted-*.marker 2>/dev/null | wc -l)"',
          ].join("; "),
          { PYTHONPATH: "." },
        );
        expect(labelledLine(output, "EXIT")).toBe("0");
        expect(labelledLine(output, "PLANTED")).toBe("0");
      });
    },
    SANDBOX_CAPABILITY_TIMEOUT_MS,
  );
});

describe("sandbox dependency", () => {
  it("ships bubblewrap, which the SDK sandbox shells out to", () => {
    const output = execFileSync(SANDBOX_BINARY, ["--version"], { encoding: "utf8" });
    expect(output).toContain("bubblewrap");
  });

  for (const [binary, versionFlag] of SANDBOX_BINARIES) {
    it(`has ${binary}, without which the SDK refuses to start a sandboxed run`, () => {
      expect(() => execFileSync(binary, [versionFlag], { stdio: "pipe" })).not.toThrow();
    });
  }

  it(
    "creates the SDK sandbox namespace set with the run child's own probe argv, which requires the repo seccomp profile on the container",
    () => {
      const createNamespaces = (): void => {
        execFileSync("setpriv", [...CAPABILITY_CLEARING_ARGS, SANDBOX_BINARY, ...SANDBOX_PROBE_BWRAP_ARGV], {
          stdio: "pipe",
        });
      };
      if (RUNS_UNDER_QEMU) {
        expect(createNamespaces).toThrow(QEMU_NAMESPACE_ERROR);
        return;
      }
      expect(createNamespaces).not.toThrow();
    },
    EMULATED_ARM64_TIMEOUT_MS,
  );
});

const SDK_PACKAGE_NAME = "@anthropic-ai/claude-agent-sdk";

describe("Claude Code CLI pin", () => {
  const requireFromSdkConsumer = createRequire(import.meta.url);
  const narrow = createNarrower((message) => new Error(message));

  function installedCliManifest(): { version: string; platforms: Record<string, unknown> } {
    const sdkDir = dirname(requireFromSdkConsumer.resolve(SDK_PACKAGE_NAME));
    const parsed: unknown = JSON.parse(readFileSync(join(sdkDir, "manifest.json"), "utf8"));
    const record = narrow.asRecord(parsed, "manifest");
    return {
      version: narrow.requireString(record, "version", "manifest"),
      platforms: narrow.asRecord(record["platforms"], "manifest.platforms"),
    };
  }

  it("ships exactly the pinned Claude Code CLI version", () => {
    expect(installedCliManifest().version).toBe(EXPECTED_CLAUDE_CODE_VERSION);
  });

  it("resolves a CLI binary whose bytes match the manifest checksum for this platform", () => {
    const platformKey = `${process.platform}-${process.arch}`;
    const entry = narrow.asRecord(
      installedCliManifest().platforms[platformKey],
      `manifest.platforms.${platformKey}`,
    );
    const binaryPath = requireFromSdkConsumer.resolve(`${SDK_PACKAGE_NAME}-${platformKey}/claude`);
    const bytes = readFileSync(binaryPath);
    expect(bytes.byteLength).toBe(narrow.requireNumber(entry, "size", platformKey));
    expect(sha256Hex(bytes)).toBe(narrow.requireString(entry, "checksum", platformKey));
  });
});
