window.__ModuleLoader__.load({
  id: "dsh-asklens",
  factory: (require) => {
    const React = require("react");
    const h = React.createElement;
    const { useState, useEffect, useRef } = React;

    const STYLE_ID = "dsh-asklens-settings-style";
    const API_BASE = "/dsh-asklens/api";

    function isZhLocale() {
      const doc = typeof document !== "undefined" && document.documentElement
        ? document.documentElement.lang
        : "";
      const nav = typeof navigator !== "undefined" ? navigator.language : "";
      return String(doc || nav || "zh").toLowerCase().startsWith("zh");
    }

    async function apiRequest(path, method = "GET", body) {
      const res = await fetch(API_BASE + path, {
        method,
        credentials: "same-origin",
        headers: body !== undefined ? { "content-type": "application/json" } : undefined,
        body: body !== undefined ? JSON.stringify(body) : undefined
      });
      const data = await res.json().catch(() => ({ ok: false, error: "HTTP " + res.status }));
      if (!res.ok || !data.ok) throw new Error(data.error || "Request failed (" + res.status + ")");
      return data;
    }

    function ensureStyles() {
      if (typeof document === "undefined" || document.getElementById(STYLE_ID)) return;
      const style = document.createElement("style");
      style.id = STYLE_ID;
      style.textContent = `
.dsel-wrap {
  color-scheme: light;
  --dsel-surface: #ffffff;
  --dsel-surface-subtle: #f7f7f7;
  --dsel-border: #e1e1e1;
  --dsel-text: #181818;
  --dsel-muted: #656565;
  --dsel-accent: #1b1b1b;
  --dsel-accent-soft: #f1f1f1;
  --dsel-hover: #f1f1f1;
  display: flex;
  flex-direction: column;
  gap: 14px;
  width: 100%;
  max-width: 660px;
  padding-bottom: 18px;
  color: var(--dsel-text);
  font: 13px/1.55 system-ui, "Microsoft YaHei UI", sans-serif;
  overflow-wrap: anywhere;
}
body[data-ds-dark-theme]:not([data-ds-dark-theme="false"]):not([data-ds-dark-theme="0"]) .dsel-wrap {
  color-scheme: dark;
  --dsel-surface: #1d1d1d;
  --dsel-surface-subtle: #262626;
  --dsel-border: #3e3e3e;
  --dsel-text: #f5f5f5;
  --dsel-muted: #aeaeae;
  --dsel-accent: #f2f2f2;
  --dsel-accent-soft: #323232;
  --dsel-hover: #323232;
}
.dsel-heading { display: flex; flex-direction: column; gap: 4px; }
.dsel-title { margin: 0; font-size: 18px; font-weight: 650; line-height: 1.35; color: var(--dsel-text); }
.dsel-subtitle { margin: 0; color: var(--dsel-muted); }
.dsel-card {
  display: flex;
  flex-direction: column;
  border: 1px solid var(--dsel-border);
  border-radius: 10px;
  background: var(--dsel-surface);
  overflow: hidden;
}
.dsel-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 18px;
  padding: 13px 14px;
}
.dsel-row + .dsel-row { border-top: 1px solid var(--dsel-border); }
.dsel-row-info { min-width: 0; flex: 1; }
.dsel-row-title { font-weight: 550; }
.dsel-row-desc { margin-top: 2px; color: var(--dsel-muted); }
.dsel-select, .dsel-button {
  min-height: 30px;
  border: 1px solid var(--dsel-border);
  border-radius: 7px;
  background: var(--dsel-surface-subtle);
  color: var(--dsel-text);
  font: inherit;
  padding: 4px 9px;
  cursor: pointer;
}
.dsel-select { min-width: 150px; max-width: 330px; }
.dsel-select:focus, .dsel-button:focus-visible { outline: 2px solid var(--dsel-accent); outline-offset: 1px; }
.dsel-button:hover:not(:disabled) { background: var(--dsel-hover); }
.dsel-button:disabled, .dsel-select:disabled { opacity: 0.55; cursor: default; }
.dsel-status { display: inline-flex; align-items: center; gap: 7px; color: var(--dsel-muted); }
.dsel-dot { width: 7px; height: 7px; border-radius: 50%; background: #9a9a9a; flex: none; }
.dsel-dot[data-state="ready"] { background: #2e9e5b; }
.dsel-dot[data-state="error"] { background: #c94a4a; }
.dsel-dot[data-state="busy"] { background: #c48c22; }
.dsel-feedback { color: var(--dsel-muted); min-height: 20px; }
.dsel-feedback[data-error="true"] { color: inherit; font-weight: 500; }
.dsel-note { margin: 0; color: var(--dsel-muted); }
.dsel-error { display: flex; align-items: center; gap: 10px; padding: 9px 12px; border: 1px solid var(--dsel-border); border-radius: 8px; background: var(--dsel-surface-subtle); }
`;
      document.head.appendChild(style);
    }

    const EFFORT_LABELS = {
      off: ["关闭", "Off"],
      minimal: ["极低", "Minimal"],
      low: ["低", "Low"],
      medium: ["中", "Medium"],
      high: ["高", "High"],
      xhigh: ["极高", "Extra high"],
      max: ["最高", "Max"]
    };

    function effortLabel(id, fallback, zh) {
      const key = String(id || "").toLowerCase();
      const pair = EFFORT_LABELS[key];
      if (pair) return zh ? pair[0] : pair[1];
      return fallback || id || "";
    }

    function modelKey(model) {
      return JSON.stringify([model.provider, model.model]);
    }

    function modelSupportsImage(model) {
      return Array.isArray(model && model.inputModalities) && model.inputModalities.includes("image");
    }

    function modelOptionLabel(model, zh) {
      const provider = model.providerName || model.provider || "";
      const name = model.name || model.model || "";
      const title = provider && provider !== name ? provider + " / " + name : name;
      return title + (modelSupportsImage(model) ? (zh ? " · 支持图片" : " · image") : "");
    }

    function modelDisplay(model) {
      if (!model) return "";
      const provider = model.providerName || model.provider || "";
      const name = model.name || model.model || "";
      return provider && provider !== name ? provider + " / " + name : name;
    }

    function runtimeStatus(runtime, zh) {
      if (!runtime) return { state: "error", text: zh ? "未获取到状态" : "Status unavailable" };
      if (!runtime.supported) return { state: "error", text: zh ? "仅支持 Windows 桌面端" : "Windows desktop only" };
      if (runtime.helperError) return { state: "error", text: runtime.helperError };
      if (runtime.helperReady) return { state: "ready", text: zh ? "划词监听运行中" : "Selection listener is running" };
      if (runtime.helperBuilding) return { state: "busy", text: zh ? "正在编译划词助手…" : "Building the selection helper…" };
      if (runtime.helperRunning) return { state: "busy", text: zh ? "正在启动…" : "Starting…" };
      return { state: "error", text: zh ? "划词监听未运行" : "Selection listener is stopped" };
    }

    function SelectionQaSettings() {
      const zh = isZhLocale();
      const [data, setData] = useState(null);
      const [loading, setLoading] = useState(true);
      const [error, setError] = useState("");
      const [feedback, setFeedback] = useState("");
      const [feedbackError, setFeedbackError] = useState(false);
      const [busy, setBusy] = useState(false);
      const mountedRef = useRef(true);
      const feedbackTimerRef = useRef(null);

      useEffect(() => {
        mountedRef.current = true;
        return () => {
          mountedRef.current = false;
          if (feedbackTimerRef.current) clearTimeout(feedbackTimerRef.current);
        };
      }, []);

      const showFeedback = (message, isError = false) => {
        setFeedback(message);
        setFeedbackError(Boolean(isError));
        if (feedbackTimerRef.current) clearTimeout(feedbackTimerRef.current);
        feedbackTimerRef.current = setTimeout(() => {
          if (!mountedRef.current) return;
          setFeedback("");
          setFeedbackError(false);
        }, 3000);
      };

      const load = async () => {
        setLoading(true);
        setError("");
        try {
          const next = await apiRequest("/state", "GET");
          if (mountedRef.current) setData(next);
        } catch (err) {
          if (mountedRef.current) setError(err.message || "加载失败");
        } finally {
          if (mountedRef.current) setLoading(false);
        }
      };

      useEffect(() => {
        ensureStyles();
        void load();
      }, []);

      const saveSettings = async (patch, message) => {
        setBusy(true);
        try {
          const next = await apiRequest("/settings", "POST", patch);
          if (!mountedRef.current) return;
          setData(next);
          showFeedback(message);
        } catch (err) {
          if (mountedRef.current) showFeedback((zh ? "保存失败：" : "Save failed: ") + (err.message || ""), true);
        } finally {
          if (mountedRef.current) setBusy(false);
        }
      };

      const updateLanguage = (event) =>
        saveSettings({ translateTarget: event.target.value }, zh ? "翻译语言已保存" : "Translation language saved");

      const updateReasoning = (event) =>
        saveSettings({ reasoningEffort: event.target.value }, zh ? "推理等级已保存" : "Reasoning effort saved");

      const updateModel = (event) => {
        let provider = "";
        let model = "";
        const raw = event.target.value;
        if (raw) {
          try {
            const parsed = JSON.parse(raw);
            provider = String(parsed[0] || "");
            model = String(parsed[1] || "");
          } catch {
            return;
          }
        }
        const nextModels = Array.isArray(data && data.models) ? data.models : [];
        const nextDefault = data && data.defaultModel;
        const selected = nextModels.find((item) => item.provider === provider && item.model === model);
        const fallback = nextDefault
          ? nextModels.find((item) => item.provider === nextDefault.provider && item.model === nextDefault.model)
          : null;
        const effective = selected || fallback || nextModels[0] || null;
        const efforts = effective && Array.isArray(effective.efforts) ? effective.efforts : [];
        let reasoningEffort = (data && data.settings && data.settings.reasoningEffort) || "inherit";
        if (reasoningEffort !== "inherit" && reasoningEffort !== "auto" &&
            !efforts.some((effort) => String(effort.id).toLowerCase() === reasoningEffort)) {
          reasoningEffort = "inherit";
        }
        return saveSettings(
          { modelProvider: provider, model, reasoningEffort },
          zh ? "模型已保存" : "Model saved"
        );
      };

      const restart = async () => {
        setBusy(true);
        try {
          const next = await apiRequest("/restart", "POST", {});
          if (!mountedRef.current) return;
          setData((prev) => ({ ...(prev || {}), runtime: next.runtime, ok: true }));
          showFeedback(zh ? "划词监听已重启" : "Selection listener restarted");
        } catch (err) {
          if (mountedRef.current) showFeedback((zh ? "重启失败：" : "Restart failed: ") + (err.message || ""), true);
        } finally {
          if (mountedRef.current) setBusy(false);
        }
      };

      if (loading) {
        return h("div", { className: "dsel-wrap" }, h("p", { className: "dsel-subtitle" }, zh ? "加载中…" : "Loading…"));
      }

      if (error || !data) {
        return h(
          "div",
          { className: "dsel-wrap" },
          h(
            "div",
            { className: "dsel-error", role: "alert" },
            h("span", null, error || (zh ? "无法加载 AskLens 状态" : "Unable to load AskLens state")),
            h("button", { type: "button", className: "dsel-button", onClick: () => void load() }, zh ? "重试" : "Retry")
          )
        );
      }

      const status = runtimeStatus(data.runtime, zh);
      const models = Array.isArray(data.models) ? data.models : [];
      const defaultModel = data.defaultModel || null;
      const currentSettings = data.settings || {};
      const selectedModel = models.find((model) =>
        currentSettings.modelProvider && currentSettings.model &&
        model.provider === currentSettings.modelProvider && model.model === currentSettings.model) || null;
      const defaultMatch = defaultModel
        ? models.find((model) => model.provider === defaultModel.provider && model.model === defaultModel.model) || null
        : null;
      const effectiveModel = selectedModel || defaultMatch || models[0] || null;
      const reasoningEfforts = effectiveModel && Array.isArray(effectiveModel.efforts) ? effectiveModel.efforts : [];
      let currentReasoning = currentSettings.reasoningEffort || "inherit";
      if (currentReasoning !== "inherit" && currentReasoning !== "auto" &&
          !reasoningEfforts.some((effort) => String(effort.id).toLowerCase() === currentReasoning)) {
        currentReasoning = "inherit";
      }
      const selectedModelValue = selectedModel ? modelKey(selectedModel) : "";
      const defaultModelName = modelDisplay(defaultModel);
      const defaultEffort = defaultModel && defaultModel.reasoningEffort
        ? effortLabel(defaultModel.reasoningEffort, defaultModel.reasoningEffort, zh)
        : "";
      const inheritLabel = defaultEffort
        ? (zh ? "跟随 DSH 默认（" + defaultEffort + "）" : "Follow DSH default (" + defaultEffort + ")")
        : (zh ? "跟随 DSH 默认" : "Follow DSH default");
      const modelDescription = defaultModel
        ? (zh
            ? "当前 DSH 默认：" + defaultModelName + "。截图会自动改用支持图片输入的模型。"
            : "Current DSH default: " + defaultModelName + ". Screenshots automatically use an image-capable model.")
        : (zh
            ? "跟随 DSH 当前默认模型；截图会自动改用支持图片输入的模型。"
            : "Follow the current DSH default. Screenshots automatically use an image-capable model.");
      return h(
        "div",
        { className: "dsel-wrap" },
        h(
          "header",
          { className: "dsel-heading" },
          h("h2", { className: "dsel-title" }, "AskLens"),
          h("p", { className: "dsel-subtitle" },
            zh
              ? "在任意应用中选中文字，点击“问AI”或“翻译”；截图进入剪贴板后也会弹出工具条。"
              : "Select text in any app, then choose Ask AI or Translate. A new screenshot on the clipboard also opens the toolbar.")
        ),
        h(
          "div",
          { className: "dsel-card" },
          h(
            "div",
            { className: "dsel-row" },
            h(
              "div",
              { className: "dsel-row-info" },
              h("div", { className: "dsel-row-title" }, zh ? "模型" : "Model"),
              h("div", { className: "dsel-row-desc" }, modelDescription)
            ),
            h(
              "select",
              {
                className: "dsel-select",
                "aria-label": zh ? "模型" : "Model",
                value: selectedModelValue,
                disabled: busy || models.length === 0,
                onChange: updateModel
              },
              h("option", { value: "" }, zh ? "跟随 DSH 默认" : "Follow DSH default"),
              models.map((model) =>
                h("option", { key: model.provider + "\u0000" + model.model, value: modelKey(model) },
                  modelOptionLabel(model, zh))
              )
            )
          ),
          h(
            "div",
            { className: "dsel-row" },
            h(
              "div",
              { className: "dsel-row-info" },
              h("div", { className: "dsel-row-title" }, zh ? "推理等级" : "Reasoning effort"),
              h("div", { className: "dsel-row-desc" },
                zh
                  ? "跟随 DSH 默认使用 DSH 的推理等级；自动（最快）会选择模型支持的最快档位。"
                  : "Follow DSH uses the DSH reasoning effort; Automatic (fastest) picks the fastest tier the model supports.")
            ),
            h(
              "select",
              {
                className: "dsel-select",
                "aria-label": zh ? "推理等级" : "Reasoning effort",
                value: currentReasoning,
                disabled: busy,
                onChange: updateReasoning
              },
              h("option", { value: "inherit" }, inheritLabel),
              h("option", { value: "auto" }, zh ? "自动（最快）" : "Automatic (fastest)"),
              reasoningEfforts.map((effort) =>
                h("option", { key: effort.id, value: effort.id }, effortLabel(effort.id, effort.name, zh))
              )
            )
          )
        ),
        h(
          "div",
          { className: "dsel-card" },
          h(
            "div",
            { className: "dsel-row" },
            h(
              "div",
              { className: "dsel-row-info" },
              h("div", { className: "dsel-row-title" }, zh ? "翻译语言" : "Translation language"),
              h("div", { className: "dsel-row-desc" },
                zh
                  ? "“翻译”会把选中的文字或截图中的文字翻译成这里设置的语言。"
                  : "The Translate action uses this target language for selected text or text extracted from a screenshot.")
            ),
            h(
              "select",
              {
                className: "dsel-select",
                "aria-label": zh ? "翻译语言" : "Translation language",
                value: data.settings.translateTarget,
                disabled: busy,
                onChange: updateLanguage
              },
              (data.targets || []).map((target) =>
                h("option", { key: target.id, value: target.id }, zh ? target.labelZh : target.labelEn)
              )
            )
          )
        ),
        h(
          "div",
          { className: "dsel-card" },
          h(
            "div",
            { className: "dsel-row" },
            h(
              "div",
              { className: "dsel-row-info" },
              h("div", { className: "dsel-row-title" }, zh ? "划词监听" : "Selection listener"),
              h(
                "div",
                { className: "dsel-row-desc dsel-status" },
                h("span", { className: "dsel-dot", "data-state": status.state, "aria-hidden": "true" }),
                h("span", null, status.text)
              )
            ),
            h(
              "button",
              {
                type: "button",
                className: "dsel-button",
                disabled: busy || !data.runtime || !data.runtime.supported,
                onClick: () => void restart()
              },
              zh ? "重启监听" : "Restart listener"
            )
          )
        ),
        h("div", { className: "dsel-feedback", role: "status", "data-error": feedbackError ? "true" : "false" }, feedback),
        h("p", { className: "dsel-note" },
          zh
            ? "模型和推理等级也会同步到工具条齿轮设置；截图会自动改用支持图片输入的模型。临时问答只留在当前浮窗；点击“保存”后才会创建 DSH 会话。"
            : "Model and reasoning settings also sync to the toolbar gear. Screenshots automatically use an image-capable model. Q&A stays in the floating window until you press Save.")
      );
    }

    function NavIcon({ size }) {
      const s = size || 16;
      return h(
        "svg",
        { width: s, height: s, viewBox: "0 0 16 16", fill: "currentColor", "aria-hidden": "true" },
        h("path", {
          d: "M2.2 2.2h11.6v8.5H7.4L4.1 13.5v-2.8H2.2zM4 4.1v.9h8v-.9zm0 2.2v.9h8V6.3zm0 2.2v.9h5.2v-.9z"
        })
      );
    }

    const inject = ["slots"];

    function apply(ctx) {
      ensureStyles();
      const label = () => "AskLens";
      ctx.slots.inject("settings.section.icon", () =>
        ctx.slots.register(
          { name: "settings.section.icon", id: "dsh-asklens", order: 86, label },
          (props) => h(NavIcon, { size: props && props.size })
        )
      );
      ctx.slots.inject("settings.section", () =>
        ctx.slots.register(
          { name: "settings.section", id: "dsh-asklens", order: 86, label },
          SelectionQaSettings
        )
      );
    }

    const exports = { apply, inject };
    return exports;
  }
});
