import { randomUUID } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { stat } from "node:fs/promises";
import { getDshHomeDir } from "./defaults.js";

export const UNGROUPED_TARGET_ID = "__ungrouped__";
export const UNGROUPED_TARGET_TITLE = "未分组（不归入工作区）";

// Sessions created in this directory are not attached to any workspace. The
// directory lives under DSH_HOME so it does not accidentally equal a project
// path the user registered.
export function getUngroupedConversationDir() {
  const dir = path.join(getDshHomeDir(), "dsh-asklens", "ungrouped-sessions");
  fs.mkdirSync(dir, { recursive: true });
  return dir;
}

// A window owns its history. Only completed user/assistant pairs cross the pipe.
// Retain the first selection and a bounded suffix for each stateless follow-up.
export function validateTurns(items) {
  if (!Array.isArray(items) || !items.length || items.length > 32) throw new Error("对话应包含 1 至 32 轮完整问答。");
  let total = 0;
  return items.map((item) => {
    const { question, answer, provider, model } = item ?? {};
    if (![question, answer, provider, model].every((v) => typeof v === "string" && v.trim()) ||
        provider.length > 160 || model.length > 160) throw new Error("对话中有未完成的回答，请重试。");
    total += question.length + answer.length;
    if (total > 256000) throw new Error("对话超过 256000 字符，请新建选区。");
    return { question, answer, provider, model };
  });
}

const textMessage = (role, text) => ({ role, content: [{ type: "text", text }] });

const userContent = (text, imageAttachment) => {
  const content = [{ type: "text", text }];
  if (imageAttachment) content.push({ type: "image", attachment: imageAttachment });
  return content;
};

export function followupMessages(turns, question, imageAttachment = null) {
  const history = validateTurns(turns);
  if (typeof question !== "string" || !question.trim() || question.length > 4000) throw new Error("追问应为 1 至 4000 个字符。");
  if (history.length === 32) throw new Error("已达 32 轮，请先保存对话。");
  const cost = (t) => t.question.length + t.answer.length;
  const recent = [];
  let budget = 64000 - cost(history[0]) - question.length;
  for (let i = history.length - 1; i > 0 && recent.length < 5; --i) {
    if (cost(history[i]) > budget) break;
    recent.unshift(history[i]);
    budget -= cost(history[i]);
  }
  if (budget < 0 || (history.length > 1 && !recent.length)) throw new Error("上下文过长，请缩短选区后重新开始。");
  const first = history[0];
  return [
    { id: randomUUID(), role: "user", content: userContent(first.question, imageAttachment), source: { kind: "user" } },
    { id: randomUUID(), ...textMessage("assistant", first.answer), source: { kind: "model", provider: first.provider, model: first.model } },
    ...recent.flatMap((t) => [
      { id: randomUUID(), ...textMessage("user", t.question), source: { kind: "user" } },
      { id: randomUUID(), ...textMessage("assistant", t.answer), source: { kind: "model", provider: t.provider, model: t.model } }
    ]),
    textMessage("user", question)
  ];
}

// Same v4 turn structure as DSH's chat importer. No raw files, model requests,
// hidden reasoning, system instructions or tool invocations are imported.
export function buildSession(turns, title, cwd, imageAttachment = null) {
  const events = [];
  const createdAt = Date.now();
  function add(type, data, surface = false) {
    events.push({ seq: events.length, time: createdAt, type, data, ...(surface ? { surfaceOp: "append" } : {}) });
  }
  let name = "";
  for (const ch of String(title ?? "").replace(/[\u0000-\u001f]/g, " ").trim()) {
    if (Buffer.byteLength(name + ch) > 80) break;
    name += ch;
  }
  validateTurns(turns).forEach(({ question, answer, model, provider }, i) => {
    const turn = i + 1;
    const step = { turn, step: 1 };
    add("turn/start", { turn });
    add("step/start", step);
    if (turn === 1) add("system/message", { ...step, message: {
      id: randomUUID(), role: "system", content: [], source: { kind: "system-prompt" }
    } }, true);
    add("user/message", {
      id: randomUUID(), role: "user",
      content: userContent(question, turn === 1 ? imageAttachment : null),
      source: { kind: "user" }
    }, true);
    add("assistant/message", { ...step, message: {
      id: randomUUID(), ...textMessage("assistant", answer), source: { kind: "model", provider, model }
    }, stream: [] }, true);
    add("step/end", step);
    add("turn/end", { turn, reason: { kind: "completed" } });
    if (turn === 1) add("session/title", { title: name || "划词对话", messageSeqs: [], source: { kind: "user" } });
  });
  return { header: { version: 4, id: "session-" + randomUUID(), createdAt, cwd, isSeeded: false }, events };
}

export function listWorkspaces(services) {
  if (!services?.sessionPersistence?.create) return [];
  const workspaces = services.workspaceRegistry?.list
    ? services.workspaceRegistry.list().filter((w) => w.id && w.path && typeof w.attachSession === "function")
      .map(({ id, title, path }) => ({ id, title: title || path, path }))
    : [];
  // The save dialog always offers "未分组"; its empty path is intentional and
  // keeps the native list rendering as just the title.
  workspaces.push({ id: UNGROUPED_TARGET_ID, title: UNGROUPED_TARGET_TITLE, path: "" });
  return workspaces;
}

// Repeated clicks, including retries after an attachment failure, must never
// append duplicate turns or overwrite an existing DSH conversation.
export function createSessionSaver() {
  const saves = new Map();
  return async (services, request) => {
    const { saveId, workspaceId, title, turns } = request;
    if (!/^[a-f0-9]{32}$/.test(saveId) || typeof workspaceId !== "string") throw new Error("保存请求无效。");
    const ungrouped = workspaceId === UNGROUPED_TARGET_ID;
    let ws = null;
    if (!ungrouped) {
      ws = services?.workspaceRegistry?.get(workspaceId);
      if (!ws || typeof ws.attachSession !== "function" || !(await stat(ws.path).catch(() => null))?.isDirectory()) {
        throw new Error("工作区不可用，请重新选择保存位置。");
      }
    }
    const persistence = services.sessionPersistence;
    if (!persistence?.create) throw new Error("DSH 会话服务未就绪。");
    let record = saves.get(saveId);
    if (record?.workspaceId && record.workspaceId !== workspaceId) throw new Error("请在原保存位置重试。");
    if (record?.promise) return record.promise;
    // Validate before allocating a save slot. Keep actionable input errors separate
    // from storage errors, and never write a second copy on an attachment retry.
    const draft = record?.id ? null : buildSession(
      turns,
      title,
      ungrouped ? getUngroupedConversationDir() : ws.path,
      request.imageAttachment
    );
    if (!record) {
      record = { workspaceId };
      saves.set(saveId, record);
      if (saves.size > 128) saves.delete(saves.keys().next().value);
    }
    record.promise = (async () => {
      if (!record.id) {
        const { header, events } = draft;
        const handle = await persistence.create(header);
        try {
          await handle.append(events);
          await handle.flush();
          record.id = header.id;
        } finally {
          await handle.close();
        }
        try { await services.get?.("sessionProjectionCache")?.coldSnapshot(header, 0, events); } catch {}
      }
      if (!ungrouped) await ws.attachSession(record.id);
      return record.id;
    })();
    try {
      return await record.promise;
    } catch {
      record.promise = null;
      if (!record.id) saves.delete(saveId);
      throw new Error(record.id ? "已写入 DSH，关联工作区失败。请选原工作区重试。" : "保存失败，请检查保存位置和 DSH 会话服务。");
    }
  };
}
