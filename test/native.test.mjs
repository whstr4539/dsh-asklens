import assert from "node:assert/strict";
import { execFile, spawn } from "node:child_process";
import { once } from "node:events";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { createInterface } from "node:readline";
import test from "node:test";
import { fileURLToPath, pathToFileURL } from "node:url";
import { promisify } from "node:util";
import { compileNative, copyNativeRuntimeFiles } from "../lib/runtime-builder.js";

test("native build cache tracks every C# source file", {
  skip: process.platform !== "win32", timeout: 100000
}, async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-build-"));
  const previousHome = process.env.DSH_HOME;
  try {
    // Keep this destination ASCII: Node's fs.cpSync fails silently when a
    // directory is copied to a non-ASCII destination on this Windows setup.
    const root = path.join(dir, "local plugin, v1");
    fs.mkdirSync(root);
    for (const entry of ["lib", "native", "package.json"]) {
      fs.cpSync(fileURLToPath(new URL("../" + entry, import.meta.url)), path.join(root, entry), { recursive: true });
    }
    process.env.DSH_HOME = path.join(dir, "home");
    const builder = await import(pathToFileURL(path.join(root, "lib/runtime-builder.js")));
    const first = await builder.ensureHelperExecutable();
    assert.equal(first.rebuilt, true);
    assert.equal((await builder.ensureHelperExecutable()).rebuilt, false);
    const files = fs.readdirSync(path.join(root, "native")).filter((file) => file.endsWith(".cs"));
    for (const file of files) {
      const source = path.join(root, "native", file);
      const before = fs.readFileSync(source);
      fs.appendFileSync(source, "\n");
      assert.equal(builder.getRuntimeStatus().needsRebuild, true, file);
      fs.writeFileSync(source, before);
      assert.equal(builder.getRuntimeStatus().needsRebuild, false, file);
    }
    fs.unlinkSync(path.join(root, "native/Models.cs"));
    assert.equal(builder.getRuntimeStatus().needsRebuild, true);
    await assert.rejects(builder.ensureHelperExecutable(), /Models\.cs/);
    assert.ok(fs.existsSync(first.exePath), "a failed rebuild preserves the existing executable");
  } finally {
    if (previousHome === undefined) delete process.env.DSH_HOME;
    else process.env.DSH_HOME = previousHome;
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test("native Windows helper", {
  skip: process.platform !== "win32", timeout: 60000
}, async (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-native-"));
  try {
    const exe = path.join(dir, "NativeChecks.exe");
    const checks = fileURLToPath(new URL("./NativeChecks.cs", import.meta.url));
    await compileNative(exe, ["/main:DshSelect.NativeChecks", checks]);
    copyNativeRuntimeFiles(dir);
    const run = (args, env = {}) => promisify(execFile)(exe, args, {
      windowsHide: true, timeout: 45000, env: { ...process.env, ...env }
    });
    await t.test("toolbar labels and the ask window follow-up composer", () =>
      run(["ui"], { DSH_ASK_LENS_DISABLE_WEBVIEW: "1" }));
    await t.test("WebView2 renders tables, formulas and transcript labels", () =>
      run(["web"], { DSH_ASK_LENS_DISABLE_WEBVIEW: "0" }));
    await t.test("Windows UI Automation reads selections and excludes carets and passwords", () => run(["selection"]));
    await t.test("helper process starts, accepts config and shuts down", async (t) => {
      const child = spawn(exe, ["pipe"], { windowsHide: true, timeout: 15000 });
      const closed = once(child, "close");
      let error = "";
      let ready = false;
      child.stderr.setEncoding("utf8").on("data", (chunk) => { error += chunk; });
      try {
        for await (const line of createInterface({ input: child.stdout })) {
          if (!line.trim()) continue;
          let frame;
          try { frame = JSON.parse(line); } catch { continue; }
          if (frame.type === "ready") {
            ready = true;
            child.stdin.write(JSON.stringify({
              type: "config", translateTarget: "zh", maxChars: 8000, minChars: 1,
              clipboardFallback: true, excludedApps: ["mstsc.exe"]
            }) + "\n");
            child.stdin.write(JSON.stringify({ type: "shutdown" }) + "\n");
          }
        }
        const [code] = await closed;
        if (code === 77) return t.skip("Cannot create an isolated helper desktop in this session.");
        assert.equal(code, 0, error || "helper exited with a non-zero code");
        assert.equal(ready, true, "helper announced readiness");
      } finally {
        if (child.exitCode === null && child.signalCode === null) child.kill();
        await closed;
      }
    });
    await t.test("Win32 clipboard round trip on a private window station", async (t) => {
      try {
        await run(["clipboard"]);
      } catch (error) {
        if (error.code !== 77) throw error;
        t.skip("This Windows session cannot create a fresh window station for an isolated clipboard.");
      }
    });
  } finally {
    try { fs.rmSync(dir, { recursive: true, force: true, maxRetries: 8, retryDelay: 150 }); } catch { /* WebView2 child processes may release files after the test exits */ }
  }
});

test("WebView2 reads the selected paragraph when keyboard focus stays on a button", {
  skip: process.platform !== "win32", timeout: 100000
}, async (t) => {
  const sdk = process.env.DSH_SELECT_WEBVIEW2_DIR || fileURLToPath(new URL("../native/webview2", import.meta.url));
  const names = ["Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll"];
  if (!sdk || !names.every((name) => fs.existsSync(path.join(sdk, name)))) {
    return t.skip("Optional WebView2 test SDK not installed");
  }
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-webview-"));
  try {
    const exe = path.join(dir, "WebSelectionChecks.exe");
    for (const name of names) fs.copyFileSync(path.join(sdk, name), path.join(dir, name));
    await compileNative(exe, ["/main:DshSelect.WebSelectionChecks",
      fileURLToPath(new URL("./WebSelectionChecks.cs", import.meta.url))]);
    copyNativeRuntimeFiles(dir);
    await promisify(execFile)(exe, [], { windowsHide: true, timeout: 15000 });
  } finally {
    try { fs.rmSync(dir, { recursive: true, force: true, maxRetries: 8, retryDelay: 150 }); } catch { /* WebView2 child processes may release files after the test exits */ }
  }
});
