import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { execFile } from "node:child_process";
import { fileURLToPath } from "node:url";
import { getRuntimeDir } from "./defaults.js";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const BUILD_VERSION = "dsh-asklens-csc-2";
const PKG_ROOT = path.resolve(__dirname, "..");
const NATIVE_DIR = path.join(PKG_ROOT, "native");
const SOURCE_FILES = [
  "AnswerView", "AnswerWindow", "DshSelect", "MarkdownRtf", "Models", "NativeMethods",
  "ReasoningSpeedSlider", "SelectionCapture", "SelectionToolbar", "SettingsDialog",
  "Theme", "ToolbarArt", "Transcript"
].map((name) => path.join(NATIVE_DIR, name + ".cs"));
const WEBVIEW2_DIR = path.join(NATIVE_DIR, "webview2");
const RENDERER_DIR = path.join(NATIVE_DIR, "renderer");
const WEBVIEW2_REFS = [
  "Microsoft.Web.WebView2.Core.dll",
  "Microsoft.Web.WebView2.WinForms.dll"
];
const WEBVIEW2_RUNTIME_FILES = [
  ...WEBVIEW2_REFS,
  "WebView2Loader.dll"
];

function listFiles(dir) {
  if (!fs.existsSync(dir)) return [];
  const result = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) result.push(...listFiles(full));
    else if (entry.isFile()) result.push(full);
  }
  return result;
}

const BUILD_INPUTS = [
  ...SOURCE_FILES,
  ...listFiles(WEBVIEW2_DIR),
  ...listFiles(RENDERER_DIR)
];

// Pass paths directly to csc so spaces, quotes and localized directory names
// do not need to survive a second shell's parsing.
export async function compileNative(output, extraArgs = []) {
  const framework = path.join(process.env.SystemRoot || "C:\\Windows", "Microsoft.NET", "Framework64", "v4.0.30319");
  // csc treats /r:path with spaces as several references. Keep the managed
  // WebView2 references in a short, space-free directory; the source paths
  // themselves are separate argv entries and compile fine with spaces.
  const refDir = fs.mkdtempSync(path.join(os.tmpdir(), "asklens-wv2refs-"));
  for (const name of WEBVIEW2_REFS) fs.copyFileSync(path.join(WEBVIEW2_DIR, name), path.join(refDir, name));
  const args = [
    "/nologo", "/target:winexe", "/platform:x64", "/optimize+", "/debug-", "/utf8output",
    "/codepage:65001", `/out:${path.resolve(output)}`,
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll",
    ...["WindowsBase.dll", "UIAutomationClient.dll", "UIAutomationTypes.dll"].map((name) => `/r:${path.join(framework, "WPF", name)}`),
    ...WEBVIEW2_REFS.map((name) => `/r:${path.join(refDir, name)}`),
    ...SOURCE_FILES, ...extraArgs
  ];
  try {
    await new Promise((resolve, reject) => {
      execFile(path.join(framework, "csc.exe"), args, { cwd: PKG_ROOT, windowsHide: true, timeout: 90000 }, (err, stdout, stderr) => {
        if (err) reject(new Error((stdout || stderr || err.message).trim()));
        else resolve();
      });
    });
  } finally {
    try { fs.rmSync(refDir, { recursive: true, force: true }); } catch { }
  }
}

export function getHelperExePath() {
  return path.join(getRuntimeDir(), "AskLensHelper.exe");
}

function copyIfChanged(source, destination) {
  fs.mkdirSync(path.dirname(destination), { recursive: true });
  if (fs.existsSync(destination)) {
    try {
      if (fs.readFileSync(source).equals(fs.readFileSync(destination))) return false;
    } catch { /* a locked or unreadable destination is replaced below */ }
  }
  const temp = `${destination}.${process.pid}.${Date.now()}.tmp`;
  try {
    fs.copyFileSync(source, temp);
    fs.renameSync(temp, destination);
  } finally {
    try { if (fs.existsSync(temp)) fs.unlinkSync(temp); } catch { }
  }
  return true;
}

/**
 * Copies the WebView2 loader/managed assemblies next to the executable and
 * the local HTML/KaTeX assets into the renderer directory. Tests use the same
 * function when they build the helper into a private temporary directory.
 */
export function copyNativeRuntimeFiles(destinationDir) {
  fs.mkdirSync(destinationDir, { recursive: true });
  for (const name of WEBVIEW2_RUNTIME_FILES) {
    const source = path.join(WEBVIEW2_DIR, name);
    if (!fs.existsSync(source)) throw new Error(`Missing WebView2 runtime file: ${source}`);
    copyIfChanged(source, path.join(destinationDir, name));
  }
  for (const source of listFiles(WEBVIEW2_DIR)) {
    if (!WEBVIEW2_RUNTIME_FILES.includes(path.basename(source))) {
      copyIfChanged(source, path.join(destinationDir, path.basename(source)));
    }
  }
  const rendererDest = path.join(destinationDir, "renderer");
  for (const source of listFiles(RENDERER_DIR)) {
    const relative = path.relative(RENDERER_DIR, source);
    copyIfChanged(source, path.join(rendererDest, relative));
  }
}

let cachedFingerprint;

export function getSourceFingerprint() {
  const stamps = [];
  for (const file of BUILD_INPUTS) {
    const stat = fs.statSync(file, { bigint: true, throwIfNoEntry: false });
    if (!stat) return "";
    stamps.push(`${stat.size}/${stat.mtimeNs}/${stat.ctimeNs}`);
  }
  const stamp = stamps.join("|");
  if (cachedFingerprint?.stamp === stamp) return cachedFingerprint.value;
  const hash = crypto.createHash("sha256");
  hash.update(BUILD_VERSION);
  for (const file of BUILD_INPUTS) {
    hash.update(path.basename(file));
    hash.update(fs.readFileSync(file));
  }
  const value = hash.digest("hex").slice(0, 16);
  cachedFingerprint = { stamp, value };
  return value;
}

export function getRuntimeStatus() {
  const runtimeDir = getRuntimeDir();
  const exePath = getHelperExePath();
  const metaPath = path.join(runtimeDir, "build-meta.json");

  let builtHash = "";
  try {
    if (fs.existsSync(metaPath)) {
      builtHash = JSON.parse(fs.readFileSync(metaPath, "utf8")).sourceHash || "";
    }
  } catch {
    builtHash = "";
  }

  const currentHash = getSourceFingerprint();
  const exeExists = fs.existsSync(exePath);
  const requiredRuntimeFiles = [
    ...WEBVIEW2_RUNTIME_FILES,
    "renderer/answer.html",
    "renderer/answer.css",
    "renderer/answer.js",
    "renderer/vendor/markdown-it.min.js",
    "renderer/vendor/katex/katex.min.js",
    "renderer/vendor/katex/katex.min.css"
  ];
  const assetsReady = requiredRuntimeFiles.every((relative) => fs.existsSync(path.join(runtimeDir, relative)));

  return {
    platform: process.platform,
    supported: process.platform === "win32",
    runtimeDir,
    exePath,
    exeReady: exeExists,
    assetsReady,
    needsRebuild: !exeExists || !assetsReady || !currentHash || builtHash !== currentHash
  };
}

let inflightBuild = null;
let buildSeq = 0;

export async function ensureHelperExecutable({ force = false } = {}) {
  if (process.platform !== "win32") {
    throw new Error("AskLens 的原生助手目前只支持 Windows。");
  }
  const missing = BUILD_INPUTS.find((file) => !fs.existsSync(file));
  if (missing) {
    throw new Error(`Missing native build input: ${missing}`);
  }

  while (inflightBuild) {
    if (!force) return inflightBuild;
    try {
      await inflightBuild;
    } catch {
      // proceed with forced rebuild if prior build failed
    }
  }

  const status = getRuntimeStatus();
  if (!force && status.exeReady && !status.needsRebuild) {
    return { rebuilt: false, exePath: status.exePath };
  }

  const buildPromise = (async () => {
    const runtimeDir = getRuntimeDir();
    fs.mkdirSync(runtimeDir, { recursive: true });

    const exePath = getHelperExePath();
    buildSeq += 1;
    const tmpExePath = path.join(runtimeDir, `AskLensHelper.${process.pid}.${buildSeq}.new.exe`);

    const sourceHash = getSourceFingerprint();
    try {
      await compileNative(tmpExePath);

      // Clean up any stale rotated executables from earlier live upgrades
      try {
        for (const f of fs.readdirSync(runtimeDir)) {
          if (/^AskLensHelper\.old\..*\.exe$/i.test(f)) {
            try { fs.unlinkSync(path.join(runtimeDir, f)); } catch {}
          }
        }
      } catch {}

      try {
        fs.renameSync(tmpExePath, exePath);
      } catch (err) {
        if (!fs.existsSync(exePath)) throw err;
        const oldExe = path.join(runtimeDir, `AskLensHelper.old.${process.pid}.${buildSeq}.exe`);
        fs.renameSync(exePath, oldExe);
        try {
          fs.renameSync(tmpExePath, exePath);
        } catch (replaceError) {
          if (!fs.existsSync(exePath)) fs.renameSync(oldExe, exePath);
          throw replaceError;
        }
      }

      copyNativeRuntimeFiles(runtimeDir);
      const meta = { sourceHash, builtAt: new Date().toISOString() };
      fs.writeFileSync(path.join(runtimeDir, "build-meta.json"), JSON.stringify(meta, null, 2) + "\n", "utf8");
      return { rebuilt: true, exePath };
    } finally {
      try {
        if (fs.existsSync(tmpExePath)) fs.unlinkSync(tmpExePath);
      } catch {}
    }
  })();

  inflightBuild = buildPromise;
  try {
    return await buildPromise;
  } finally {
    if (inflightBuild === buildPromise) inflightBuild = null;
  }
}
