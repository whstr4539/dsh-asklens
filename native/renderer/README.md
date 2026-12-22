# Local answer renderer

The answer window loads these files through a WebView2 virtual host backed by
the local `renderer` directory. Nothing is fetched from a CDN.

- [markdown-it](https://github.com/markdown-it/markdown-it) **15.2.0** (MIT) —
  `vendor/markdown-it.min.js`
- [KaTeX](https://katex.org/) **0.19.1** (MIT) — `vendor/katex/katex.min.js`,
  `katex.min.css`, the `mhchem` extension and the `woff2` fonts

`answer.js` adds the math delimiters (`$...$`, `$$...$$`, `\(...\)`,
`\[...\]`) and wraps tables in a horizontal-scroll container. Raw HTML is
disabled in markdown-it; KaTeX is rendered with `trust: false`. Markdown
images become links/alt text and the CSP blocks image requests, so an answer
cannot trigger third-party fetches.

The upstream license files are included beside the vendor files.
