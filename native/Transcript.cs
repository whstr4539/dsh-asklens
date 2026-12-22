using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Web.Script.Serialization;

namespace DshSelect
{
    /// <summary>One semantic piece of the visible conversation.</summary>
    internal sealed class TranscriptBlock
    {
        public readonly string Kind;
        public readonly string Text;

        public TranscriptBlock(string kind, string text)
        {
            Kind = kind;
            Text = text ?? "";
        }
    }

    /// <summary>
    /// A snapshot of what the answer window should show. The WebView2 client
    /// renders Markdown with tables and KaTeX; the RTF writer is kept only as a
    /// fallback for Windows installations without the WebView2 runtime.
    /// </summary>
    internal sealed class TranscriptDocument
    {
        private readonly List<TranscriptBlock> _blocks = new List<TranscriptBlock>();

        public IList<TranscriptBlock> Blocks { get { return _blocks; } }

        public void AddLabel(string text) { _blocks.Add(new TranscriptBlock("label", text)); }
        public void AddPlain(string text) { _blocks.Add(new TranscriptBlock("plain", text)); }
        public void AddMarkdown(string text) { _blocks.Add(new TranscriptBlock("markdown", text)); }
        public void AddError(string text) { _blocks.Add(new TranscriptBlock("error", text)); }

        public string ToRtf(ThemePalette palette, int bodyFontPixels)
        {
            var rtf = new MarkdownRtf(palette, bodyFontPixels);
            for (int i = 0; i < _blocks.Count; i++)
            {
                TranscriptBlock block = _blocks[i];
                if (block.Kind == "label") rtf.AppendLabel(block.Text);
                else if (block.Kind == "plain") rtf.AppendPlain(block.Text);
                else if (block.Kind == "error") rtf.AppendError(block.Text);
                else rtf.AppendMarkdown(block.Text);
            }
            return rtf.Finish();
        }

        public string ToPayloadJson(JavaScriptSerializer serializer, ThemePalette palette, int revision)
        {
            var blocks = new object[_blocks.Count];
            for (int i = 0; i < _blocks.Count; i++)
            {
                blocks[i] = new Dictionary<string, object>
                {
                    { "kind", _blocks[i].Kind },
                    { "text", _blocks[i].Text }
                };
            }
            var theme = new Dictionary<string, object>
            {
                { "dark", palette.Dark },
                { "surface", Hex(palette.Surface) },
                { "surfaceSubtle", Hex(palette.SurfaceSubtle) },
                { "border", Hex(palette.Border) },
                { "text", Hex(palette.TextPrimary) },
                { "textSecondary", Hex(palette.TextSecondary) },
                { "muted", Hex(palette.TextMuted) },
                { "code", Hex(palette.CodeFg) },
                { "error", Hex(palette.ErrorFg) },
                { "brand", Hex(palette.Brand) },
                { "hover", Hex(palette.HoverBg) },
                { "accentSoft", Hex(palette.AccentSoft) }
            };
            var payload = new Dictionary<string, object>
            {
                { "type", "render" },
                { "revision", revision },
                { "theme", theme },
                { "blocks", blocks }
            };
            return serializer.Serialize(payload);
        }

        public string PlainTextForTests()
        {
            var text = new StringBuilder();
            for (int i = 0; i < _blocks.Count; i++)
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(_blocks[i].Text);
            }
            return text.ToString();
        }

        private static string Hex(Color color)
        {
            return "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
        }
    }
}
