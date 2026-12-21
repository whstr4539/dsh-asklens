using System;
using System.Drawing;
using System.Text;

namespace DshSelect
{
    /// <summary>
    /// Builds one RTF document for the whole transcript. Assistant answers are
    /// parsed as Markdown; source text and user questions stay plain.
    /// </summary>
    internal sealed class MarkdownRtf
    {
        private readonly StringBuilder _text = new StringBuilder(2048);
        private readonly int _baseHalfPoints;
        private readonly int _codeHalfPoints;

        public MarkdownRtf(ThemePalette palette, int bodyFontPixels)
        {
            // bodyFontPixels is a logical 96-DPI size. RTF half-points follow
            // the display DPI automatically, unlike our GDI pixel fonts.
            _baseHalfPoints = MapPixelsToHalfPoints(bodyFontPixels);
            _codeHalfPoints = Math.Max(16, _baseHalfPoints - 2);

            _text.Append(@"{\rtf1\ansi\ansicpg65001\deff0\nouicompat");
            _text.Append(@"{\fonttbl{\f0\fnil\fcharset134 Microsoft YaHei UI;}{\f1\fmodern\fcharset0 Consolas;}}");
            _text.Append(@"{\colortbl ;");
            _text.Append(ColorRtf(palette.TextPrimary));  // cf1
            _text.Append(ColorRtf(palette.TextSecondary)); // cf2
            _text.Append(ColorRtf(palette.TextMuted));     // cf3
            _text.Append(ColorRtf(palette.CodeFg));        // cf4
            _text.Append(ColorRtf(palette.ErrorFg));       // cf5
            _text.Append("}");
            _text.Append(@"\viewkind4\uc1");
        }

        public void AppendLabel(string text)
        {
            _text.Append(@"\pard\sl212\slmult1\sb110\sa18\f0\fs").Append(_baseHalfPoints).Append(@"\cf3\b ");
            AppendEscaped(_text, text ?? "");
            _text.Append(@"\b0\par");
        }

        public void AppendPlain(string text)
        {
            _text.Append(@"\pard\sl212\slmult1\sa34\f0\fs").Append(_baseHalfPoints).Append(@"\cf1 ");
            AppendEscaped(_text, text ?? "");
            _text.Append(@"\par");
        }

        public void AppendError(string text)
        {
            _text.Append(@"\pard\sl212\slmult1\sa34\f0\fs").Append(_baseHalfPoints).Append(@"\cf5 ");
            AppendEscaped(_text, text ?? "");
            _text.Append(@"\par");
        }

        public void AppendMarkdown(string markdown)
        {
            if (string.IsNullOrEmpty(markdown)) return;
            string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            if (normalized.Length == 0) return;

            string[] lines = normalized.Split('\n');
            bool inCode = false;
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("```"))
                {
                    inCode = !inCode;
                    continue;
                }
                if (inCode)
                {
                    AppendCodeLine(line);
                    continue;
                }
                if (trimmed.Length == 0)
                {
                    _text.Append(@"\pard\sl70\slmult1\sa0\f0\fs").Append(Math.Max(8, _baseHalfPoints - 12)).Append(" \\par");
                    continue;
                }
                if (IsHorizontalRule(trimmed))
                {
                    _text.Append(@"\pard\sl120\slmult1\sa30\f0\fs").Append(_baseHalfPoints).Append(@"\cf3 ");
                    AppendEscaped(_text, new string('\u2500', 28));
                    _text.Append(@"\par");
                    continue;
                }

                int headingLevel = HeadingLevel(trimmed);
                if (headingLevel > 0)
                {
                    string heading = trimmed.Substring(headingLevel + 1);
                    int size = _baseHalfPoints + Math.Min(3, 4 - headingLevel);
                    _text.Append(@"\pard\sl208\slmult1\sb50\sa26\f0\fs").Append(size).Append(@"\cf1{\b ");
                    AppendInline(heading, size);
                    _text.Append(@"}");
                    _text.Append(@"\par");
                    continue;
                }

                if (trimmed.StartsWith(">"))
                {
                    string quote = trimmed.Substring(1);
                    if (quote.StartsWith(" ")) quote = quote.Substring(1);
                    _text.Append(@"\pard\li150\sl212\slmult1\sa30\f0\fs").Append(_baseHalfPoints).Append(@"\cf2 ");
                    AppendInline(quote, _baseHalfPoints);
                    _text.Append(@"\par");
                    continue;
                }

                if (IsBullet(trimmed))
                {
                    int indent = line.Length - trimmed.Length;
                    _text.Append(@"\pard\li").Append(180 + Math.Min(360, indent * 40))
                        .Append(@"\fi-130\sl212\slmult1\sa22\f0\fs").Append(_baseHalfPoints).Append(@"\cf1 \u8226?  ");
                    AppendInline(trimmed.Substring(2), _baseHalfPoints);
                    _text.Append(@"\par");
                    continue;
                }

                int orderedMarker;
                if (IsOrderedList(trimmed, out orderedMarker))
                {
                    int indent = line.Length - trimmed.Length;
                    _text.Append(@"\pard\li").Append(190 + Math.Min(360, indent * 40))
                        .Append(@"\fi-150\sl212\slmult1\sa22\f0\fs").Append(_baseHalfPoints).Append(@"\cf1 ");
                    AppendInline(trimmed, _baseHalfPoints);
                    _text.Append(@"\par");
                    continue;
                }

                // Tables and other preformatted pipe rows remain readable; only
                // the Markdown separator row is removed.
                if (IsTableSeparator(trimmed))
                {
                    continue;
                }

                _text.Append(@"\pard\sl212\slmult1\sa34\f0\fs").Append(_baseHalfPoints).Append(@"\cf1 ");
                AppendInline(line, _baseHalfPoints);
                _text.Append(@"\par");
            }
        }

        public string Finish()
        {
            _text.Append("}");
            return _text.ToString();
        }

        private void AppendCodeLine(string line)
        {
            _text.Append(@"\pard\li140\sl200\slmult1\sa8\f1\fs").Append(_codeHalfPoints).Append(@"\cf4 ");
            AppendEscaped(_text, line ?? "");
            _text.Append(@"\par");
        }

        private void AppendInline(string line, int baseHalfPoints)
        {
            if (string.IsNullOrEmpty(line)) return;
            int i = 0;
            while (i < line.Length)
            {
                char ch = line[i];

                if (ch == '\\' && i + 1 < line.Length)
                {
                    AppendEscapedChar(_text, line[i + 1]);
                    i += 2;
                    continue;
                }

                if (ch == '`')
                {
                    int end = line.IndexOf('`', i + 1);
                    if (end > i + 1)
                    {
                        _text.Append(@"{\f1\fs").Append(Math.Max(15, baseHalfPoints - 1)).Append(@"\cf4\b0 ");
                        AppendEscaped(_text, line.Substring(i + 1, end - i - 1));
                        _text.Append("}");
                        i = end + 1;
                        continue;
                    }
                }

                if (ch == '[')
                {
                    int labelEnd = line.IndexOf(']', i + 1);
                    if (labelEnd > i + 1 && labelEnd + 1 < line.Length && line[labelEnd + 1] == '(')
                    {
                        int urlEnd = line.IndexOf(')', labelEnd + 2);
                        if (urlEnd > labelEnd + 2)
                        {
                            string label = line.Substring(i + 1, labelEnd - i - 1);
                            string url = line.Substring(labelEnd + 2, urlEnd - labelEnd - 2);
                            _text.Append(@"{\ul\cf4 ");
                            AppendEscaped(_text, label);
                            _text.Append("}");
                            if (!string.Equals(label, url, StringComparison.OrdinalIgnoreCase))
                            {
                                _text.Append(@"{\cf3 (");
                                AppendEscaped(_text, url);
                                _text.Append(")}");
                            }
                            i = urlEnd + 1;
                            continue;
                        }
                    }
                }

                if (i + 1 < line.Length && ch == '*' && line[i + 1] == '*')
                {
                    int end = line.IndexOf("**", i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        _text.Append(@"{\b ");
                        AppendInline(line.Substring(i + 2, end - i - 2), baseHalfPoints);
                        _text.Append("}");
                        i = end + 2;
                        continue;
                    }
                }

                if (ch == '*' && i + 1 < line.Length && line[i + 1] != ' ' && line[i + 1] != '*')
                {
                    int end = line.IndexOf('*', i + 1);
                    if (end > i + 1 && line[end - 1] != ' ')
                    {
                        _text.Append(@"{\i ");
                        AppendInline(line.Substring(i + 1, end - i - 1), baseHalfPoints);
                        _text.Append("}");
                        i = end + 1;
                        continue;
                    }
                }

                if (i + 1 < line.Length && ch == '~' && line[i + 1] == '~')
                {
                    int end = line.IndexOf("~~", i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        _text.Append(@"{\strike ");
                        AppendInline(line.Substring(i + 2, end - i - 2), baseHalfPoints);
                        _text.Append("}");
                        i = end + 2;
                        continue;
                    }
                }

                int next = i + 1;
                while (next < line.Length)
                {
                    char candidate = line[next];
                    if (candidate == '`' || candidate == '*' || candidate == '[' || candidate == '~' || candidate == '\\') break;
                    next++;
                }
                AppendEscaped(_text, line.Substring(i, next - i));
                i = next;
            }
        }

        private static bool IsBullet(string trimmed)
        {
            return trimmed.Length >= 2 &&
                (trimmed[0] == '-' || trimmed[0] == '*' || trimmed[0] == '+') &&
                trimmed[1] == ' ';
        }

        private static int HeadingLevel(string trimmed)
        {
            int count = 0;
            while (count < trimmed.Length && count < 6 && trimmed[count] == '#') count++;
            if (count == 0 || count >= trimmed.Length || trimmed[count] != ' ') return 0;
            return count;
        }

        private static bool IsHorizontalRule(string trimmed)
        {
            if (trimmed.Length < 3) return false;
            char marker = trimmed[0];
            if (marker != '-' && marker != '*' && marker != '_') return false;
            int count = 0;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch == marker) count++;
                else if (ch != ' ' && ch != '\t') return false;
            }
            return count >= 3;
        }

        private static bool IsOrderedList(string trimmed, out int markerLength)
        {
            markerLength = 0;
            int i = 0;
            while (i < trimmed.Length && i < 4 && trimmed[i] >= '0' && trimmed[i] <= '9') i++;
            if (i == 0 || i >= trimmed.Length - 1) return false;
            if ((trimmed[i] != '.' && trimmed[i] != ')') || trimmed[i + 1] != ' ') return false;
            markerLength = i + 2;
            return true;
        }

        private static bool IsTableSeparator(string trimmed)
        {
            if (trimmed.IndexOf('-') < 0 || trimmed.IndexOf('|') < 0) return false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch != '|' && ch != '-' && ch != ':' && ch != ' ' && ch != '\t') return false;
            }
            return true;
        }

        private static int MapPixelsToHalfPoints(int pixels)
        {
            return Math.Max(16, Math.Min(64, (int)Math.Round(pixels * 1.5)));
        }

        private static string ColorRtf(Color color)
        {
            return "\\red" + color.R + "\\green" + color.G + "\\blue" + color.B + ";";
        }

        private static void AppendEscaped(StringBuilder builder, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            for (int i = 0; i < text.Length; i++) AppendEscapedChar(builder, text[i]);
        }

        private static void AppendEscapedChar(StringBuilder builder, char ch)
        {
            if (ch == '\\' || ch == '{' || ch == '}')
            {
                builder.Append('\\').Append(ch);
            }
            else if (ch == '\t')
            {
                builder.Append(@"\tab ");
            }
            else if (ch >= 0x20 && ch <= 0x7E)
            {
                builder.Append(ch);
            }
            else if (ch == '\n')
            {
                builder.Append(@"\line ");
            }
            else
            {
                short signed = unchecked((short)ch);
                builder.Append(@"\u").Append(signed).Append('?');
            }
        }
    }
}
