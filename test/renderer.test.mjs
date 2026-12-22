import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../", import.meta.url));

function loadRenderer() {
  const context = { console, setTimeout, clearTimeout };
  context.globalThis = context;
  context.self = context;
  vm.createContext(context);
  for (const relative of [
    "native/renderer/vendor/markdown-it.min.js",
    "native/renderer/vendor/katex/katex.min.js",
    "native/renderer/vendor/katex/contrib/mhchem.min.js",
    "native/renderer/answer.js"
  ]) {
    vm.runInContext(fs.readFileSync(path.join(root, relative), "utf8"), context, { filename: relative });
  }
  return context.AskLensRenderer;
}

const renderer = loadRenderer();
const render = (markdown) => renderer.renderMarkdown(markdown);
const katexCount = (html) => (html.match(/class="katex(?:-display)?"/g) || []).length;

test("Markdown tables become real tables in a horizontally scrollable wrapper", () => {
  const html = render([
    "| 活动 | 最早开始 | 最迟开始 | 松弛 |",
    "| --- | ---: | ---: | ---: |",
    "| 2.4 | 81 | 93 | 12 |",
    "| 2.5 | 91 | 103 | 12 |"
  ].join("\n"));
  assert.match(html, /<div class="table-scroll"><table>/);
  assert.match(html, /<th>活动<\/th>/);
  assert.match(html, /<td[^>]*>81<\/td>/);
  assert.match(html, /<td[^>]*>103<\/td>/);
  assert.doesNotMatch(html, /\| ---/);
  assert.match(html, /<\/table><\/div>/);
});

test("inline, display and table-cell math use KaTeX", () => {
  const html = render([
    "行内 $E=mc^2$ 与 \\(a^2+b^2\\)。",
    "",
    "$$",
    "\\frac{-b \\pm \\sqrt{b^2-4ac}}{2a}",
    "$$",
    "",
    "\\[x_1 + x_2 = -\\frac{b}{a}\\]",
    "",
    "| 表达式 | 值 |",
    "| --- | --- |",
    "| $\\frac{1}{2}$ | $\\sqrt{2}$ |"
  ].join("\n"));
  assert.doesNotMatch(html, /math-error/);
  assert.match(html, /class="katex-display"/);
  assert.match(html, /<td><span class="katex">/);
  assert.ok(katexCount(html) >= 5, "inline and display expressions all render");
  assert.doesNotMatch(html, /\\frac\{-b/);
});

test("chemistry formulas render without an extension error", () => {
  const html = render("$$\\ce{2H2 + O2 -> 2H2O}$$\n\n化学式 $\\ce{H2O}$");
  assert.doesNotMatch(html, /math-error/);
  assert.match(html, /class="katex"/);
  assert.match(html, /class="katex-display"/);
});

test("math delimiters inside code are left as code", () => {
  const html = render("`$x^2$`\n\n```latex\n$\\frac{1}{2}$\n$$\n```");
  assert.doesNotMatch(html, /class="katex/);
  assert.match(html, /<code>\$x\^2\$<\/code>/);
  assert.match(html, /<pre><code class="language-latex">/);
});

test("raw HTML and unsafe links stay escaped", () => {
  const html = render("<script>alert(1)</script>\n\n[bad](javascript:alert(1)) [ok](https://example.com)");
  assert.doesNotMatch(html, /<script>alert/);
  assert.match(html, /&lt;script&gt;alert\(1\)&lt;\/script&gt;/);
  assert.doesNotMatch(html, /href="javascript:/);
  assert.match(html, /href="https:\/\/example\.com"/);
});

test("remote Markdown images become links instead of automatic image requests", () => {
  const html = render("![示意图](https://example.com/chart.png)");
  assert.doesNotMatch(html, /<img\b/);
  assert.match(html, /class="image-link" href="https:\/\/example\.com\/chart\.png"[^>]*>示意图<\/a>/);
});

test("invalid TeX falls back to escaped source instead of breaking the answer", () => {
  const html = render("$$\\frac{1}{$$");
  assert.match(html, /class="math-error"/);
  assert.match(html, /\\frac\{1\}\{/);
});
