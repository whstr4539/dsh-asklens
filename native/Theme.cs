using System;
using System.Drawing;

namespace DshSelect
{
    // Shared colors for the lightweight selection toolbar and answer window.
    internal sealed class ThemePalette
    {
        public readonly bool Dark;
        public readonly Color Surface;
        public readonly Color SurfaceSubtle;
        public readonly Color Border;
        public readonly Color TextPrimary;
        public readonly Color TextSecondary;
        public readonly Color TextMuted;
        public readonly Color CodeFg;
        public readonly Color ErrorFg;
        public readonly Color Brand;
        public readonly Color Accent;
        public readonly Color AccentSoft;
        public readonly Color HoverBg;

        public ThemePalette(bool dark)
        {
            Dark = dark;
            Surface = dark ? Gray(29) : Gray(255);
            SurfaceSubtle = dark ? Gray(38) : Gray(247);
            Border = dark ? Gray(62) : Gray(225);
            TextPrimary = dark ? Gray(245) : Gray(24);
            TextSecondary = dark ? Gray(212) : Gray(60);
            TextMuted = dark ? Gray(174) : Gray(101);
            CodeFg = TextSecondary;
            ErrorFg = TextPrimary;
            Brand = dark ? Color.FromArgb(104, 203, 255) : Color.FromArgb(18, 106, 174);
            Accent = TextPrimary;
            AccentSoft = dark ? Gray(52) : Gray(241);
            HoverBg = dark ? Gray(50) : Gray(241);
        }

        private static Color Gray(int level) { return Color.FromArgb(level, level, level); }
    }
}
