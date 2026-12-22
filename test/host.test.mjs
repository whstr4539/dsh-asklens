import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import readline from "node:readline";
import { PassThrough } from "node:stream";
import test from "node:test";
import { sanitizeSettings, saveSettings, loadSettings } from "../lib/defaults.js";
import { TRANSLATE_TARGETS, buildSystemPrompt } from "../lib/prompts.js";
import { apply } from "../lib/index.js";

const TEST_PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=",
  "base64"
);

function writeTestScreenshot(dir, name = "shot-test.png") {
  const screenshotDir = path.join(dir, "dsh-asklens", "screenshots");
  fs.mkdirSync(screenshotDir, { recursive: true });
  const file = path.join(screenshotDir, name);
  fs.writeFileSync(file, TEST_PNG);
  return file;
}

function makeLlm(options = {}) {
  const state = {
    outputs: Array.isArray(options.outputs) ? [...options.outputs] : ["fixture answer"],
    index: 0,
    calls: [],
    selection: options.selection === undefined
      ? { provider: "fixture", model: "fixture-model", reasoningEffort: "high" }
      : options.selection,
    modelInfo: options.modelInfo === undefined
      ? { reasoning: { efforts: [{ id: "high", name: "High" }, { id: "off", name: "Off" }], defaultEffort: "high" } }
      : options.modelInfo
  };

  async function* stream(callOptions) {
    state.calls.push(callOptions);
    if (options.hold && state.index === 0) {
      await new Promise((resolve) => {
        if (callOptions.signal) callOptions.signal.addEventListener("abort", resolve, { once: true });
        else setTimeout(resolve, 20);
      });
      return;
    }
    const answer = state.outputs[Math.min(state.index++, state.outputs.length - 1)] || "";
    for (const piece of answer.match(/.{1,3}/g) || []) {
      if (callOptions.signal?.aborted) return;
      yield { type: "text-delta", index: 0, text: piece };
      await new Promise((resolve) => setImmediate(resolve));
    }
    if (callOptions.signal?.aborted) return;
    yield { type: "finish", reason: { kind: "stop" } };
  }

  const providers = options.providers || [{ id: "fixture", name: "Fixture" }];
  const modelsByProvider = options.modelsByProvider || {
    fixture: [{ provider: "fixture", id: "fixture-model", name: "Fixture" }]
  };
  const modelInfos = options.modelInfos || {};
  const llm = {
    listProviders() { return providers; },
    async listModels(provider) { return modelsByProvider[provider] || []; },
    async resolveModelInfo(provider, model) {
      return modelInfos[provider + "/" + model] || state.modelInfo;
    },
    stream
  };
  if (options.usePrepareCall) {
    llm.prepareCall = async (config, signal) => ({
      config: { ...config },
      stream: (callOptions) => stream({ ...callOptions, signal: signal || callOptions.signal })
    });
  }
  return { llm, state };
}

function createHelperPipe() {
  const child = new EventEmitter();
  child.pid = 4242;
  child.killed = false;
  child.stdin = new PassThrough();
  child.stdout = new PassThrough();
  child.stderr = new PassThrough();
  const hostMessages = [];
  const waiters = [];
  const reader = readline.createInterface({ input: child.stdin });
  reader.on("line", (line) => {
    if (!line.trim()) return;
    let message;
    try { message = JSON.parse(line); } catch { return; }
    hostMessages.push(message);
    for (let i = waiters.length - 1; i >= 0; i--) {
      if (waiters[i].predicate(message)) {
        const waiter = waiters.splice(i, 1)[0];
        clearTimeout(waiter.timer);
        waiter.resolve(message);
      }
    }
  });
  let exited = false;
  const exit = (code = 0) => {
    if (exited) return;
    exited = true;
    child.emit("exit", code);
  };
  child.kill = () => { child.killed = true; exit(0); };
  child.stdin.on("end", () => { child.kill(); });

  return {
    child,
    messages: hostMessages,
    send(message) { child.stdout.write(JSON.stringify(message) + "\n"); },
    waitFor(predicate, timeoutMs = 3000) {
      const existing = hostMessages.find(predicate);
      if (existing) return Promise.resolve(existing);
      return new Promise((resolve, reject) => {
        const timer = setTimeout(() => {
          const index = waiters.findIndex((waiter) => waiter.timer === timer);
          if (index >= 0) waiters.splice(index, 1);
          reject(new Error("Timed out waiting for helper message: " + JSON.stringify(hostMessages.slice(-6))));
        }, timeoutMs);
        waiters.push({ predicate, resolve, timer });
      });
    }
  };
}

function createContext({ llm, defaultModel, allowAuth, attachments, sessionServices = {} }) {
  const cleanups = [];
  let route = null;
  const auth = { allow: allowAuth === undefined ? true : allowAuth };
  const events = [];
  const eventWaiters = [];
  const effect = (fn) => {
    const cleanup = fn();
    if (typeof cleanup === "function") cleanups.push(cleanup);
    return () => {};
  };
  const emit = (name, payload) => {
    events.push({ name, payload });
    for (let i = eventWaiters.length - 1; i >= 0; i--) {
      const waiter = eventWaiters[i];
      if (waiter.name === name && waiter.predicate(payload)) {
        eventWaiters.splice(i, 1);
        clearTimeout(waiter.timer);
        waiter.resolve(payload);
      }
    }
  };
  const ctx = {
    ...sessionServices,
    effect,
    emit,
    inject(deps, callback) {
      if (deps.includes("webServer")) {
        const wctx = {
          webServer: {
            register(registration) {
              route = registration;
              return () => {};
            }
          },
          connection: {
            requestRejection() { return auth.allow ? undefined : { rejection: "unauthorized" }; }
          },
          inject(names, cb) {
            if (names.includes("connection.authentication")) {
              cb({ connection: { admit: () => (auth.allow ? {} : { rejection: "unauthorized" }) } });
            }
          },
          effect
        };
        callback(wctx);
      } else if (deps.includes("llm")) {
        callback({ llm, effect });
      } else if (deps.includes("agentDefaultModel")) {
        callback({ agentDefaultModel: defaultModel, effect });
      } else if (deps.includes("attachments")) {
        callback({ attachments, effect });
      } else if (deps.includes("sessionPersistence")) {
        callback(ctx);
      }
    }
  };
  return {
    ctx,
    auth,
    cleanups,
    events,
    waitForEvent(name, predicate = () => true, timeoutMs = 3000) {
      const existing = events.find((event) => event.name === name && predicate(event.payload));
      if (existing) return Promise.resolve(existing.payload);
      return new Promise((resolve, reject) => {
        const timer = setTimeout(() => {
          const index = eventWaiters.findIndex((waiter) => waiter.timer === timer);
          if (index >= 0) eventWaiters.splice(index, 1);
          reject(new Error("Timed out waiting for event: " + name));
        }, timeoutMs);
        eventWaiters.push({ name, predicate, resolve, timer });
      });
    },
    get route() { return route; },
    dispose() {
      for (const cleanup of cleanups.splice(0).reverse()) {
        try { cleanup(); } catch { /* ignore */ }
      }
    }
  };
}

async function setup(t, options = {}) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-test-"));
  const previousHome = process.env.DSH_HOME;
  process.env.DSH_HOME = dir;
  t.after(() => {
    if (previousHome === undefined) delete process.env.DSH_HOME;
    else process.env.DSH_HOME = previousHome;
    fs.rmSync(dir, { recursive: true, force: true, maxRetries: 4 });
  });

  const { llm, state } = makeLlm(options.llm || {});
  const attachmentsState = { saved: [] };
  const attachments = {
    async saveImage(input) {
      attachmentsState.saved.push(input);
      return {
        attachmentId: "sha256:" + "a".repeat(64),
        mediaType: input.mediaType,
        bytes: input.data.length,
        width: 1,
        height: 1,
        name: input.name || "screenshot.png"
      };
    }
  };
  const defaultModel = {
    currentSelection() {
      return options.defaultSelection === undefined
        ? state.selection
        : options.defaultSelection;
    }
  };
  const helper = createHelperPipe();
  const context = createContext({
    llm,
    defaultModel,
    attachments,
    allowAuth: options.allowAuth,
    sessionServices: options.sessionServices
  });
  t.after(() => {
    context.dispose();
    helper.child.kill();
  });
  if (options.beforeApply) options.beforeApply(dir);
  apply(context.ctx, {
    spawnHelper() {
      setImmediate(() => helper.send({ type: "ready", version: "2.4.0", pid: helper.child.pid }));
      return helper.child;
    }
  });
  const config = await helper.waitFor((message) =>
    message.type === "config" && Array.isArray(message.models) && message.models.length > 0);
  return { dir, helper, llmState: state, context, config, attachmentsState };
}

async function invokeRoute(context, method, subPath, body, headers = {}) {
  const req = new EventEmitter();
  req.method = method;
  req.url = "/dsh-asklens/api" + subPath;
  req.headers = headers;
  let status = 0;
  let text = "";
  const res = {
    writeHead(code) { status = code; },
    end(chunk) { text += chunk || ""; }
  };
  const pending = context.route.handler(req, res);
  if (body !== undefined) req.emit("data", Buffer.from(typeof body === "string" ? body : JSON.stringify(body), "utf8"));
  req.emit("end");
  await pending;
  return { status, data: JSON.parse(text) };
}

test("settings keep translation, model and reasoning values and reject unknown fields", () => {
  assert.deepEqual(sanitizeSettings({}), {
    translateTarget: "zh", modelProvider: "", model: "", reasoningEffort: "inherit"
  });
  assert.deepEqual(sanitizeSettings({
    translateTarget: "en",
    modelProvider: "fixture",
    model: "fixture-model",
    reasoningEffort: "HIGH",
    actions: { optimize: { enabled: true } }
  }), {
    translateTarget: "en", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "high"
  });
  assert.deepEqual(sanitizeSettings({ translateTarget: "klingon" }), {
    translateTarget: "zh", modelProvider: "", model: "", reasoningEffort: "inherit"
  });
  assert.deepEqual(sanitizeSettings({ modelProvider: "only-provider", model: "" }), {
    translateTarget: "zh", modelProvider: "", model: "", reasoningEffort: "inherit"
  });
  assert.deepEqual(sanitizeSettings({ reasoningEffort: "not valid!" }), {
    translateTarget: "zh", modelProvider: "", model: "", reasoningEffort: "inherit"
  });
  assert.deepEqual(sanitizeSettings(null), {
    translateTarget: "zh", modelProvider: "", model: "", reasoningEffort: "inherit"
  });
  assert.deepEqual(TRANSLATE_TARGETS.map((target) => target.id), ["zh", "auto", "en", "ja"]);
});

test("prompt builder covers ask, translate targets and follow-up", () => {
  const ask = buildSystemPrompt("ask", { translateTarget: "zh" });
  assert.match(ask, /直接回答/);
  const translateZh = buildSystemPrompt("translate", { translateTarget: "zh" });
  assert.match(translateZh, /简体中文/);
  const translateEn = buildSystemPrompt("translate", { translateTarget: "en" });
  assert.match(translateEn, /English/);
  const followup = buildSystemPrompt("ask", { translateTarget: "zh", followup: true });
  assert.match(followup, /继续回答/);
  const imageAsk = buildSystemPrompt("ask", { translateTarget: "zh", image: true });
  assert.match(imageAsk, /截图/);
  const imageFollowup = buildSystemPrompt("ask", { translateTarget: "zh", image: true, followup: true });
  assert.match(imageFollowup, /截图/);
  const imageTranslate = buildSystemPrompt("translate", { translateTarget: "zh", image: true });
  assert.match(imageTranslate, /OCR/);
});

test("host starts the helper, pushes settings, streams ask, follow-up and translate", async (t) => {
  const { helper, llmState, context } = await setup(t, {
    llm: { outputs: ["第一轮回答", "第二轮回答", "translated text"] }
  });

  const config = helper.messages.find((message) => message.type === "config" && Array.isArray(message.models) && message.models.length > 0);
  assert.equal(config.translateTarget, "zh");
  assert.equal(config.maxChars, 8000);
  assert.equal(config.clipboardFallback, true);
  assert.ok(config.excludedApps.includes("mstsc.exe"));
  assert.equal(typeof config.screenshotDir, "string");
  assert.match(config.screenshotDir, /screenshots$/);
  assert.equal(config.modelProvider, "");
  assert.equal(config.model, "");
  assert.equal(config.reasoningEffort, "inherit");
  assert.deepEqual(config.models[0].provider, "fixture");
  assert.deepEqual(config.models[0].model, "fixture-model");
  assert.equal(config.defaultModel.model, "fixture-model");
  assert.equal(config.defaultModel.reasoningEffort, "high");
  assert.equal(Object.hasOwn(config, "actions"), false);
  assert.equal(Object.hasOwn(config, "promptTemplates"), false);

  helper.send({ type: "run", requestId: "ask-1", action: "ask", text: "  hello world  " });
  const askDone = await helper.waitFor((message) => message.requestId === "ask-1" && message.type === "done");
  assert.equal(askDone.provider, "fixture");
  assert.equal(askDone.model, "fixture-model");
  const askText = helper.messages
    .filter((message) => message.requestId === "ask-1" && message.type === "delta")
    .map((message) => message.text)
    .join("");
  assert.equal(askText, "第一轮回答");

  const call = llmState.calls.at(-1);
  assert.equal(call.provider, "fixture");
  assert.equal(call.model, "fixture-model");
  assert.equal(call.reasoningEffort, "high");
  assert.equal(call.sessionId, undefined);
  assert.equal(call.messages.length, 1);
  assert.equal(call.messages[0].role, "user");
  assert.equal(call.messages[0].content[0].text, "hello world");
  assert.match(call.system, /直接回答/);

  helper.send({
    type: "run", requestId: "ask-2", action: "ask", text: "hello world",
    followup: "请举例", provider: "fixture", model: "fixture-model",
    turns: [{ question: "hello world", answer: "第一轮回答", provider: "fixture", model: "fixture-model" }]
  });
  await helper.waitFor((message) => message.requestId === "ask-2" && message.type === "done");
  const followCall = llmState.calls.at(-1);
  assert.equal(followCall.provider, "fixture");
  assert.equal(followCall.model, "fixture-model");
  assert.equal(followCall.messages.length, 3);
  assert.deepEqual(followCall.messages.map((m) => m.role), ["user", "assistant", "user"]);
  assert.equal(followCall.messages[2].content[0].text, "请举例");
  assert.match(followCall.system, /继续回答/);

  const saved = await invokeRoute(context, "POST", "/settings", { translateTarget: "en" });
  assert.equal(saved.status, 200);
  assert.equal(saved.data.settings.translateTarget, "en");
  const enConfig = await helper.waitFor((message) => message.type === "config" && message.translateTarget === "en");
  assert.equal(enConfig.translateTarget, "en");

  helper.send({ type: "run", requestId: "tr-1", action: "translate", text: "你好" });
  await helper.waitFor((message) => message.requestId === "tr-1" && message.type === "done");
  const translateCall = llmState.calls.at(-1);
  assert.match(translateCall.system, /English/);
  assert.equal(translateCall.messages[0].content[0].text, "你好");
  assert.equal(helper.messages.filter((message) => message.requestId === "tr-1" && message.type === "error").length, 0);
});

test("host settings API is fenced and same-origin protected", async (t) => {
  const { context, helper, dir } = await setup(t, { allowAuth: true });
  assert.equal(loadSettings().translateTarget, "zh");
  const state = await invokeRoute(context, "GET", "/state");
  assert.equal(state.status, 200);
  assert.equal(state.data.settings.translateTarget, "zh");
  assert.equal(state.data.targets.length, 4);
  assert.equal(state.data.runtime.supported, true);
  assert.equal(state.data.runtime.helperReady, true);
  assert.equal(state.data.models.length, 1);
  assert.equal(state.data.models[0].provider, "fixture");
  assert.equal(state.data.models[0].model, "fixture-model");
  assert.deepEqual(state.data.models[0].efforts.map((effort) => effort.id), ["high", "off"]);
  assert.equal(state.data.defaultModel.model, "fixture-model");
  assert.equal(state.data.defaultModel.reasoningEffort, "high");

  context.auth.allow = false;
  assert.equal((await invokeRoute(context, "POST", "/settings", { translateTarget: "en" })).status, 403);
  context.auth.allow = true;
  assert.equal((await invokeRoute(context, "POST", "/settings", { translateTarget: "en" }, {
    origin: "https://evil.example", host: "127.0.0.1:57585"
  })).status, 403);
  const changed = await invokeRoute(context, "POST", "/settings", { translateTarget: "en" });
  assert.equal(changed.status, 200);
  assert.equal(changed.data.settings.translateTarget, "en");
  await helper.waitFor((message) => message.type === "config" && message.translateTarget === "en");
  const stored = JSON.parse(fs.readFileSync(path.join(dir, "dsh-asklens", "settings.json"), "utf8"));
  assert.deepEqual(stored, {
    translateTarget: "en", modelProvider: "", model: "", reasoningEffort: "inherit"
  });

  helper.send({ type: "updateSettings", requestId: "gear-1", translateTarget: "ja" });
  const gearConfig = await helper.waitFor((message) => message.type === "config" && message.translateTarget === "ja");
  assert.equal(gearConfig.translateTarget, "ja");
  const savedAck = await helper.waitFor((message) => message.type === "settingsSaved" && message.requestId === "gear-1");
  assert.equal(savedAck.translateTarget, "ja");
  assert.equal(savedAck.reasoningEffort, "inherit");
  assert.deepEqual(JSON.parse(fs.readFileSync(path.join(dir, "dsh-asklens", "settings.json"), "utf8")), {
    translateTarget: "ja", modelProvider: "", model: "", reasoningEffort: "inherit"
  });

  helper.send({
    type: "updateSettings", requestId: "gear-model",
    modelProvider: "fixture", model: "fixture-model", reasoningEffort: "off"
  });
  const modelAck = await helper.waitFor((message) => message.type === "settingsSaved" && message.requestId === "gear-model");
  assert.equal(modelAck.translateTarget, "ja");
  assert.equal(modelAck.modelProvider, "fixture");
  assert.equal(modelAck.model, "fixture-model");
  assert.equal(modelAck.reasoningEffort, "off");
  const modelConfig = await helper.waitFor((message) =>
    message.type === "config" && message.modelProvider === "fixture" && message.reasoningEffort === "off");
  assert.equal(modelConfig.model, "fixture-model");
  assert.equal(modelConfig.translateTarget, "ja");
  assert.deepEqual(JSON.parse(fs.readFileSync(path.join(dir, "dsh-asklens", "settings.json"), "utf8")), {
    translateTarget: "ja", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "off"
  });

  helper.send({ type: "updateSettings", requestId: "gear-2", translateTarget: "klingon" });
  const rejected = await helper.waitFor((message) => message.type === "settingsError" && message.requestId === "gear-2");
  assert.match(rejected.message, /翻译语言/);
  assert.equal(helper.messages.some((message) => message.type === "config" && message.translateTarget === "klingon"), false);
});

test("helper workspace listing includes ungrouped and saves are routed to the host", async (t) => {
  const attached = [];
  const persisted = [];
  const created = [];
  let sessionController;
  const workspace = {
    id: "workspace-1",
    title: "测试工作区",
    path: process.cwd(),
    async attachSession(sessionId) { attached.push(sessionId); }
  };
  sessionController = {
    async list() {
      return {
        items: persisted.map((id) => ({
          sessionId: id,
          updatedAt: Date.now(),
          agentAvailable: false,
          running: false,
          blank: false,
          cwd: workspace.path,
          projections: { kind: "cached", values: { title: { ver: 1, seq: 7, val: "测试标题" } } }
        }))
      };
    }
  };
  const sessionServices = {
    workspaceRegistry: {
      list() { return [workspace]; },
      get(id) { return id === workspace.id ? workspace : undefined; }
    },
    sessionPersistence: {
      async create(header) {
        const record = { header, events: null };
        created.push(record);
        persisted.push(header.id);
        return {
          async append(events) { record.events = events; },
          async flush() {},
          async close() {}
        };
      }
    },
    get(name) {
      return name === "sessionController" ? sessionController : undefined;
    }
  };
  const { helper, context, dir, attachmentsState } = await setup(t, { sessionServices });

  helper.send({ type: "workspaces", requestId: "w-1" });
  const list = await helper.waitFor((message) => message.type === "workspaces" && message.requestId === "w-1");
  assert.deepEqual(list.workspaces.map((item) => item.id), ["workspace-1", "__ungrouped__"]);
  assert.equal(list.workspaces[1].path, "");

  helper.send({
    type: "saveConversation", confirmed: true, requestId: "s-1", saveId: "a".repeat(32),
    workspaceId: "workspace-1", title: "测试标题",
    turns: [{ question: "问题", answer: "回答", provider: "fixture", model: "fixture-model" }]
  });
  const saved = await helper.waitFor((message) => message.type === "saved" && message.requestId === "s-1");
  assert.equal(typeof saved.id, "string");
  assert.match(saved.id, /^session-[0-9a-f-]{36}$/);
  assert.deepEqual(attached, [saved.id]);
  const added = await context.waitForEvent("api-session/added", (summary) => summary.sessionId === saved.id);
  assert.equal(added.sessionId, saved.id);
  assert.equal(added.projections.values.title.val, "测试标题");

  helper.send({
    type: "saveConversation", confirmed: true, requestId: "s-2", saveId: "b".repeat(32),
    workspaceId: "__ungrouped__", title: "未分组标题",
    turns: [{ question: "问题2", answer: "回答2", provider: "fixture", model: "fixture-model" }]
  });
  const savedUngrouped = await helper.waitFor((message) => message.type === "saved" && message.requestId === "s-2");
  assert.match(savedUngrouped.id, /^session-[0-9a-f-]{36}$/);
  assert.deepEqual(attached, [saved.id]);
  const addedUngrouped = await context.waitForEvent("api-session/added", (summary) => summary.sessionId === savedUngrouped.id);
  assert.equal(addedUngrouped.sessionId, savedUngrouped.id);
  assert.equal(helper.messages.filter((message) => message.requestId === "s-2" && message.error).length, 0);

  const screenshot = writeTestScreenshot(dir);
  helper.send({
    type: "saveConversation", confirmed: true, requestId: "s-3", saveId: "d".repeat(32),
    workspaceId: "workspace-1", title: "截图标题", imagePath: screenshot,
    turns: [{ question: "请识别这张截图中的内容并解释。", answer: "图中是一张示例截图。", provider: "fixture", model: "fixture-model" }]
  });
  const savedImage = await helper.waitFor((message) => message.type === "saved" && message.requestId === "s-3");
  assert.match(savedImage.id, /^session-[0-9a-f-]{36}$/);
  assert.deepEqual(attached, [saved.id, savedImage.id]);
  const imageRecord = created.find((record) => record.header.id === savedImage.id);
  const imageMessage = imageRecord.events.find((event) => event.type === "user/message");
  assert.deepEqual(imageMessage.data.content.map((block) => block.type), ["text", "image"]);
  assert.equal(imageMessage.data.content[1].attachment.attachmentId, "sha256:" + "a".repeat(64));
  assert.equal(attachmentsState.saved.length, 1);
  const addedImage = await context.waitForEvent("api-session/added", (summary) => summary.sessionId === savedImage.id);
  assert.equal(addedImage.sessionId, savedImage.id);
});

test("screenshot requests reach the model with a durable image and keep it for follow-ups", async (t) => {
  const prompt = "请识别这张截图中的内容并解释。";
  const { helper, llmState, dir, attachmentsState } = await setup(t, {
    llm: {
      outputs: ["图中是一张示例截图", "标题是示例"],
      modelInfo: {
        reasoning: { efforts: [{ id: "high", name: "High" }, { id: "off", name: "Off" }], defaultEffort: "high" },
        inputModalities: ["text", "image"]
      }
    }
  });
  const screenshot = writeTestScreenshot(dir);

  helper.send({ type: "run", requestId: "img-1", action: "ask", text: prompt, imagePath: screenshot });
  await helper.waitFor((message) => message.requestId === "img-1" && message.type === "done");
  assert.equal(attachmentsState.saved.length, 1);
  assert.equal(attachmentsState.saved[0].mediaType, "image/png");
  const firstCall = llmState.calls.at(-1);
  assert.match(firstCall.system, /截图/);
  assert.equal(firstCall.messages.length, 1);
  assert.equal(firstCall.messages[0].role, "user");
  assert.deepEqual(firstCall.messages[0].content.map((block) => block.type), ["text", "image"]);
  assert.equal(firstCall.messages[0].content[0].text, prompt);
  assert.equal(firstCall.messages[0].content[1].attachment.attachmentId, "sha256:" + "a".repeat(64));

  helper.send({
    type: "run", requestId: "img-2", action: "ask", text: prompt, imagePath: screenshot, followup: "图片里的标题是什么？",
    turns: [{ question: prompt, answer: "图中是一张示例截图", provider: "fixture", model: "fixture-model" }]
  });
  await helper.waitFor((message) => message.requestId === "img-2" && message.type === "done");
  assert.equal(attachmentsState.saved.length, 1, "the image attachment is reused for follow-ups");
  const followCall = llmState.calls.at(-1);
  assert.match(followCall.system, /截图/);
  assert.deepEqual(followCall.messages.map((message) => message.role), ["user", "assistant", "user"]);
  assert.deepEqual(followCall.messages[0].content.map((block) => block.type), ["text", "image"]);
  assert.equal(followCall.messages[2].content[0].text, "图片里的标题是什么？");
});

test("screenshot requests fall back to an image-capable DSH model", async (t) => {
  const { helper, llmState, dir } = await setup(t, {
    defaultSelection: { provider: "textprov", model: "text-only", reasoningEffort: "high" },
    llm: {
      outputs: ["fallback image answer"],
      providers: [{ id: "textprov", name: "Text" }, { id: "visionprov", name: "Vision" }],
      modelsByProvider: {
        textprov: [{ provider: "textprov", id: "text-only", name: "Text only" }],
        visionprov: [{ provider: "visionprov", id: "vision-one", name: "Vision one", inputModalities: ["text", "image"] }]
      },
      modelInfos: {
        "textprov/text-only": {
          inputModalities: ["text"],
          reasoning: { efforts: [{ id: "high" }], defaultEffort: "high" }
        },
        "visionprov/vision-one": {
          inputModalities: ["text", "image"],
          reasoning: { efforts: [{ id: "off" }, { id: "high" }], defaultEffort: "high" }
        }
      }
    }
  });
  const screenshot = writeTestScreenshot(dir);
  helper.send({ type: "run", requestId: "img-fallback", action: "translate", text: "请翻译截图", imagePath: screenshot });
  const done = await helper.waitFor((message) => message.requestId === "img-fallback" && message.type === "done");
  assert.equal(done.provider, "visionprov");
  assert.equal(done.model, "vision-one");
  const call = llmState.calls.at(-1);
  assert.equal(call.provider, "visionprov");
  assert.equal(call.model, "vision-one");
  assert.match(call.system, /OCR/);
});

test("plugin model and reasoning overrides drive requests and screenshots use an image-capable fallback", async (t) => {
  const { helper, llmState, context, dir } = await setup(t, {
    llm: {
      outputs: ["one", "two", "three", "four", "image answer"],
      providers: [{ id: "fixture", name: "Fixture" }, { id: "alt", name: "Alternative" }],
      modelsByProvider: {
        fixture: [{ provider: "fixture", id: "fixture-model", name: "Fixture model" }],
        alt: [{ provider: "alt", id: "alt-model", name: "Alt model", inputModalities: ["text", "image"] }]
      },
      modelInfos: {
        "fixture/fixture-model": {
          inputModalities: ["text"],
          reasoning: { efforts: [{ id: "high", name: "High" }, { id: "off", name: "Off" }], defaultEffort: "high" }
        },
        "alt/alt-model": {
          inputModalities: ["text", "image"],
          reasoning: {
            efforts: [{ id: "high", name: "High" }, { id: "low", name: "Low" }, { id: "off", name: "Off" }],
            defaultEffort: "high"
          }
        }
      }
    }
  });

  const setSettings = async (patch) => {
    const result = await invokeRoute(context, "POST", "/settings", patch);
    assert.equal(result.status, 200);
    return result.data;
  };
  const runAsk = async (requestId) => {
    helper.send({ type: "run", requestId, action: "ask", text: "hello" });
    await helper.waitFor((message) => message.requestId === requestId && message.type === "done");
    return llmState.calls.at(-1);
  };

  let data = await setSettings({ modelProvider: "alt", model: "alt-model", reasoningEffort: "low" });
  assert.equal(data.settings.modelProvider, "alt");
  assert.equal(data.settings.model, "alt-model");
  await helper.waitFor((message) =>
    message.type === "config" && message.modelProvider === "alt" && message.reasoningEffort === "low");
  let call = await runAsk("model-1");
  assert.equal(call.provider, "alt");
  assert.equal(call.model, "alt-model");
  assert.equal(call.reasoningEffort, "low");

  await setSettings({ reasoningEffort: "auto" });
  await helper.waitFor((message) =>
    message.type === "config" && message.modelProvider === "alt" && message.reasoningEffort === "auto");
  call = await runAsk("model-2");
  assert.equal(call.reasoningEffort, "off");

  await setSettings({ reasoningEffort: "inherit" });
  await helper.waitFor((message) =>
    message.type === "config" && message.modelProvider === "alt" && message.reasoningEffort === "inherit");
  call = await runAsk("model-3");
  assert.equal(call.reasoningEffort, "high");

  await setSettings({ modelProvider: "", model: "", reasoningEffort: "inherit" });
  await helper.waitFor((message) =>
    message.type === "config" && message.modelProvider === "" && message.reasoningEffort === "inherit");
  call = await runAsk("model-4");
  assert.equal(call.provider, "fixture");
  assert.equal(call.model, "fixture-model");
  assert.equal(call.reasoningEffort, "high");

  await setSettings({ modelProvider: "fixture", model: "fixture-model", reasoningEffort: "low" });
  await helper.waitFor((message) =>
    message.type === "config" && message.modelProvider === "fixture" && message.reasoningEffort === "low");
  const screenshot = writeTestScreenshot(dir);
  helper.send({
    type: "run", requestId: "image-model", action: "ask",
    text: "请识别这张截图中的内容并解释。", imagePath: screenshot
  });
  const imageDone = await helper.waitFor((message) => message.requestId === "image-model" && message.type === "done");
  assert.equal(imageDone.provider, "alt");
  assert.equal(imageDone.model, "alt-model");
  call = llmState.calls.at(-1);
  assert.equal(call.provider, "alt");
  assert.equal(call.model, "alt-model");
  assert.equal(call.reasoningEffort, "low");
});

test("a per-request thinking-speed override controls only that run and falls back when unsupported", async (t) => {
  const { helper, llmState } = await setup(t, {
    llm: {
      outputs: ["first", "second", "third"],
      modelInfo: {
        reasoning: {
          efforts: [{ id: "high", name: "High" }, { id: "low", name: "Low" }, { id: "off", name: "Off" }],
          defaultEffort: "high"
        }
      }
    }
  });
  const ask = async (requestId, extra = {}) => {
    helper.send({ type: "run", requestId, action: "ask", text: "hello", ...extra });
    const route = await helper.waitFor((message) => message.requestId === requestId && message.type === "route");
    await helper.waitFor((message) => message.requestId === requestId && message.type === "done");
    return { route, call: llmState.calls.at(-1) };
  };
  let result = await ask("speed-low", { reasoningEffort: "low" });
  assert.equal(result.route.reasoningEffort, "low");
  assert.equal(result.call.reasoningEffort, "low");
  result = await ask("speed-unsupported", { reasoningEffort: "max" });
  assert.equal(result.route.reasoningEffort, "high");
  assert.equal(result.call.reasoningEffort, "high");
  result = await ask("speed-default");
  assert.equal(result.route.reasoningEffort, "high");
  assert.equal(result.call.reasoningEffort, "high");
});

test("cancel aborts the active model stream without emitting a result", async (t) => {
  const { helper, llmState } = await setup(t, { llm: { outputs: ["never"], hold: true } });
  helper.send({ type: "run", requestId: "cancel-me", action: "ask", text: "保持" });
  await new Promise((resolve) => setTimeout(resolve, 80));
  assert.equal(llmState.calls.length, 1);
  helper.send({ type: "cancel", requestId: "cancel-me" });
  await new Promise((resolve) => setTimeout(resolve, 80));
  assert.equal(helper.messages.some((message) => message.requestId === "cancel-me" && (message.type === "done" || message.type === "error")), false);
});

test("host falls back to the first advertised model when no default selection exists", async (t) => {
  const { helper, llmState } = await setup(t, { defaultSelection: null });
  helper.send({ type: "run", requestId: "fallback", action: "ask", text: "测试" });
  const done = await helper.waitFor((message) => message.requestId === "fallback" && message.type === "done");
  assert.equal(done.provider, "fixture");
  assert.equal(done.model, "fixture-model");
  assert.equal(llmState.calls.at(-1).messages[0].content[0].text, "测试");
});

test("settings file round-trips translation, model and reasoning", () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-save-"));
  const previous = process.env.DSH_HOME;
  process.env.DSH_HOME = dir;
  try {
    saveSettings({ translateTarget: "ja", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "max" });
    assert.deepEqual(loadSettings(), {
      translateTarget: "ja", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "max"
    });
    assert.deepEqual(JSON.parse(fs.readFileSync(path.join(dir, "dsh-asklens", "settings.json"), "utf8")), {
      translateTarget: "ja", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "max"
    });
  } finally {
    if (previous === undefined) delete process.env.DSH_HOME;
    else process.env.DSH_HOME = previous;
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test("settings from the legacy dsh-select-qa directory still load after the rename", () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-legacy-"));
  const previous = process.env.DSH_HOME;
  process.env.DSH_HOME = dir;
  try {
    const legacy = path.join(dir, "dsh-select-qa");
    fs.mkdirSync(legacy, { recursive: true });
    fs.writeFileSync(path.join(legacy, "settings.json"), JSON.stringify({
      translateTarget: "ja", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "auto"
    }), "utf8");
    assert.deepEqual(loadSettings(), {
      translateTarget: "ja", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "auto"
    });
    saveSettings(loadSettings());
    assert.deepEqual(JSON.parse(fs.readFileSync(path.join(dir, "dsh-asklens", "settings.json"), "utf8")), {
      translateTarget: "ja", modelProvider: "fixture", model: "fixture-model", reasoningEffort: "auto"
    });
  } finally {
    if (previous === undefined) delete process.env.DSH_HOME;
    else process.env.DSH_HOME = previous;
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
