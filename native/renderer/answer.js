(function (root, factory) {
  if (typeof module === "object" && module.exports) {
    module.exports = factory(require("./vendor/markdown-it.min.js"), require("./vendor/katex/katex.min.js"));
  } else {
    root.AskLensRenderer = factory(root.markdownit, root.katex);
  }
})(typeof self !== "undefined" ? self : this, function (markdownit, katex) {
  "use strict";

  if (typeof markdownit !== "function" || !katex || typeof katex.renderToString !== "function") {
    throw new Error("AskLens renderer dependencies are missing");
  }

  function escapeHtml(value) {
    return String(value == null ? "" : value).replace(/[&<>"']/g, function (ch) {
      switch (ch) {
        case "&": return "&amp;";
        case "<": return "&lt;";
        case ">": return "&gt;";
        case '"': return "&quot;";
        default: return "&#39;";
      }
    });
  }

  function isInlineSpace(ch) {
    return ch === " " || ch === "\t" || ch === "\n" || ch === "\r";
  }

  /**
   * markdown-it plugin for $...$, $$...$$, \(...\) and \[...\].
   * Math is parsed before inline escapes/emphasis so TeX punctuation is not
   * mistaken for Markdown markup. Code spans are consumed by their own rule
   * before an inline math rule is reached at that position.
   */
  function mathPlugin(md) {
    md.inline.ruler.before("escape", "math_inline", function (state, silent) {
      var src = state.src;
      var pos = state.pos;
      var max = state.posMax;
      if (pos >= max) return false;

      var open = "";
      var close = "";
      var display = false;
      var first = src.charAt(pos);
      if (first === "$") {
        if (pos + 1 >= max) return false;
        if (src.charAt(pos + 1) === "$") {
          open = "$$";
          close = "$$";
          display = true;
          if (pos + 2 >= max) return false;
        } else {
          open = "$";
          close = "$";
          if (isInlineSpace(src.charAt(pos + 1))) return false;
        }
      } else if (first === "\\" && pos + 1 < max && src.charAt(pos + 1) === "(") {
        open = "\\(";
        close = "\\)";
      } else if (first === "\\" && pos + 1 < max && src.charAt(pos + 1) === "[") {
        open = "\\[";
        close = "\\]";
        display = true;
      } else {
        return false;
      }

      var start = pos + open.length;
      var i = start;
      while (i < max) {
        if (src.substr(i, close.length) === close) {
          var accepted = true;
          if (!display && close === "$") {
            var previous = i > start ? src.charAt(i - 1) : "";
            var after = i + 1 < max ? src.charAt(i + 1) : "";
            if (isInlineSpace(previous)) accepted = false;
            if (after >= "0" && after <= "9") accepted = false;
          }
          if (accepted) {
            var content = src.slice(start, i);
            if (!content || /^\s+$/.test(content)) return false;
            if (!silent) {
              var token = state.push(display ? "math_display" : "math_inline", "math", 0);
              token.content = content;
              token.markup = open;
            }
            state.pos = i + close.length;
            return true;
          }
        }
        if (src.charAt(i) === "\\" && i + 1 < max) {
          i += 2;
          continue;
        }
        i++;
      }
      return false;
    });

    md.block.ruler.before("fence", "math_block", function (state, startLine, endLine, silent) {
      if (state.sCount[startLine] - state.blkIndent >= 4) return false;
      var firstPos = state.bMarks[startLine] + state.tShift[startLine];
      var firstEnd = state.eMarks[startLine];
      var firstLine = state.src.slice(firstPos, firstEnd);
      var open;
      var close;
      if (firstLine.substr(0, 2) === "$$") {
        open = "$$";
        close = "$$";
      } else if (firstLine.substr(0, 2) === "\\[") {
        open = "\\[";
        close = "\\]";
      } else {
        return false;
      }

      var afterOpen = firstLine.slice(open.length);
      var lines = [];
      var nextLine = startLine;
      var found = false;
      var sameLine = afterOpen.indexOf(close);
      if (sameLine >= 0) {
        if (afterOpen.slice(sameLine + close.length).trim() !== "") return false;
        lines.push(afterOpen.slice(0, sameLine));
        found = true;
      } else {
        lines.push(afterOpen);
        for (var lineNo = startLine + 1; lineNo < endLine; lineNo++) {
          var linePos = state.bMarks[lineNo] + state.tShift[lineNo];
          var lineEnd = state.eMarks[lineNo];
          var line = state.src.slice(linePos, lineEnd);
          var closing = line.indexOf(close);
          if (closing >= 0) {
            if (line.slice(closing + close.length).trim() !== "") return false;
            lines.push(line.slice(0, closing));
            nextLine = lineNo;
            found = true;
            break;
          }
          lines.push(line);
        }
      }
      if (!found) return false;
      if (silent) return true;

      var token = state.push("math_block", "math", 0);
      token.block = true;
      token.content = lines.join("\n").replace(/^\s+|\s+$/g, "");
      token.markup = open;
      token.map = [startLine, nextLine + 1];
      state.line = nextLine + 1;
      return true;
    });

    function renderMath(token, display) {
      try {
        return katex.renderToString(token.content, {
          displayMode: display,
          throwOnError: true,
          strict: "ignore",
          trust: false,
          output: "html"
        });
      } catch (error) {
        var message = error && error.message ? error.message : String(error);
        return '<code class="math-error" title="' + escapeHtml(message) + '">' +
          escapeHtml(token.content) + "</code>";
      }
    }

    md.renderer.rules.math_inline = function (tokens, idx) {
      return renderMath(tokens[idx], false);
    };
    md.renderer.rules.math_display = function (tokens, idx) {
      return '<span class="math-display">' + renderMath(tokens[idx], true) + "</span>";
    };
    md.renderer.rules.math_block = function (tokens, idx) {
      return '<div class="math-block">' + renderMath(tokens[idx], true) + "</div>\n";
    };
  }

  function createMarkdown() {
    var md = markdownit({
      html: false,
      breaks: true,
      linkify: false,
      typographer: false
    });
    mathPlugin(md);

    md.renderer.rules.table_open = function () {
      return '<div class="table-scroll"><table>\n';
    };
    md.renderer.rules.table_close = function () {
      return "</table></div>\n";
    };

    var defaultLinkOpen = md.renderer.rules.link_open;
    md.renderer.rules.link_open = function (tokens, idx, options, env, self) {
      tokens[idx].attrSet("rel", "noopener noreferrer");
      tokens[idx].attrSet("target", "_blank");
      if (defaultLinkOpen) return defaultLinkOpen(tokens, idx, options, env, self);
      return self.renderToken(tokens, idx, options);
    };
    md.renderer.rules.image = function (tokens, idx) {
      var token = tokens[idx];
      var source = token.attrGet("src") || "";
      var alt = escapeHtml(token.content || "图片");
      if (/^https?:\/\//i.test(source)) {
        return '<a class="image-link" href="' + escapeHtml(source) +
          '" target="_blank" rel="noopener noreferrer">' + alt + "</a>";
      }
      return '<span class="image-placeholder">' + alt + "</span>";
    };
    return md;
  }

  function renderMarkdown(markdown) {
    return createMarkdown().render(markdown == null ? "" : String(markdown));
  }

  function applyTheme(theme) {
    if (!theme) return;
    var style = document.documentElement.style;
    var map = {
      surface: "--surface",
      surfaceSubtle: "--surface-subtle",
      border: "--border",
      text: "--text",
      textSecondary: "--text-secondary",
      muted: "--muted",
      code: "--code",
      error: "--error",
      brand: "--brand",
      hover: "--hover",
      accentSoft: "--accent-soft"
    };
    Object.keys(map).forEach(function (key) {
      if (theme[key]) style.setProperty(map[key], theme[key]);
    });
    document.documentElement.setAttribute("data-theme", theme.dark ? "dark" : "light");
  }

  function initView() {
    if (!window.chrome || !window.chrome.webview) return;
    var md = createMarkdown();
    var scroller = document.getElementById("scroller");
    var content = document.getElementById("content");
    var stick = true;
    var rendering = false;
    var lastRevision = -1;
    var metricsTimer = null;

    function nearBottom() {
      return scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 72;
    }

    function notifyMetrics() {
      var contentWidth = 0;
      var measured = content.querySelectorAll("table, .katex-display");
      for (var i = 0; i < measured.length; i++) {
        var element = measured[i];
        var width = Math.max(element.scrollWidth || 0, element.getBoundingClientRect().width || 0);
        contentWidth = Math.max(contentWidth, width);
      }
      contentWidth += 48;
      var metrics = {
        type: "metrics",
        revision: lastRevision,
        viewportWidth: scroller.clientWidth,
        contentWidth: Math.ceil(contentWidth),
        documentHeight: content.scrollHeight
      };
      window.chrome.webview.postMessage(metrics);
    }

    function scheduleMetrics() {
      if (metricsTimer) clearTimeout(metricsTimer);
      metricsTimer = setTimeout(notifyMetrics, 80);
    }

    function makeNode(tag, className, text) {
      var node = document.createElement(tag);
      if (className) node.className = className;
      if (text != null) node.textContent = text;
      return node;
    }

    function renderDocument(payload) {
      if (!payload || payload.type !== "render") return;
      var keepBottom = nearBottom();
      rendering = true;
      applyTheme(payload.theme);
      var fragment = document.createDocumentFragment();
      var blocks = Array.isArray(payload.blocks) ? payload.blocks : [];
      for (var i = 0; i < blocks.length; i++) {
        var block = blocks[i] || {};
        var kind = block.kind || "markdown";
        if (kind === "label") {
          fragment.appendChild(makeNode("div", "block-label", block.text));
        } else if (kind === "plain") {
          fragment.appendChild(makeNode("div", "block-plain", block.text));
        } else if (kind === "error") {
          fragment.appendChild(makeNode("div", "block-error", block.text));
        } else {
          var wrapper = makeNode("div", "block-markdown markdown", null);
          wrapper.innerHTML = md.render(block.text == null ? "" : String(block.text));
          fragment.appendChild(wrapper);
        }
      }
      content.innerHTML = "";
      content.appendChild(fragment);
      lastRevision = payload.revision;
      document.documentElement.setAttribute("data-revision", String(lastRevision));
      rendering = false;
      if (keepBottom || payload.revision === 0) {
        scroller.scrollTop = scroller.scrollHeight;
      }
      scheduleMetrics();
    }

    window.chrome.webview.addEventListener("message", function (event) {
      try {
        renderDocument(event.data);
      } catch (error) {
        content.textContent = "";
        content.appendChild(makeNode("div", "block-error", "渲染回答时出错：" + (error && error.message ? error.message : String(error))));
        rendering = false;
        scheduleMetrics();
      }
    });

    scroller.addEventListener("scroll", function () {
      if (!rendering) stick = nearBottom();
    }, { passive: true });

    window.addEventListener("resize", scheduleMetrics);
    document.documentElement.setAttribute("data-ready", "1");
  }

  if (typeof window !== "undefined" && typeof document !== "undefined") {
    if (document.readyState === "loading") {
      document.addEventListener("DOMContentLoaded", initView);
    } else {
      initView();
    }
  }

  return {
    createMarkdown: createMarkdown,
    renderMarkdown: renderMarkdown
  };
});
