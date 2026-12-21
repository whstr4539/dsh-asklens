import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { execFile } from "node:child_process";
import { fileURLToPath } from "node:url";
import { getRuntimeDir } from "./defaults.js";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const BUILD_VERSION = "dsh-asklens-csc-1";
const PKG_ROOT = path.resolve(__dirname, "..");
const NATIVE_DIR = path.join(PKG_ROOT, "native");
const SOURCE_FILES = [
  "AnswerWindow", "DshSelect", "MarkdownRtf", "Models", "NativeMethods",
  "SelectionCapture", "SelectionToolbar", "SettingsDialog", "Theme", "ToolbarArt"
].map((name) => path.join(NATIVE_DIR, name + ".cs"));
const BUILD_INPUTS = [...SOURCE_FILES];

// Pass paths directly to csc so spaces, quotes and localized directory names
// do not need to survive a second shell's parsing.
export async function compileNative(output, extraArgs = []) {
  const framework = path.join(process.env.SystemRoot || "C:\\Windows", "Microsoft.NET", "Framework64", "v4.0.30319");
  const args = [
    "/nologo", "/target:winexe", "/platform:x64", "/optimize+", "/debug-", "/utf8output",
    "/codepage:65001", `/out:${path.resolve(output)}`,
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll",
    ...["WindowsBase.dll", "UIAutomationClient.dll", "UIAutomationTypes.dll"].map((name) => `/r:${path.join(framework, "WPF", name)}`),
    ...SOURCE_FILES, ...extraArgs
  ];
  await new Promise((resolve, reject) => {
    execFile(path.join(framework, "csc.exe"), args, { cwd: PKG_ROOT, windowsHide: true, timeout: 90000 }, (err, stdout, stderr) => {
      if (err) reject(new Error((stdout || stderr || err.message).trim()));
      else resolve();
    });
  });
}

export function getHelperExePath() {
  return path.join(getRuntimeDir(), "AskLensHelper.exe");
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

  return {
    platform: process.platform,
    supported: process.platform === "win32",
    runtimeDir,
    exePath,
    exeReady: exeExists,
    needsRebuild: !exeExists || !currentHash || builtHash !== currentHash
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
