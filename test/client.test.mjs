import assert from "node:assert/strict";
import fs from "node:fs";
import test from "node:test";
import vm from "node:vm";

const clientCode = fs.readFileSync(new URL("../lib/client.js", import.meta.url), "utf8");

function flatten(children) {
  return children.flat(Infinity).filter((child) => child !== null && child !== undefined && child !== false);
}

test("settings page manages model, reasoning and translation using the live DSH model catalog", async () => {
  let loadedModule = null;
  let state = {
    ok: true,
    settings: { translateTarget: "zh", modelProvider: "", model: "", reasoningEffort: "inherit" },
    targets: [
      { id: "zh", labelZh: "简体中文", labelEn: "Simplified Chinese" },
      { id: "auto", labelZh: "智能中英互译", labelEn: "Automatic" },
      { id: "en", labelZh: "英文", labelEn: "English" },
      { id: "ja", labelZh: "日文", labelEn: "Japanese" }
    ],
    models: [
      {
        provider: "fixture", providerName: "Fixture", model: "fixture-model", name: "Fixture model",
        inputModalities: ["text"],
        efforts: [{ id: "high", name: "High" }, { id: "off", name: "Off" }], defaultEffort: "high"
      },
      {
        provider: "vision", providerName: "Vision", model: "vision-model", name: "Vision model",
        inputModalities: ["text", "image"],
        efforts: [{ id: "high", name: "High" }, { id: "low", name: "Low" }, { id: "off", name: "Off" }],
        defaultEffort: "high"
      }
    ],
    defaultModel: {
      provider: "fixture", providerName: "Fixture", model: "fixture-model", name: "Fixture model",
      reasoningEffort: "high"
    },
    runtime: { supported: true, helperReady: true, helperRunning: true }
  };
  const requests = [];
  const styleNodes = [];

  const sandbox = {
    window: {
      __ModuleLoader__: {
        load(def) { loadedModule = def; }
      }
    },
    document: {
      documentElement: { lang: "zh-CN" },
      head: {
        appendChild(node) { styleNodes.push(node); }
      },
      getElementById(id) { return styleNodes.find((node) => node.id === id) || null; },
      createElement() { return { id: "", textContent: "" }; }
    },
    navigator: { language: "zh-CN" },
    setTimeout: () => 0,
    clearTimeout: () => {},
    fetch: async (url, init = {}) => {
      const method = (init.method || "GET").toUpperCase();
      requests.push({ url, method, body: init.body ? JSON.parse(init.body) : undefined });
      if (url === "/dsh-asklens/api/state" && method === "GET") {
        return { ok: true, status: 200, json: async () => structuredClone(state) };
      }
      if (url === "/dsh-asklens/api/settings" && method === "POST") {
        const body = JSON.parse(init.body || "{}");
        state = { ...state, settings: { ...state.settings, ...body } };
        return { ok: true, status: 200, json: async () => structuredClone(state) };
      }
      if (url === "/dsh-asklens/api/restart" && method === "POST") {
        return { ok: true, status: 200, json: async () => ({ ok: true, runtime: state.runtime }) };
      }
      return { ok: false, status: 404, json: async () => ({ ok: false, error: "not found" }) };
    }
  };
  vm.runInNewContext(clientCode, sandbox);
  assert.equal(loadedModule.id, "dsh-asklens");

  const hookStore = new Map();
  let currentPath = "";
  let hookIdx = 0;
  let pendingEffects = [];
  let rootTree = null;
  let RootComp = null;

  function renderComponent(comp, props, path) {
    const previousPath = currentPath;
    const previousIdx = hookIdx;
    currentPath = path;
    hookIdx = 0;
    if (!hookStore.has(path)) hookStore.set(path, { hooks: [], cleanups: [] });
    const out = comp(props || {});
    currentPath = previousPath;
    hookIdx = previousIdx;
    return expandVdom(out, path);
  }

  function expandVdom(node, basePath) {
    if (node == null || typeof node === "boolean" || typeof node === "string" || typeof node === "number") return node;
    if (Array.isArray(node)) return node.map((child, index) => expandVdom(child, basePath + "[" + index + "]"));
    if (typeof node.type === "function") {
      return renderComponent(node.type, node.props, basePath + "/" + (node.key != null ? "k:" + node.key : node.type.name || "Fn"));
    }
    const children = Array.isArray(node.props?.children)
      ? node.props.children
      : node.props?.children !== undefined ? [node.props.children] : [];
    return { ...node, props: { ...node.props, children: expandVdom(children, basePath + "/" + node.type) } };
  }

  function rerender() {
    if (!RootComp) return;
    pendingEffects = [];
    rootTree = renderComponent(RootComp, {}, "root");
    const effects = pendingEffects.splice(0);
    for (const effect of effects) {
      const slot = hookStore.get(effect.path);
      if (slot.cleanups[effect.idx]) {
        try { slot.cleanups[effect.idx](); } catch { /* ignore */ }
      }
      const cleanup = effect.fn();
      if (typeof cleanup === "function") slot.cleanups[effect.idx] = cleanup;
    }
  }

  const fakeReact = {
    createElement(type, props, ...children) {
      return {
        type,
        key: props && props.key !== undefined ? props.key : null,
        props: { ...(props || {}), children: flatten(children) }
      };
    },
    useState(initial) {
      const slot = hookStore.get(currentPath);
      const index = hookIdx++;
      if (!(index in slot.hooks)) slot.hooks[index] = typeof initial === "function" ? initial() : initial;
      const setState = (value) => {
        slot.hooks[index] = typeof value === "function" ? value(slot.hooks[index]) : value;
        rerender();
      };
      return [slot.hooks[index], setState];
    },
    useRef(initial) {
      const slot = hookStore.get(currentPath);
      const index = hookIdx++;
      if (!(index in slot.hooks)) slot.hooks[index] = { current: initial };
      return slot.hooks[index];
    },
    useEffect(fn, deps) {
      const slot = hookStore.get(currentPath);
      const index = hookIdx++;
      const previous = slot.hooks[index];
      const changed = !previous || !deps || !previous.deps || deps.length !== previous.deps.length ||
        deps.some((value, i) => value !== previous.deps[i]);
      if (changed) {
        slot.hooks[index] = { deps };
        pendingEffects.push({ path: currentPath, idx: index, fn });
      }
    }
  };

  const exported = loadedModule.factory((name) => {
    if (name === "react") return fakeReact;
    throw new Error("Unexpected require: " + name);
  });
  assert.deepEqual(Array.from(exported.inject), ["slots"]);
  const slots = [];
  exported.apply({
    slots: {
      inject(name, callback) { callback(); },
      register(meta, component) {
        slots.push({ meta, component });
        return () => {};
      }
    }
  });
  assert.equal(slots.length, 2);
  assert.equal(slots[0].meta.name, "settings.section.icon");
  assert.equal(slots[1].meta.name, "settings.section");
  assert.equal(slots[1].meta.id, "dsh-asklens");
  assert.equal(slots[1].meta.label(), "AskLens");

  function findAll(node, predicate, acc = []) {
    if (!node || typeof node !== "object") return acc;
    if (Array.isArray(node)) {
      for (const item of node) findAll(item, predicate, acc);
      return acc;
    }
    if (predicate(node)) acc.push(node);
    if (node.props?.children) findAll(node.props.children, predicate, acc);
    return acc;
  }
  function textOf(node) {
    if (node == null) return "";
    if (typeof node === "string" || typeof node === "number") return String(node);
    if (Array.isArray(node)) return node.map(textOf).join("");
    return (node.props?.children || []).map(textOf).join("");
  }

  RootComp = slots[1].component;
  rerender();
  await new Promise((resolve) => setTimeout(resolve, 0));
  rerender();
  const findSelect = (label) => findAll(rootTree, (node) => node.type === "select" && node.props["aria-label"] === label)[0];
  assert.match(textOf(rootTree), /AskLens/);
  assert.match(textOf(rootTree), /模型/);
  assert.match(textOf(rootTree), /推理等级/);
  assert.match(textOf(rootTree), /翻译语言/);
  assert.match(textOf(rootTree), /当前 DSH 默认：Fixture \/ Fixture model/);
  assert.match(textOf(rootTree), /划词监听运行中/);
  assert.equal(findAll(rootTree, (node) => node.type === "select").length, 3);
  assert.equal(findAll(rootTree, (node) => node.type === "button").length, 1);
  assert.ok(styleNodes.some((node) => node.id === "dsh-asklens-settings-style" && /dsel-wrap/.test(node.textContent)));

  const modelSelect = findSelect("模型");
  assert.deepEqual(findAll(modelSelect, (node) => node.type === "option").map(textOf),
    ["跟随 DSH 默认", "Fixture / Fixture model", "Vision / Vision model · 支持图片"]);
  assert.equal(modelSelect.props.value, "");
  const reasoningSelect = findSelect("推理等级");
  assert.deepEqual(findAll(reasoningSelect, (node) => node.type === "option").map(textOf),
    ["跟随 DSH 默认（高）", "自动（最快）", "高", "关闭"]);
  assert.equal(reasoningSelect.props.value, "inherit");

  await modelSelect.props.onChange({ target: { value: JSON.stringify(["vision", "vision-model"]) } });
  rerender();
  assert.equal(requests.filter((request) => request.url === "/dsh-asklens/api/settings" && request.method === "POST").length, 1);
  assert.deepEqual(requests.at(-1).body, {
    modelProvider: "vision", model: "vision-model", reasoningEffort: "inherit"
  });
  assert.equal(findSelect("模型").props.value, JSON.stringify(["vision", "vision-model"]));
  assert.deepEqual(findAll(findSelect("推理等级"), (node) => node.type === "option").map(textOf),
    ["跟随 DSH 默认（高）", "自动（最快）", "高", "低", "关闭"]);

  await findSelect("推理等级").props.onChange({ target: { value: "off" } });
  rerender();
  assert.deepEqual(requests.at(-1).body, { reasoningEffort: "off" });
  assert.equal(findSelect("推理等级").props.value, "off");

  await findSelect("翻译语言").props.onChange({ target: { value: "en" } });
  rerender();
  assert.deepEqual(requests.at(-1).body, { translateTarget: "en" });
  assert.match(textOf(rootTree), /翻译语言已保存/);
  assert.equal(findSelect("翻译语言").props.value, "en");

  const text = textOf(rootTree);
  assert.equal(text.includes("对照"), false);
  assert.equal(text.includes("优化提示词"), false);
});
