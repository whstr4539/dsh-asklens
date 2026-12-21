import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import fs from "node:fs";
import { createRequire } from "node:module";
import os from "node:os";
import path from "node:path";
import readline from "node:readline";
import { PassThrough } from "node:stream";
import test from "node:test";
import { pathToFileURL } from "node:url";
import { apply } from "../lib/index.js";
import { createSessionSaver, listWorkspaces, UNGROUPED_TARGET_ID } from "../lib/conversation.js";

function findDshPackage() {
  if (process.env.DSH_TEST_PACKAGE_ROOT) return path.resolve(process.env.DSH_TEST_PACKAGE_ROOT, "package.json");
  try { return createRequire(import.meta.url).resolve("@deepseek-ai/dsh/package.json"); } catch {}
  const prefixes = [process.env.npm_config_global_prefix, process.env.APPDATA && path.join(process.env.APPDATA, "npm")];
  for (const prefix of prefixes.filter(Boolean)) {
    for (const subdir of ["node_modules", "lib/node_modules"]) {
      const pkg = path.join(prefix, subdir, "@deepseek-ai", "dsh", "package.json");
      if (fs.existsSync(pkg)) return pkg;
    }
  }
}

const pkg = findDshPackage();

test("ask, follow-up and translate run through Cordis and the real DSH LLM runtime", {
  skip: pkg ? false : "No local DSH SDK found", timeout: 15000
}, async (t) => {
  const requireDsh = createRequire(pkg);
  const { Context } = await import(pathToFileURL(requireDsh.resolve("@deepseek-ai/cordis")));
  const { LlmAdapter, LlmRuntime } = await import(pathToFileURL(requireDsh.resolve("@deepseek-ai/dsh-llm")));
  const attachmentModule = await import(pathToFileURL(requireDsh.resolve("@deepseek-ai/dsh-attachment-local")));
  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-sdk-"));
  const previousHome = process.env.DSH_HOME;
  process.env.DSH_HOME = tmp;
  const ctx = new Context();
  const llm = ctx.plugin(LlmRuntime);
  const attachments = ctx.plugin(attachmentModule.default || attachmentModule, { dshHome: tmp });
  t.after(async () => {
    await attachments.dispose();
    await llm.dispose();
    if (previousHome === undefined) delete process.env.DSH_HOME;
    else process.env.DSH_HOME = previousHome;
    fs.rmSync(tmp, { recursive: true, force: true });
  });
  await llm;
  await attachments;

  const calls = [];
  class FixtureAdapter extends LlmAdapter {
    async listModels(provider) {
      return [{ provider, id: "fixture", name: "Fixture", inputModalities: ["text", "image"] }];
    }
    async resolveModel(provider, id) {
      return { provider, id, name: id, defaultMaxTokens: 1024, inputModalities: ["text", "image"] };
    }
    async *stream(options) {
      calls.push(options);
      yield { type: "text-delta", index: 0, text: "fixture output" };
      yield { type: "finish", reason: { kind: "stop" } };
    }
  }
  const releaseAdapter = ctx.llm.registerAdapter(["local-fixture"], new FixtureAdapter());

  const pipe = new EventEmitter();
  pipe.pid = 1;
  pipe.stdin = new PassThrough();
  pipe.stdout = new PassThrough();
  const replies = readline.createInterface({ input: pipe.stdin })[Symbol.asyncIterator]();
  const send = (message) => pipe.stdout.write(JSON.stringify(message) + "\n");
  pipe.kill = () => { pipe.killed = true; pipe.emit("exit", 0); };
  pipe.stdin.on("end", pipe.kill);
  async function receive(match) {
    while (true) {
      const line = await replies.next();
      assert.equal(line.done, false, "helper pipe closed before a reply");
      const message = JSON.parse(line.value);
      if (message.type === "error") assert.fail(message.message);
      if (match(message)) return message;
    }
  }

  const plugin = ctx.plugin((host) => apply(host, {
    spawnHelper() {
      setImmediate(() => send({ type: "ready", version: "2.3.0", pid: 1 }));
      return pipe;
    }
  }));
  try {
    const config = await receive((message) => message.type === "config");
    assert.equal(config.translateTarget, "zh");
    assert.equal(config.maxChars, 8000);
    const modelConfig = await receive((message) =>
      message.type === "config" && Array.isArray(message.models) && message.models.length > 0);
    assert.equal(modelConfig.models[0].provider, "local-fixture");
    assert.equal(modelConfig.models[0].model, "fixture");
    assert.ok(modelConfig.models[0].inputModalities.includes("image"));
    assert.equal(modelConfig.defaultModel, null);

    send({ type: "run", action: "ask", text: "闭包", requestId: "ask" });
    const firstDelta = await receive((message) => message.requestId === "ask" && message.type === "delta");
    assert.equal(firstDelta.text, "fixture output");
    const askDone = await receive((message) => message.requestId === "ask" && message.type === "done");
    assert.equal(askDone.provider, "local-fixture");
    assert.equal(askDone.model, "fixture");
    assert.equal(calls.at(-1).messages[0].content[0].text, "闭包");
    assert.equal(calls.at(-1).sessionId, undefined);
    assert.match(calls.at(-1).system, /直接回答/);

    send({
      type: "run", action: "ask", text: "闭包", requestId: "follow", followup: "举个例子",
      turns: [{ question: "闭包", answer: "fixture output", provider: "local-fixture", model: "fixture" }]
    });
    await receive((message) => message.requestId === "follow" && message.type === "done");
    assert.deepEqual(calls.at(-1).messages.map((item) => item.role), ["user", "assistant", "user"]);
    assert.equal(calls.at(-1).messages[2].content[0].text, "举个例子");
    assert.equal(calls.at(-1).sessionId, undefined);
    assert.match(calls.at(-1).system, /继续回答/);

    send({ type: "run", action: "translate", text: "hello", requestId: "translate" });
    await receive((message) => message.requestId === "translate" && message.type === "done");
    assert.match(calls.at(-1).system, /简体中文/);
    assert.equal(calls.at(-1).sessionId, undefined);

    const screenshotDir = path.join(tmp, "dsh-asklens", "screenshots");
    fs.mkdirSync(screenshotDir, { recursive: true });
    const screenshot = path.join(screenshotDir, "shot-sdk.png");
    fs.writeFileSync(screenshot, Buffer.from(
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=",
      "base64"
    ));
    send({ type: "run", action: "ask", text: "请识别这张截图中的内容并解释。", requestId: "image", imagePath: screenshot });
    await receive((message) => message.requestId === "image" && message.type === "done");
    assert.match(calls.at(-1).system, /截图/);
    assert.equal(calls.at(-1).messages[0].content[1].type, "image");
    assert.match(calls.at(-1).messages[0].content[1].attachment.attachmentId, /^sha256:/);
    assert.equal(calls.at(-1).sessionId, undefined);
  } finally {
    await plugin.dispose();
    releaseAdapter();
    pipe.stdout.end();
  }
});

test("saving creates reopenable v4 sessions in a workspace and in ungrouped", {
  skip: pkg ? false : "No local DSH SDK found", timeout: 18000
}, async (t) => {
  const requireDsh = createRequire(pkg);
  const sdk = (name) => import(pathToFileURL(requireDsh.resolve("@deepseek-ai/" + name)));
  const { Context } = await sdk("cordis");
  const ctx = new Context();
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-asklens-history-"));
  const previousHome = process.env.DSH_HOME;
  process.env.DSH_HOME = path.join(dir, "dsh-home");
  const fibers = [];
  t.after(async () => {
    try { for (const fiber of fibers.reverse()) await fiber.dispose(); }
    finally {
      if (previousHome === undefined) delete process.env.DSH_HOME;
      else process.env.DSH_HOME = previousHome;
      fs.rmSync(dir, { recursive: true, force: true, maxRetries: 4 });
    }
  });
  for (const [id, config] of [
    ["dsh-storage"], ["dsh-storage-json", { root: path.join(dir, "storage") }],
    ["dsh-storage-domain", { backend: "json" }],
    ["dsh-session-persistence-jsonl", { root: path.join(dir, "sessions") }], ["dsh-workspace"],
    ["dsh-attachment-local", { dshHome: path.join(dir, "dsh-home") }]
  ]) {
    const mod = await sdk(id);
    const fiber = ctx.plugin(mod.default || mod, config);
    fibers.push(fiber);
    await fiber;
  }

  const workspace = await ctx.workspaceRegistry.create(dir, "测试工作区");
  assert.equal(listWorkspaces(ctx)[0].id, workspace.id);
  assert.equal(listWorkspaces(ctx).at(-1).id, UNGROUPED_TARGET_ID);
  assert.equal((await ctx.sessionPersistence.list()).length, 0);

  const save = createSessionSaver();
  const request = {
    saveId: "b".repeat(32), workspaceId: workspace.id, title: "划词 · 中文标题",
    turns: ["说明含义", "举例说明"].map((question) => ({
      question, answer: "测试解答", provider: "fixture", model: "text", reasoning: "private"
    }))
  };
  const id = await save(ctx, request);
  assert.match(id, /^session-[0-9a-f-]{36}$/);
  assert.equal(await save(ctx, request), id);
  assert.deepEqual([...workspace.sessionIds], [id]);
  assert.equal((await ctx.sessionPersistence.list()).length, 1);
  const reader = await ctx.sessionPersistence.open(id, "read");
  try {
    const { events } = await reader.read();
    const { Session, SESSION_FORMAT_VERSION } = await sdk("dsh-session");
    assert.equal(reader.header.id, id);
    assert.equal(reader.header.version, SESSION_FORMAT_VERSION);
    if (Session?.create) assert.ok(Session.create(id, events, reader.header));
    assert.equal(events.filter((event) => event.type === "turn/end").length, 2);
    assert.equal(events.find((event) => event.type === "session/title").data.title, request.title);
    assert.equal(events.filter((event) => event.type === "user/message")[1].data.content[0].text, "举例说明");
    assert.equal(JSON.stringify(events).includes("private"), false);
  } finally {
    await reader.close();
  }

  const ungroupedId = await save(ctx, {
    saveId: "c".repeat(32), workspaceId: UNGROUPED_TARGET_ID, title: "划词 · 未分组标题",
    turns: [{ question: "未分组问题", answer: "未分组解答", provider: "fixture", model: "text" }]
  });
  assert.equal(await save(ctx, {
    saveId: "c".repeat(32), workspaceId: UNGROUPED_TARGET_ID, title: "划词 · 未分组标题",
    turns: [{ question: "未分组问题", answer: "未分组解答", provider: "fixture", model: "text" }]
  }), ungroupedId);
  assert.deepEqual([...workspace.sessionIds], [id]);
  assert.equal((await ctx.sessionPersistence.list()).length, 2);
  const ungroupedReader = await ctx.sessionPersistence.open(ungroupedId, "read");
  try {
    const { events } = await ungroupedReader.read();
    assert.equal(events.find((event) => event.type === "session/title").data.title, "划词 · 未分组标题");
    assert.equal(ungroupedReader.header.cwd,
      path.join(dir, "dsh-home", "dsh-asklens", "ungrouped-sessions"));
    assert.ok(fs.statSync(ungroupedReader.header.cwd).isDirectory());
  } finally {
    await ungroupedReader.close();
  }

  const imageAttachment = await ctx.attachments.saveImage({
    data: Buffer.from(
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=",
      "base64"
    ),
    mediaType: "image/png",
    name: "shot-test.png"
  });
  const imageId = await save(ctx, {
    saveId: "d".repeat(32), workspaceId: workspace.id, title: "截图 · 问AI", imageAttachment,
    turns: [{ question: "请识别这张截图中的内容并解释。", answer: "图中是一张示例截图。", provider: "fixture", model: "text" }]
  });
  assert.deepEqual([...workspace.sessionIds], [imageId, id]);
  assert.equal((await ctx.sessionPersistence.list()).length, 3);
  const imageReader = await ctx.sessionPersistence.open(imageId, "read");
  try {
    const { events } = await imageReader.read();
    const firstUser = events.find((event) => event.type === "user/message");
    assert.equal(firstUser.data.content[0].text, "请识别这张截图中的内容并解释。");
    assert.equal(firstUser.data.content[1].type, "image");
    assert.equal(firstUser.data.content[1].attachment.attachmentId, imageAttachment.attachmentId);
    const { Session } = await sdk("dsh-session");
    if (Session?.create) assert.ok(Session.create(imageId, events, imageReader.header));
  } finally {
    await imageReader.close();
  }
});
