// What every live anthropic-mode run test sets up before it spawns a run: a scratch tree the pool
// uid may write, the scripted Anthropic stub behind the key holder on its fixed loopback port, and
// the env the spawner hands the run child. Zero model cost. `close` stops both servers and removes
// what the run's uid left behind.
import { execFileSync } from "node:child_process";
import { mkdirSync, mkdtempSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { startAnthropicProxyServer } from "../anthropic-proxy.js";
import { UID_POOL_BASE } from "../config.js";
import type { Logger } from "../logger.js";
import { buildProviderSubprocessEnv, LOOPBACK_HOST, LOOPBACK_PORT } from "../model-provider.js";
import { removeRunResidue } from "../run-files-test-helpers.js";
import { claimRetainedRoot, retainedRootsUnder } from "../workspace-layout.js";
import { type ScriptedStub, type ScriptedStubScript, startScriptedAnthropicStub } from "./anthropic-stub.js";

export type LiveRun = {
  scratch: string;
  workspaceRoot: string;
  tmpRoot: string;
  stub: ScriptedStub;
  subprocessEnv: Record<string, string>;
  close(): Promise<void>;
};

export async function startLiveRun(input: {
  name: string;
  apiKey: string;
  model: string;
  script: ScriptedStubScript;
  proxyLogger: Logger;
}): Promise<LiveRun> {
  // A dedicated pool uid, as in deployment: the spawner kills every straggler of the run's uid once
  // the child exits, so the test process must never share it.
  const scratch = mkdtempSync(join(tmpdir(), `${input.name}-`));
  const workspaceRoot = join(scratch, "workspaces");
  const tmpRoot = join(scratch, "tmp");
  mkdirSync(workspaceRoot);
  mkdirSync(tmpRoot);
  execFileSync("chmod", ["1777", scratch, workspaceRoot, tmpRoot]);
  const stub = await startScriptedAnthropicStub(input.script);
  const proxy = await startAnthropicProxyServer({
    apiKey: input.apiKey,
    upstreamUrl: stub.baseUrl,
    host: LOOPBACK_HOST,
    port: LOOPBACK_PORT,
    logger: input.proxyLogger,
  }).catch(async (error: unknown) => {
    await stub.close();
    throw error;
  });
  const close = async (): Promise<void> => {
    await proxy.close();
    await stub.close();
    await removeRunResidue({ scratch, workspaceRoot, tmpRoot, uid: UID_POOL_BASE });
  };
  try {
    for (const root of retainedRootsUnder(workspaceRoot)) {
      claimRetainedRoot(root.path, root.mode);
    }
  } catch (error) {
    await close();
    throw error;
  }
  // What loadServerConfig hands the spawner in deployment: the image env, the real key among it,
  // through the anthropic allowlist. HOME rides it because the pool uid has no passwd entry and the
  // SDK resolves a home directory at import.
  const subprocessEnv = buildProviderSubprocessEnv("anthropic", {
    PATH: process.env["PATH"],
    HOME: process.env["HOME"],
    NODE_PATH: process.env["NODE_PATH"],
    CLAUDE_CONFIG_DIR: process.env["CLAUDE_CONFIG_DIR"],
    ANTHROPIC_API_KEY: input.apiKey,
    ANTHROPIC_MODEL: input.model,
    ANTHROPIC_DEFAULT_HAIKU_MODEL: input.model,
    CLAUDE_CODE_DISABLE_AUTO_MEMORY: "1",
  });
  return { scratch, workspaceRoot, tmpRoot, stub, subprocessEnv, close };
}
