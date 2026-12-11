import { describe, expect, it } from "bun:test";
import { mkdtempSync, readdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import {
  existingLibreOfficeSlots,
  LIBREOFFICE_SLOT_PREFIX,
  libreOfficeSlotsPath,
  prepareLibreOfficeSlots,
} from "./libreoffice-pool.js";

const PERMISSION_BITS = 0o777;

function withRoot(body: (root: string) => void): void {
  const root = mkdtempSync(join(tmpdir(), "libreoffice-pool-"));
  try {
    body(root);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
}

describe("the LibreOffice pool's slot files", () => {
  it("writes one read-only slot per process in a directory runs can list but not write", () => {
    withRoot((root) => {
      const directory = prepareLibreOfficeSlots(root, 2);
      expect(readdirSync(directory).sort()).toEqual([
        `${LIBREOFFICE_SLOT_PREFIX}1`,
        `${LIBREOFFICE_SLOT_PREFIX}2`,
      ]);
      expect(statSync(directory).mode & PERMISSION_BITS).toBe(0o755);
      expect(statSync(join(directory, `${LIBREOFFICE_SLOT_PREFIX}1`)).mode & PERMISSION_BITS).toBe(0o444);
    });
  });

  it("replaces the slots a previous boot left, so a smaller pool really is smaller", () => {
    withRoot((root) => {
      const directory = prepareLibreOfficeSlots(root, 3);
      writeFileSync(join(directory, "stray"), "");
      prepareLibreOfficeSlots(root, 1);
      expect(readdirSync(directory)).toEqual([`${LIBREOFFICE_SLOT_PREFIX}1`]);
    });
  });

  it("names no pool for a runtime that prepared none", () => {
    withRoot((root) => {
      expect(existingLibreOfficeSlots(root)).toBeUndefined();
      prepareLibreOfficeSlots(root, 1);
      expect(existingLibreOfficeSlots(root)).toBe(libreOfficeSlotsPath(root));
    });
  });
});
