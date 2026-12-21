import fs from "node:fs";
import { randomUUID } from "node:crypto";
import os from "node:os";
import path from "node:path";
import { TRANSLATE_TARGET_IDS } from "./prompts.js";

export const PLUGIN_ID = "dsh-asklens";
export const PLUGIN_NAME = "dsh-asklens";
export const API_PREFIX = "/dsh-asklens/api";
const LEGACY_RUNTIME_DIR_NAME = "dsh-select-qa";

// Values the native helper needs but the user does not configure.
export const MAX_CHARS = 8000;
export const MIN_CHARS = 1;
export const CLIPBOARD_FALLBACK = true;
export const DEFAULT_EXCLUDED_APPS = Object.freeze([
  "mstsc.exe",
  "vmware.exe",
  "VirtualBoxVM.exe",
  "SnippingTool.exe",
  "ScreenClippingHost.exe"
]);

export const DEFAULT_SETTINGS = Object.freeze({
  translateTarget: "zh",
  modelProvider: "",
  model: "",
  reasoningEffort: "inherit"
});

export function getDshHomeDir() {
  return process.env.DSH_HOME && process.env.DSH_HOME.trim()
    ? path.resolve(process.env.DSH_HOME.trim())
    : path.join(os.homedir(), ".dsh");
}

export function getRuntimeDir() {
  return path.join(getDshHomeDir(), "dsh-asklens");
}

function getLegacySettingsFilePath() {
  return path.join(getDshHomeDir(), LEGACY_RUNTIME_DIR_NAME, "settings.json");
}

export function getSettingsFilePath() {
  return path.join(getRuntimeDir(), "settings.json");
}

export function getScreenshotDir() {
  return path.join(getRuntimeDir(), "screenshots");
}

export function sanitizeSettings(input) {
  const src = input && typeof input === "object" && !Array.isArray(input) ? input : {};
  const target = typeof src.translateTarget === "string" && TRANSLATE_TARGET_IDS.includes(src.translateTarget)
    ? src.translateTarget
    : DEFAULT_SETTINGS.translateTarget;
  const modelProvider = typeof src.modelProvider === "string" ? src.modelProvider.trim() : "";
  const model = typeof src.model === "string" ? src.model.trim() : "";
  const hasModel = modelProvider.length > 0 && model.length > 0;
  const rawEffort = typeof src.reasoningEffort === "string" ? src.reasoningEffort.trim().toLowerCase() : "";
  let reasoningEffort = rawEffort || DEFAULT_SETTINGS.reasoningEffort;
  if (reasoningEffort !== "inherit" && reasoningEffort !== "auto" &&
      !/^[a-z0-9][a-z0-9._-]{0,31}$/.test(reasoningEffort)) {
    reasoningEffort = DEFAULT_SETTINGS.reasoningEffort;
  }
  return {
    translateTarget: target,
    modelProvider: hasModel ? modelProvider : "",
    model: hasModel ? model : "",
    reasoningEffort
  };
}

export function loadSettings() {
  // Keep existing users' settings when the package is renamed from the
  // legacy dsh-select-qa runtime directory.
  for (const file of [getSettingsFilePath(), getLegacySettingsFilePath()]) {
    try {
      if (!fs.existsSync(file)) continue;
      return sanitizeSettings(JSON.parse(fs.readFileSync(file, "utf8")));
    } catch {
      // Try the next location; a bad settings file must not break the plugin.
    }
  }
  return sanitizeSettings({});
}

export function saveSettings(next) {
  const settings = sanitizeSettings(next);
  const dir = getRuntimeDir();
  const file = getSettingsFilePath();
  const tmp = `${file}.${randomUUID()}.tmp`;
  try {
    fs.mkdirSync(dir, { recursive: true });
    fs.writeFileSync(tmp, JSON.stringify(settings, null, 2) + "\n", { encoding: "utf8", flag: "wx" });
    fs.renameSync(tmp, file);
    return settings;
  } catch (error) {
    try { fs.unlinkSync(tmp); } catch { /* keep the original write failure */ }
    throw new Error("保存设置失败，请检查 AskLens 数据目录的写入权限。", { cause: error });
  }
}

export function buildHelperConfig(settings, options = {}) {
  return {
    type: "config",
    translateTarget: settings.translateTarget,
    modelProvider: settings.modelProvider,
    model: settings.model,
    reasoningEffort: settings.reasoningEffort,
    models: Array.isArray(options.models) ? options.models : [],
    defaultModel: options.defaultModel || null,
    maxChars: MAX_CHARS,
    minChars: MIN_CHARS,
    clipboardFallback: CLIPBOARD_FALLBACK,
    excludedApps: [...DEFAULT_EXCLUDED_APPS],
    screenshotDir: getScreenshotDir()
  };
}
