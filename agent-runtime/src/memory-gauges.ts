import { readFileSync } from "node:fs";
import { join } from "node:path";
import type { Metrics } from "./metrics.js";

export type MemorySources = { procStatusPath: string; cgroupDir: string };

// Inside the container's cgroup namespace (the cgroup v2 default), the container's own cgroup is
// the root of /sys/fs/cgroup.
export const DEFAULT_MEMORY_SOURCES: MemorySources = {
  procStatusPath: "/proc/self/status",
  cgroupDir: "/sys/fs/cgroup",
};

const BYTES_PER_KIB = 1024;

type MemoryGauge = { name: string; path: string; parse: (text: string) => number | undefined };

function matchedNumber(text: string, pattern: RegExp): number | undefined {
  const digits = pattern.exec(text)?.[1];
  return digits === undefined ? undefined : Number(digits);
}

function statusKib(key: string): (text: string) => number | undefined {
  const pattern = new RegExp(`^${key}:\\s+(\\d+) kB$`, "m");
  return (text) => {
    const kib = matchedNumber(text, pattern);
    return kib === undefined ? undefined : kib * BYTES_PER_KIB;
  };
}

const wholeFile = (text: string): number | undefined => matchedNumber(text, /^(\d+)\n?$/);

const statLine =
  (key: string) =>
  (text: string): number | undefined =>
    matchedNumber(text, new RegExp(`^${key} (\\d+)$`, "m"));

// A source that cannot be read or parsed (a host without cgroup v2, a kernel without memory.peak)
// leaves its gauge out of the sample and is reported once, so a 60 s sampler cannot flood the log.
export function createMemoryGaugeSampler(
  sources: MemorySources,
  onUnreadable: (path: string, error: Error) => void,
): (metrics: Metrics) => void {
  const gauges: MemoryGauge[] = [
    { name: "SupervisorRssBytes", path: sources.procStatusPath, parse: statusKib("VmRSS") },
    { name: "SupervisorRssPeakBytes", path: sources.procStatusPath, parse: statusKib("VmHWM") },
    { name: "ContainerMemoryBytes", path: join(sources.cgroupDir, "memory.current"), parse: wholeFile },
    { name: "ContainerMemoryPeakBytes", path: join(sources.cgroupDir, "memory.peak"), parse: wholeFile },
    { name: "ContainerShmemBytes", path: join(sources.cgroupDir, "memory.stat"), parse: statLine("shmem") },
  ];
  const reported = new Set<string>();

  function report(path: string, error: Error): void {
    if (!reported.has(path)) {
      reported.add(path);
      onUnreadable(path, error);
    }
  }

  return (metrics) => {
    const texts = new Map<string, string | Error>();
    for (const gauge of gauges) {
      let text = texts.get(gauge.path);
      if (text === undefined) {
        try {
          text = readFileSync(gauge.path, "utf8");
        } catch (error) {
          text = error instanceof Error ? error : new Error(String(error));
        }
        texts.set(gauge.path, text);
      }
      if (text instanceof Error) {
        report(gauge.path, text);
        continue;
      }
      const value = gauge.parse(text);
      if (value === undefined) {
        report(gauge.path, new Error(`${gauge.name} has no value in this file`));
        continue;
      }
      metrics.gauge(gauge.name, value, { unit: "Bytes" });
    }
  };
}
