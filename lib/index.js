/**
 * dsh-asklens host plugin.
 *
 * Two actions only:
 *   ask       - ask AI about the selected text, with follow-up questions
 *   translate - translate the selected text into the configured language
 *
 * The plugin talks to a native Windows helper over newline-delimited JSON on
 * stdin/stdout. Model calls use DSH's own llm service; no API key is stored.
 */

import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { readFile, stat } from "node:fs/promises";
import { spawn } from "node:child_process";
import readline from "node:readline";
import {
  API_PREFIX,
  PLUGIN_NAME,
  buildHelperConfig,
  getDshHomeDir,
  getRuntimeDir,
  getScreenshotDir,
  loadSettings,
  saveSettings
} from "./defaults.js";
import { TRANSLATE_TARGET_IDS, TRANSLATE_TARGETS, buildSystemPrompt } from "./prompts.js";
import { createSessionSaver, followupMessages, listWorkspaces } from "./conversation.js";
import { ensureHelperExecutable, getRuntimeStatus } from "./runtime-builder.js";

export const name = PLUGIN_NAME;

const VERSION = "2.4.0";
const EFFORT_SPEED_ORDER = ["off", "none", "disabled", "minimal", "min", "low", "medium", "med", "normal", "high", "xhigh", "max"];
const EFFORT_PLACEHOLDERS = new Set(["auto", "automatic", "自动", "default", "默认"]);
const MODEL_CATALOG_TTL_MS = 15000;
const MAX_SCREENSHOT_BYTES = 64 * 1024 * 1024;
const IMAGE_ASK_QUESTION = "请识别这张截图中的内容并解释。";
const IMAGE_TRANSLATE_QUESTION = "请先提取这张截图中的文字，然后翻译。";

function cleanupOldScreenshots() {
  const dir = getScreenshotDir();
  const cutoff = Date.now() - 7 * 24 * 60 * 60 * 1000;
  try {
    for (const name of fs.readdirSync(dir)) {
      if (!name.toLowerCase().endsWith(".png")) continue;
      const file = path.join(dir, name);
      try {
        const info = fs.statSync(file);
        if (info.isFile() && info.mtimeMs < cutoff) fs.unlinkSync(file);
      } catch { /* an active capture or transient file */ }
    }
  } catch { /* directory may not exist yet */ }
}

function writeJson(res, status, data) {
  res.writeHead(status, {
    "content-type": "application/json; charset=utf-8",
    "cache-control": "private, no-store",
    "x-content-type-options": "nosniff"
  });
  res.end(JSON.stringify(data));
}

function readJsonBody(req, maxBytes = 65536) {
  return new Promise((resolve, reject) => {
    let settled = false;
    let tooLarge = false;
    let size = 0;
    const chunks = [];
    const finish = (fn, value) => {
      if (settled) return;
      settled = true;
      fn(value);
    };
    req.on("data", (chunk) => {
      size += chunk.length;
      if (tooLarge) {
        if (size > maxBytes * 16) req.destroy?.();
        return;
      }
      if (size > maxBytes) {
        tooLarge = true;
        chunks.length = 0;
        finish(reject, Object.assign(new Error("请求内容超过大小限制"), { status: 413 }));
        return;
      }
      chunks.push(chunk);
    });
    req.on("end", () => {
      if (settled || tooLarge) return;
      try {
        const raw = Buffer.concat(chunks).toString("utf8").trim();
        if (!raw) {
          finish(resolve, {});
          return;
        }
        const value = JSON.parse(raw);
        if (!value || typeof value !== "object" || Array.isArray(value)) {
          finish(reject, Object.assign(new Error("请求体必须是 JSON 对象"), { status: 400 }));
          return;
        }
        finish(resolve, value);
      } catch {
        finish(reject, Object.assign(new Error("无效的 JSON 请求体"), { status: 400 }));
      }
    });
    req.on("error", (error) => finish(reject, error));
  });
}

function normalizeHostname(hostname) {
  return String(hostname || "").toLowerCase().replace(/^\[|\]$/g, "");
}

function isLoopbackHost(hostname) {
  const host = normalizeHostname(hostname);
  return host === "127.0.0.1" || host === "localhost" || host === "::1";
}

function normalizePort(url) {
  return url.port || (url.protocol === "https:" ? "443" : "80");
}

function isValidSameOrigin(req) {
  if (req.method !== "POST") return true;
  const rawOrigin = req.headers?.origin;
  if (rawOrigin === undefined) return true;
  const origin = Array.isArray(rawOrigin) ? rawOrigin[0] : rawOrigin;
  if (typeof origin !== "string" || !origin.trim() || origin.trim().toLowerCase() === "null") return false;

  const rawHost = req.headers?.host;
  const host = Array.isArray(rawHost) ? rawHost[0] : rawHost;
  if (typeof host !== "string" || !host.trim() || /[/?#@\s]/.test(host.trim())) return false;

  try {
    const originUrl = new URL(origin.trim());
    if ((originUrl.protocol !== "http:" && originUrl.protocol !== "https:") ||
        originUrl.username || originUrl.password || originUrl.pathname !== "/" ||
        originUrl.search || originUrl.hash) return false;
    const hostUrl = new URL(`${originUrl.protocol}//${host.trim()}`);
    if (hostUrl.username || hostUrl.password || hostUrl.pathname !== "/" || hostUrl.search || hostUrl.hash) return false;
    if (normalizePort(originUrl) !== normalizePort(hostUrl)) return false;
    const originHost = normalizeHostname(originUrl.hostname);
    const requestHost = normalizeHostname(hostUrl.hostname);
    return originHost === requestHost || (isLoopbackHost(originHost) && isLoopbackHost(requestHost));
  } catch {
    return false;
  }
}

function filterEfforts(efforts) {
  if (!Array.isArray(efforts)) return [];
  const seen = new Set();
  const list = [];
  for (const item of efforts) {
    const rawId = typeof item === "string" ? item : item?.id;
    const id = typeof rawId === "string" ? rawId.trim() : "";
    const name = typeof item?.name === "string" ? item.name.trim().toLowerCase() : "";
    if (!id || EFFORT_PLACEHOLDERS.has(id.toLowerCase()) || EFFORT_PLACEHOLDERS.has(name)) continue;
    const key = id.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    list.push(id);
  }
  return list;
}

function pickFastestEffort(efforts) {
  const list = filterEfforts(efforts);
  let best = "";
  let bestRank = Number.POSITIVE_INFINITY;
  for (const id of list) {
    const rank = EFFORT_SPEED_ORDER.indexOf(id.toLowerCase());
    if (rank >= 0 && rank < bestRank) {
      best = id;
      bestRank = rank;
    }
  }
  return best || list[0] || "";
}

function selectReasoningEffort(info, configured, selection, overrideEffort) {
  if (!info || !info.reasoning) return "";
  const efforts = filterEfforts(info.reasoning.efforts);
  const match = (value) => {
    if (typeof value !== "string" || !value.trim()) return "";
    const lower = value.trim().toLowerCase();
    for (const id of efforts) {
      if (id.toLowerCase() === lower) return id;
    }
    return "";
  };
  const requested = match(overrideEffort);
  if (requested) return requested;
  const setting = typeof configured === "string" ? configured.trim().toLowerCase() : "";
  if (setting === "auto") {
    return pickFastestEffort(info.reasoning.efforts) || match(info.reasoning.defaultEffort) || efforts[0] || "";
  }
  if (setting && setting !== "inherit") {
    const chosen = match(setting);
    if (chosen) return chosen;
  }
  const inherited = match(selection?.reasoningEffort);
  if (inherited) return inherited;
  return match(info.reasoning.defaultEffort) || pickFastestEffort(info.reasoning.efforts) || efforts[0] || "";
}

function errorText(error) {
  if (!error) return "未知错误";
  if (typeof error === "string") return error;
  return String(error.message || error.failure?.message || "模型请求失败");
}

export function apply(ctx, options = {}) {
  let currentSettings = loadSettings();
  let llmRef = null;
  let defaultModelRef = null;
  let sessionServices = null;
  let attachmentsRef = null;
  let disposed = false;
  let modelCatalog = [];
  let modelCatalogAt = 0;
  let modelCatalogPromise = null;

  const activeRequests = new Map();
  const saveConversation = createSessionSaver();
  const screenshotAttachments = new Map();
  const customSpawnHelper = typeof options.spawnHelper === "function" ? options.spawnHelper : null;

  try {
    fs.mkdirSync(getScreenshotDir(), { recursive: true });
    cleanupOldScreenshots();
  } catch { /* the helper can retry directory creation when it saves a capture */ }

  function validateScreenshotPath(value) {
    if (typeof value !== "string" || !value.trim()) throw new Error("截图路径无效。");
    if (!path.isAbsolute(value.trim())) throw new Error("截图路径无效。");
    const root = path.resolve(getScreenshotDir());
    const resolved = path.resolve(value.trim());
    const relative = path.relative(root, resolved);
    if (!relative || relative.startsWith("..") || path.isAbsolute(relative)) throw new Error("截图路径无效。");
    if (!/\.png$/i.test(resolved)) throw new Error("截图格式不受支持。");
    return resolved;
  }

  function resolveScreenshotAttachment(value) {
    const imagePath = validateScreenshotPath(value);
    const existing = screenshotAttachments.get(imagePath);
    if (existing) return existing;
    const pending = (async () => {
      if (!attachmentsRef || typeof attachmentsRef.saveImage !== "function") {
        throw new Error("DSH 附件服务尚未就绪，暂时无法分析截图。");
      }
      const info = await stat(imagePath);
      if (!info.isFile() || info.size <= 0) throw new Error("截图文件不存在。");
      if (info.size > MAX_SCREENSHOT_BYTES) throw new Error("截图文件过大。");
      const data = await readFile(imagePath);
      if (data.length < 8 || data[0] !== 0x89 || data[1] !== 0x50 || data[2] !== 0x4e || data[3] !== 0x47 ||
          data[4] !== 0x0d || data[5] !== 0x0a || data[6] !== 0x1a || data[7] !== 0x0a) {
        throw new Error("截图文件格式无效。");
      }
      return attachmentsRef.saveImage({ data, mediaType: "image/png", name: path.basename(imagePath) });
    })();
    screenshotAttachments.set(imagePath, pending);
    pending.catch(() => {
      if (screenshotAttachments.get(imagePath) === pending) screenshotAttachments.delete(imagePath);
    });
    if (screenshotAttachments.size > 64) {
      const oldest = screenshotAttachments.keys().next().value;
      if (oldest && oldest !== imagePath) screenshotAttachments.delete(oldest);
    }
    return pending;
  }

  // -------------------------------------------------------------------------
  // Helper process
  // -------------------------------------------------------------------------
  let helperChild = null;
  let helperReady = false;
  let helperVersion = "";
  let helperError = "";
  let helperBuilding = false;
  let helperRestartCount = 0;
  let restartTimer = null;
  let startPromise = null;
  let generation = 0;
  let startingGeneration = 0;
  let helperExit = null;
  let stopping = null;
  let helperStopping = false;

  function sendToHelper(payload) {
    if (!helperChild?.stdin || helperChild.stdin.destroyed || !helperChild.stdin.writable) return false;
    try {
      helperChild.stdin.write(`${JSON.stringify(payload)}\n`, "utf8");
      return true;
    } catch {
      return false;
    }
  }

  function currentDefaultSelection() {
    try { return defaultModelRef?.currentSelection?.() || null; } catch { return null; }
  }

  function defaultModelSnapshot(models) {
    const selection = currentDefaultSelection();
    if (!selection?.provider || !selection?.model) return null;
    const list = Array.isArray(models) ? models : modelCatalog;
    const entry = list.find((item) => item.provider === selection.provider && item.model === selection.model);
    return {
      provider: selection.provider,
      providerName: entry?.providerName || selection.provider,
      model: selection.model,
      name: entry?.name || selection.model,
      reasoningEffort: typeof selection.reasoningEffort === "string" ? selection.reasoningEffort : ""
    };
  }

  function sendConfigNow() {
    return sendToHelper(buildHelperConfig(currentSettings, {
      models: modelCatalog,
      defaultModel: defaultModelSnapshot(modelCatalog)
    }));
  }

  async function refreshModelCatalog(force = false) {
    if (!llmRef) {
      modelCatalog = [];
      modelCatalogAt = 0;
      return modelCatalog;
    }
    if (!force && modelCatalog.length > 0 && Date.now() - modelCatalogAt < MODEL_CATALOG_TTL_MS) {
      return modelCatalog;
    }
    if (modelCatalogPromise) return modelCatalogPromise;
    modelCatalogPromise = (async () => {
      let providers = [];
      try { providers = llmRef.listProviders?.() || []; } catch { /* treat as empty */ }
      const entries = [];
      for (const provider of providers) {
        if (!provider?.id) continue;
        let models = [];
        try { models = await llmRef.listModels(provider.id); } catch { continue; }
        if (!Array.isArray(models)) continue;
        for (const model of models) {
          if (!model?.id) continue;
          let info = null;
          if (typeof llmRef.resolveModelInfo === "function") {
            try { info = await llmRef.resolveModelInfo(provider.id, model.id); } catch { info = null; }
          }
          const modalities = Array.isArray(info?.inputModalities)
            ? info.inputModalities
            : Array.isArray(model.inputModalities) ? model.inputModalities : [];
          const rawEfforts = Array.isArray(info?.reasoning?.efforts) ? info.reasoning.efforts : [];
          const effortIds = filterEfforts(rawEfforts);
          const efforts = effortIds.map((id) => {
            let name = id;
            for (const item of rawEfforts) {
              const itemId = typeof item === "string" ? item : item?.id;
              if (typeof itemId === "string" && itemId.toLowerCase() === id.toLowerCase()) {
                if (typeof item?.name === "string" && item.name.trim()) name = item.name.trim();
                break;
              }
            }
            return { id, name };
          });
          entries.push({
            provider: provider.id,
            providerName: typeof provider.name === "string" && provider.name.trim() ? provider.name.trim() : provider.id,
            model: model.id,
            name: typeof model.name === "string" && model.name.trim() ? model.name.trim() : model.id,
            inputModalities: [...modalities],
            efforts,
            defaultEffort: typeof info?.reasoning?.defaultEffort === "string" ? info.reasoning.defaultEffort.trim() : ""
          });
        }
      }
      modelCatalog = entries;
      modelCatalogAt = Date.now();
      return modelCatalog;
    })().catch(() => {
      modelCatalogAt = Date.now();
      return modelCatalog;
    }).finally(() => {
      modelCatalogPromise = null;
    });
    return modelCatalogPromise;
  }

  function pushConfigToHelper() {
    const sent = sendConfigNow();
    void refreshModelCatalog().then(() => {
      if (helperReady) sendConfigNow();
    });
    return sent;
  }

  function abortRequest(requestId) {
    const controller = activeRequests.get(requestId);
    if (!controller) return;
    activeRequests.delete(requestId);
    try { controller.abort(); } catch { /* ignore */ }
  }

  function abortAllRequests() {
    for (const requestId of [...activeRequests.keys()]) abortRequest(requestId);
  }

  function stopHelper() {
    generation++;
    if (restartTimer) {
      clearTimeout(restartTimer);
      restartTimer = null;
    }
    abortAllRequests();
    const child = helperChild;
    helperChild = null;
    helperReady = false;
    if (!child) return;
    helperStopping = true;
    const exited = helperExit;
    stopping = exited;
    helperExit = null;
    const killTimer = setTimeout(() => {
      try { if (!child.killed) child.kill(); } catch { /* ignore */ }
    }, 600);
    killTimer.unref?.();
    if (exited) {
      exited.then(() => {
        clearTimeout(killTimer);
        if (stopping === exited) stopping = null;
        helperStopping = false;
      });
    } else {
      helperStopping = false;
    }
    try {
      if (child.stdin && !child.stdin.destroyed && child.stdin.writable) {
        child.stdin.write(`${JSON.stringify({ type: "shutdown" })}\n`, "utf8");
        child.stdin.end();
      }
    } catch { /* ignore */ }
  }

  async function ensureHelperRunning({ restart = false, forceRebuild = false } = {}) {
    if (disposed) return false;
    if (process.platform !== "win32" && !customSpawnHelper) return false;
    while (startPromise) {
      if (!restart && !forceRebuild && startingGeneration === generation) return startPromise;
      await startPromise;
      if (disposed) return false;
    }
    if (restart || forceRebuild) stopHelper();
    if (helperChild && !helperChild.killed) return helperReady;

    const expectedGeneration = generation;
    startingGeneration = generation;
    const pending = (async () => {
      try {
        await stopping;
        if (disposed || expectedGeneration !== generation) return false;
        helperError = "";

        let child;
        if (customSpawnHelper) {
          child = await customSpawnHelper({ forceRebuild });
        } else {
          helperBuilding = true;
          const { exePath } = await ensureHelperExecutable({ force: forceRebuild });
          helperBuilding = false;
          if (disposed || expectedGeneration !== generation) return false;
          const instanceKey = crypto.createHash("sha256").update(getDshHomeDir()).digest("hex").slice(0, 12);
          child = spawn(exePath, ["--parent-pid", String(process.pid), "--instance-key", instanceKey], {
            cwd: getRuntimeDir(),
            stdio: ["pipe", "pipe", "pipe"],
            windowsHide: true
          });
        }

        helperChild = child;
        helperReady = false;
        let resolveReady;
        let resolveExit;
        const ready = new Promise((resolve) => { resolveReady = resolve; });
        helperExit = new Promise((resolve) => { resolveExit = resolve; });
        let readyAt = 0;
        const readyTimer = setTimeout(() => {
          if (helperChild === child) {
            helperError = "划词助手启动后未就绪，请在设置中重启监听。";
            try { child.kill(); } catch { /* ignore */ }
          }
          resolveReady(false);
        }, 15000);
        readyTimer.unref?.();

        let rl = null;
        if (child.stdout) {
          rl = readline.createInterface({ input: child.stdout, crlfDelay: Infinity });
          rl.on("line", (line) => {
            const trimmed = line.trim();
            if (!trimmed || helperChild !== child || disposed) return;
            try {
              const msg = JSON.parse(trimmed);
              if (msg?.type === "startupError") {
                helperError = msg.reason === "instance"
                  ? "已有一个划词助手在运行，请检查是否启动了多个 DSH 服务。"
                  : `划词助手无法初始化桌面监听（Windows 错误 ${msg.code}）。`;
                return;
              }
              if (msg?.type === "ready") {
                helperReady = true;
                helperVersion = typeof msg.version === "string" ? msg.version : "";
                readyAt = Date.now();
                clearTimeout(readyTimer);
                pushConfigToHelper();
                resolveReady(true);
                return;
              }
              void handleHelperMessage(msg);
            } catch {
              // Ignore non-JSON diagnostic lines.
            }
          });
        }

        if (child.stderr) child.stderr.on("data", () => { /* Drain without logging user data. */ });

        let finished = false;
        const onExit = (code) => {
          if (finished) return;
          finished = true;
          clearTimeout(readyTimer);
          resolveReady(false);
          resolveExit();
          if (rl) {
            try { rl.close(); } catch { /* ignore */ }
            rl = null;
          }
          const wasCurrent = helperChild === child;
          if (wasCurrent) {
            helperChild = null;
            helperExit = null;
            helperReady = false;
            abortAllRequests();
          }
          if (!disposed && wasCurrent) {
            if (readyAt && Date.now() - readyAt >= 30000) helperRestartCount = 0;
            if (!helperError) helperError = `划词助手异常退出（code ${code ?? "?"}）`;
            if (!helperStopping && helperRestartCount < 3) {
              helperRestartCount += 1;
              restartTimer = setTimeout(() => {
                restartTimer = null;
                void ensureHelperRunning();
              }, 1500 * helperRestartCount);
              restartTimer.unref?.();
            }
          }
        };
        child.once("exit", onExit);
        child.once("close", onExit);
        child.on("error", (error) => {
          if (helperChild === child) helperError = errorText(error);
          if (!child.pid) onExit(null);
        });
        child.stdin?.on("error", () => { /* EPIPE is asynchronous while shutting down. */ });

        if (disposed || expectedGeneration !== generation) {
          stopHelper();
          return false;
        }
        return await ready;
      } catch (error) {
        helperBuilding = false;
        helperError = errorText(error);
        return false;
      }
    })();

    startPromise = pending;
    try {
      return await pending;
    } finally {
      if (startPromise === pending) startPromise = null;
    }
  }

  function helperRuntime() {
    const build = getRuntimeStatus();
    return {
      ...build,
      pluginVersion: VERSION,
      helperVersion,
      supported: build.supported || Boolean(customSpawnHelper),
      helperRunning: Boolean(helperChild && !helperChild.killed),
      helperReady,
      helperPid: helperChild?.pid || null,
      helperBuilding,
      helperError
    };
  }

  async function announceSavedSession(sessionId) {
    try {
      const services = sessionServices;
      const sessionController = services?.get?.("sessionController") || services?.sessionController;
      if (!sessionController?.list) return;
      const snapshot = await sessionController.list({});
      const items = Array.isArray(snapshot?.items) ? snapshot.items : [];
      const summary = items.find((item) => item?.sessionId === sessionId);
      if (summary) ctx.emit("api-session/added", summary);
    } catch {
      // The session is already durable; a missed live-list notification only
      // means the sidebar picks it up on its next refresh/restart.
    }
  }

  async function handleHelperMessage(msg) {
    const type = typeof msg?.type === "string" ? msg.type : "";
    if (!type) return;

    if (type === "run") {
      void runSelectionRequest(msg);
      return;
    }
    if (type === "cancel") {
      if (typeof msg.requestId === "string") abortRequest(msg.requestId);
      return;
    }
    if (type === "workspaces") {
      let workspaces = [];
      try { workspaces = listWorkspaces(sessionServices); } catch { /* services not ready */ }
      sendToHelper({ type: "workspaces", requestId: msg.requestId, workspaces });
      return;
    }
    if (type === "updateSettings") {
      const requestId = typeof msg.requestId === "string" ? msg.requestId : "";
      try {
        const next = { ...currentSettings };
        if (typeof msg.translateTarget === "string") {
          const target = msg.translateTarget.trim().toLowerCase();
          if (!TRANSLATE_TARGET_IDS.includes(target)) throw new Error("不支持的翻译语言。");
          next.translateTarget = target;
        }
        if (typeof msg.modelProvider === "string" || typeof msg.model === "string") {
          next.modelProvider = typeof msg.modelProvider === "string" ? msg.modelProvider.trim() : "";
          next.model = typeof msg.model === "string" ? msg.model.trim() : "";
        }
        if (typeof msg.reasoningEffort === "string") {
          next.reasoningEffort = msg.reasoningEffort.trim();
        }
        currentSettings = saveSettings(next);
        pushConfigToHelper();
        if (requestId) {
          sendToHelper({
            type: "settingsSaved",
            requestId,
            translateTarget: currentSettings.translateTarget,
            modelProvider: currentSettings.modelProvider,
            model: currentSettings.model,
            reasoningEffort: currentSettings.reasoningEffort
          });
        }
      } catch (error) {
        if (requestId) sendToHelper({ type: "settingsError", requestId, message: errorText(error) });
      }
      return;
    }
    if (type === "saveConversation" && msg.confirmed === true) {
      const child = helperChild;
      const reply = (value) => {
        if (!disposed && child === helperChild) sendToHelper({ type: "saved", requestId: msg.requestId, ...value });
      };
      void (async () => {
        try {
          let payload = msg;
          if (typeof msg.imagePath === "string" && msg.imagePath.trim()) {
            const imageAttachment = await resolveScreenshotAttachment(msg.imagePath);
            payload = { ...msg, imageAttachment };
          }
          const id = await saveConversation(sessionServices, payload);
          reply({ id });
          void announceSavedSession(id);
        } catch (error) {
          reply({ error: errorText(error) });
        }
      })();
    }
  }

  async function findImageRoute(signal, skipProvider, skipModel) {
    let providers = [];
    try { providers = llmRef?.listProviders?.() || []; } catch { /* ignore */ }
    for (const item of providers) {
      if (!item?.id) continue;
      let models = [];
      try { models = await llmRef.listModels(item.id); } catch { continue; }
      if (!Array.isArray(models)) continue;
      for (const modelInfo of models) {
        if (!modelInfo?.id) continue;
        if (item.id === skipProvider && modelInfo.id === skipModel) continue;
        let info = null;
        if (typeof llmRef?.resolveModelInfo === "function") {
          try { info = await llmRef.resolveModelInfo(item.id, modelInfo.id, signal); } catch { info = null; }
        }
        const modalities = info?.inputModalities ?? modelInfo.inputModalities;
        if (Array.isArray(modalities) && modalities.includes("image")) {
          return { provider: item.id, model: modelInfo.id, info };
        }
      }
    }
    return null;
  }

  async function resolveRoute(requested, signal, options = {}) {
    const requireImage = options.requireImage === true;
    const selection = currentDefaultSelection();
    let provider = typeof requested?.provider === "string" ? requested.provider.trim() : "";
    let model = typeof requested?.model === "string" ? requested.model.trim() : "";
    let fromSettings = false;

    if (!provider || !model) {
      if (currentSettings.modelProvider && currentSettings.model) {
        provider = currentSettings.modelProvider;
        model = currentSettings.model;
        fromSettings = true;
      } else if (selection?.provider && selection?.model) {
        provider = selection.provider;
        model = selection.model;
      }
    }

    if (!provider || !model) {
      let providers = [];
      try { providers = llmRef?.listProviders?.() || []; } catch { /* ignore */ }
      for (const item of providers) {
        if (!item?.id) continue;
        try {
          const models = await llmRef.listModels(item.id);
          if (Array.isArray(models) && models.length && models[0]?.id) {
            provider = item.id;
            model = models[0].id;
            break;
          }
        } catch { /* try the next provider */ }
      }
    }

    if (!provider || !model) throw new Error("没有可用的模型，请先在 DSH 设置中配置模型。");

    const resolveModelInfo = async (providerId, modelId) => {
      if (typeof llmRef?.resolveModelInfo !== "function") return null;
      try { return await llmRef.resolveModelInfo(providerId, modelId, signal); } catch { return null; }
    };

    let info = await resolveModelInfo(provider, model);
    if (!info && fromSettings && selection?.provider && selection?.model &&
        (selection.provider !== provider || selection.model !== model)) {
      provider = selection.provider;
      model = selection.model;
      fromSettings = false;
      info = await resolveModelInfo(provider, model);
    }

    if (requireImage && info && Array.isArray(info.inputModalities) && !info.inputModalities.includes("image")) {
      const fallback = await findImageRoute(signal, provider, model);
      if (!fallback) throw new Error("当前没有可识别图片的模型，请在 DSH 设置中配置支持图片输入的模型。");
      provider = fallback.provider;
      model = fallback.model;
      info = fallback.info;
    }

    const reasoningEffort = selectReasoningEffort(
      info, currentSettings.reasoningEffort, selection, requested?.reasoningEffort);
    return { provider, model, ...(reasoningEffort ? { reasoningEffort } : {}) };
  }

  async function runSelectionRequest(request) {
    const requestId = typeof request?.requestId === "string" ? request.requestId : "";
    if (!requestId) return;
    const action = request.action === "translate" ? "translate" : request.action === "ask" ? "ask" : "";
    const rawText = typeof request.text === "string" ? request.text.trim() : "";
    const imagePath = typeof request.imagePath === "string" ? request.imagePath.trim() : "";
    if (!action || (!rawText && !imagePath)) {
      sendToHelper({ type: "error", requestId, message: "划词或截图请求无效。" });
      return;
    }
    if (!llmRef) {
      sendToHelper({ type: "error", requestId, message: "DSH 模型服务尚未就绪，请稍后再试。" });
      return;
    }

    const followup = typeof request.followup === "string" ? request.followup.trim() : "";
    if (followup && action !== "ask") {
      sendToHelper({ type: "error", requestId, message: "只有“问AI”支持继续提问。" });
      return;
    }

    const controller = new AbortController();
    if (activeRequests.size > 0) {
      for (const oldId of [...activeRequests.keys()]) abortRequest(oldId);
    }
    activeRequests.set(requestId, controller);

    try {
      const imageAttachment = imagePath ? await resolveScreenshotAttachment(imagePath) : null;
      if (controller.signal.aborted) return;
      const text = rawText || (action === "translate" ? IMAGE_TRANSLATE_QUESTION : IMAGE_ASK_QUESTION);
      const messages = followup
        ? followupMessages(Array.isArray(request.turns) ? request.turns : [], followup, imageAttachment)
        : [{
            role: "user",
            content: [
              { type: "text", text },
              ...(imageAttachment ? [{ type: "image", attachment: imageAttachment }] : [])
            ]
          }];
      const system = buildSystemPrompt(action, {
        translateTarget: currentSettings.translateTarget,
        followup: Boolean(followup),
        image: Boolean(imageAttachment)
      });
      const route = await resolveRoute(
        { provider: request.provider, model: request.model, reasoningEffort: request.reasoningEffort },
        controller.signal,
        { requireImage: Boolean(imageAttachment) }
      );
      if (controller.signal.aborted) return;
      sendToHelper({
        type: "route",
        requestId,
        provider: route.provider,
        model: route.model,
        reasoningEffort: route.reasoningEffort || ""
      });

      const callConfig = {
        provider: route.provider,
        model: route.model,
        ...(route.reasoningEffort ? { reasoningEffort: route.reasoningEffort } : {})
      };

      let stream;
      if (typeof llmRef.prepareCall === "function") {
        const prepared = await llmRef.prepareCall(callConfig, controller.signal);
        if (controller.signal.aborted) return;
        stream = prepared.stream({ ...prepared.config, messages, system, signal: controller.signal });
      } else {
        stream = llmRef.stream({ ...callConfig, messages, system, signal: controller.signal });
      }

      let hasText = false;
      for await (const chunk of stream) {
        if (controller.signal.aborted) return;
        if (!chunk || typeof chunk !== "object") continue;
        if (chunk.type === "text-delta" && typeof chunk.text === "string" && chunk.text.length > 0) {
          if (chunk.text.trim()) hasText = true;
          sendToHelper({ type: "delta", requestId, text: chunk.text });
        } else if (chunk.type === "finish") {
          if (controller.signal.aborted) return;
          const kind = chunk.reason?.kind;
          if (kind === "error") throw new Error(chunk.reason?.failure?.message || "模型请求失败。");
          if (kind === "aborted") return;
          if (kind === "max-tokens") throw new Error("已达到模型输出上限，可缩短选区后重试。");
          if (kind === "tool-calls") throw new Error("模型返回了工具调用，AskLens 只支持文本回复。");
          if (!hasText) throw new Error("模型没有返回正文，请稍后重试。");
          sendToHelper({ type: "done", requestId, provider: route.provider, model: route.model });
          return;
        }
      }
      if (!controller.signal.aborted) {
        if (hasText) sendToHelper({ type: "done", requestId, provider: route.provider, model: route.model });
        else sendToHelper({ type: "error", requestId, message: "模型连接在完成前结束，请稍后重试。" });
      }
    } catch (error) {
      if (controller.signal.aborted || activeRequests.get(requestId) !== controller) return;
      sendToHelper({ type: "error", requestId, message: errorText(error) });
    } finally {
      if (activeRequests.get(requestId) === controller) activeRequests.delete(requestId);
    }
  }

  // -------------------------------------------------------------------------
  // DSH services
  // -------------------------------------------------------------------------
  ctx.inject(["sessionPersistence", "workspaceRegistry"], (sctx) => {
    sessionServices = sctx;
    sctx.effect(() => () => { if (sessionServices === sctx) sessionServices = null; });
  });

  ctx.inject(["llm"], (lctx) => {
    llmRef = lctx.llm;
    lctx.effect(() => () => {
      if (llmRef === lctx.llm) {
        llmRef = null;
        modelCatalog = [];
        modelCatalogAt = 0;
      }
    });
    void refreshModelCatalog().then(() => {
      if (helperReady) sendConfigNow();
    });
  });

  ctx.inject(["agentDefaultModel"], (dctx) => {
    defaultModelRef = dctx.agentDefaultModel;
    dctx.effect(() => () => { if (defaultModelRef === dctx.agentDefaultModel) defaultModelRef = null; });
    void refreshModelCatalog().then(() => {
      if (helperReady) sendConfigNow();
    });
  });

  ctx.inject(["attachments"], (actx) => {
    attachmentsRef = actx.attachments;
    actx.effect(() => () => { if (attachmentsRef === actx.attachments) attachmentsRef = null; });
  });

  const onProcessExit = () => {
    disposed = true;
    stopHelper();
  };
  process.once("exit", onProcessExit);

  ctx.effect(() => {
    void ensureHelperRunning();
    return () => {
      disposed = true;
      process.removeListener("exit", onProcessExit);
      stopHelper();
    };
  }, "dsh-asklens: native helper lifecycle");

  // -------------------------------------------------------------------------
  // Settings API for the DSH web settings page
  // -------------------------------------------------------------------------
  ctx.inject(["webServer", "connection"], (wctx) => {
    const admitted = (verdict) =>
      !(verdict !== null && typeof verdict === "object" && "rejection" in verdict);

    let admitThroughProvider;
    wctx.inject(["connection.authentication"], (providerCtx) => {
      const conn = providerCtx.connection;
      if (typeof conn?.admit === "function") admitThroughProvider = (req) => admitted(conn.admit.call(conn, req));
    });

    const fence = (req) => {
      const conn = wctx.connection;
      if (typeof conn?.requestRejection === "function") {
        return conn.requestRejection.call(conn, req) === undefined;
      }
      if (admitThroughProvider !== undefined) return admitThroughProvider(req);
      if (typeof conn?.admit === "function") return admitted(conn.admit.call(conn, req));
      return false;
    };

    const state = async () => {
      const models = await refreshModelCatalog();
      return {
        ok: true,
        settings: currentSettings,
        targets: TRANSLATE_TARGETS,
        runtime: helperRuntime(),
        models,
        defaultModel: defaultModelSnapshot(models)
      };
    };

    const handleRoute = async (req, res) => {
      if (!fence(req) || !isValidSameOrigin(req)) {
        writeJson(res, 403, { ok: false, error: "Forbidden" });
        return;
      }
      const url = new URL(req.url || "/", "http://dsh.internal");
      const subPath = url.pathname.slice(API_PREFIX.length) || "/";

      try {
        if (req.method === "GET" && (subPath === "/" || subPath === "/state")) {
          writeJson(res, 200, await state());
          return;
        }
        if (req.method === "GET" && subPath === "/runtime") {
          writeJson(res, 200, { ok: true, runtime: helperRuntime() });
          return;
        }
        if (req.method === "POST" && subPath === "/settings") {
          const body = await readJsonBody(req);
          currentSettings = saveSettings({ ...currentSettings, ...body });
          pushConfigToHelper();
          writeJson(res, 200, await state());
          return;
        }
        if (req.method === "POST" && subPath === "/restart") {
          helperRestartCount = 0;
          const started = await ensureHelperRunning({ restart: true, forceRebuild: false });
          writeJson(res, started ? 200 : 503, {
            ok: started,
            runtime: helperRuntime(),
            ...(started ? {} : { error: helperError || "划词助手启动失败。" })
          });
          return;
        }
        writeJson(res, 404, { ok: false, error: "Not found" });
      } catch (error) {
        writeJson(res, error?.status === 413 ? 413 : 500, {
          ok: false,
          error: errorText(error)
        });
      }
    };

    wctx.effect(
      () => wctx.webServer.register({ kind: "prefix", path: API_PREFIX, handler: handleRoute }),
      "dsh-asklens: api routes"
    );
  });
}
