import { chmodSync, existsSync, mkdirSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";

// Every LibreOffice call of every run takes one slot of this pool (ADR 0172). A slot is a file a
// call holds an exclusive flock on while it runs; toolbelt/libreoffice/lok.py reads the directory
// from the variable and the files by their prefix, and src/toolbelt.test.ts checks the two agree.
export const LIBREOFFICE_SLOTS_ENV_VAR = "LIBREOFFICE_SLOTS";
export const LIBREOFFICE_SLOT_PREFIX = "slot-";
// A call that runs out of memory runs once more holding this many slots under this many times the
// per-process limit, so the pool's memory stays what the pairing budgets.
export const LIBREOFFICE_RETRY_SLOTS = 2;
const LIBREOFFICE_SLOTS_DIR_NAME = "libreoffice-slots";
// Runs read the slots and never write them: flock takes a read-only descriptor.
const SLOTS_DIR_MODE = 0o755;
const SLOT_FILE_MODE = 0o444;

export function libreOfficeSlotsPath(workspaceRoot: string): string {
  return join(workspaceRoot, LIBREOFFICE_SLOTS_DIR_NAME);
}

export function prepareLibreOfficeSlots(workspaceRoot: string, poolSize: number): string {
  const directory = libreOfficeSlotsPath(workspaceRoot);
  mkdirSync(directory, { recursive: true, mode: SLOTS_DIR_MODE });
  chmodSync(directory, SLOTS_DIR_MODE);
  for (const name of readdirSync(directory)) {
    rmSync(join(directory, name), { force: true });
  }
  for (let slot = 1; slot <= poolSize; slot += 1) {
    writeFileSync(join(directory, `${LIBREOFFICE_SLOT_PREFIX}${slot}`), "", { mode: SLOT_FILE_MODE });
  }
  return directory;
}

// A runtime that prepared no pool (a test, a one-shot run) leaves its runs unpooled.
export function existingLibreOfficeSlots(workspaceRoot: string): string | undefined {
  const directory = libreOfficeSlotsPath(workspaceRoot);
  return existsSync(directory) ? directory : undefined;
}
