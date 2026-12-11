import { describe, expect, it } from "bun:test";
import { mkdirSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createMemoryGaugeSampler, type MemorySources } from "./memory-gauges.js";
import type { GaugeOptions, Metrics } from "./metrics.js";

const PROC_STATUS = [
  "Name:\tbun",
  "VmPeak:\t 9000000 kB",
  "VmHWM:\t  204800 kB",
  "VmRSS:\t  102400 kB",
  "Threads:\t12",
  "",
].join("\n");

const MEMORY_STAT = ["anon 1000", "file 2000", "shmem 524288000", "shmem_thp 0", ""].join("\n");

function fixtureSources(withCgroup: boolean): MemorySources {
  const root = mkdtempSync(join(tmpdir(), "memory-gauges-"));
  const procStatusPath = join(root, "status");
  writeFileSync(procStatusPath, PROC_STATUS);
  const cgroupDir = join(root, "cgroup");
  mkdirSync(cgroupDir);
  if (withCgroup) {
    writeFileSync(join(cgroupDir, "memory.current"), "3221225472\n");
    writeFileSync(join(cgroupDir, "memory.peak"), "4294967296\n");
    writeFileSync(join(cgroupDir, "memory.stat"), MEMORY_STAT);
  }
  return { procStatusPath, cgroupDir };
}

type Recorded = { value: number; unit: string | undefined };

function recordingMetrics(): { gauges: Map<string, Recorded>; metrics: Metrics } {
  const gauges = new Map<string, Recorded>();
  return {
    gauges,
    metrics: {
      count: () => {},
      gauge: (name: string, value: number, options?: GaugeOptions) => {
        gauges.set(name, { value, unit: options?.unit });
      },
    },
  };
}

describe("createMemoryGaugeSampler", () => {
  it("emits the supervisor's and the container's memory in bytes", () => {
    const { gauges, metrics } = recordingMetrics();
    const unreadable: string[] = [];
    const sample = createMemoryGaugeSampler(fixtureSources(true), (path) => unreadable.push(path));
    sample(metrics);
    expect(Object.fromEntries(gauges)).toEqual({
      SupervisorRssBytes: { value: 102400 * 1024, unit: "Bytes" },
      SupervisorRssPeakBytes: { value: 204800 * 1024, unit: "Bytes" },
      ContainerMemoryBytes: { value: 3221225472, unit: "Bytes" },
      ContainerMemoryPeakBytes: { value: 4294967296, unit: "Bytes" },
      ContainerShmemBytes: { value: 524288000, unit: "Bytes" },
    });
    expect(unreadable).toEqual([]);
  });

  it("leaves out each missing cgroup file's gauge and reports each file once", () => {
    const sources = fixtureSources(false);
    const unreadable: string[] = [];
    const sample = createMemoryGaugeSampler(sources, (path) => unreadable.push(path));
    const first = recordingMetrics();
    sample(first.metrics);
    const second = recordingMetrics();
    sample(second.metrics);
    expect([...first.gauges.keys()]).toEqual(["SupervisorRssBytes", "SupervisorRssPeakBytes"]);
    expect([...second.gauges.keys()]).toEqual(["SupervisorRssBytes", "SupervisorRssPeakBytes"]);
    expect(unreadable).toEqual([
      join(sources.cgroupDir, "memory.current"),
      join(sources.cgroupDir, "memory.peak"),
      join(sources.cgroupDir, "memory.stat"),
    ]);
  });

  it("treats a file without the expected line as unreadable", () => {
    const sources = fixtureSources(true);
    writeFileSync(join(sources.cgroupDir, "memory.stat"), "anon 1000\n");
    const { gauges, metrics } = recordingMetrics();
    const unreadable: string[] = [];
    createMemoryGaugeSampler(sources, (path) => unreadable.push(path))(metrics);
    expect(gauges.has("ContainerShmemBytes")).toBe(false);
    expect(gauges.has("ContainerMemoryBytes")).toBe(true);
    expect(unreadable).toEqual([join(sources.cgroupDir, "memory.stat")]);
  });
});
