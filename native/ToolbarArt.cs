using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DshSelect
{
    // GDI+ shapes and controls shared by the selection toolbar.
    internal static class ToolbarShapes
    {
        public static GraphicsPath CreateRoundedRectangle(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float diameter = Math.Max(0f, radius * 2f);
            if (diameter > bounds.Width) diameter = bounds.Width;
            if (diameter > bounds.Height) diameter = bounds.Height;
            if (diameter <= 0f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180f, 90f);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270f, 90f);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0f, 90f);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90f, 90f);
            path.CloseFigure();
            return path;
        }
    }

    // Flat button whose window region follows its pill shape, so hover and
    // pressed backgrounds keep the rounded silhouette.
    internal sealed class PillButton : Button
    {
        public PillButton()
        {
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            FlatAppearance.BorderSize = 0;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width <= 0 || Height <= 0) return;
            float radius = Math.Min(Width, Height) / 2f;
            using (var path = ToolbarShapes.CreateRoundedRectangle(new RectangleF(0, 0, Width, Height), radius))
            {
                Region previous = Region;
                Region = new Region(path);
                if (previous != null) previous.Dispose();
            }
        }
    }

    // Small line-art robot head shown at the leading edge of the toolbar.
    internal sealed class RobotHeadLogo : Control
    {
        private readonly ThemePalette _palette;
        private readonly float _scale;

        public RobotHeadLogo(ThemePalette palette, float scale)
        {
            _palette = palette;
            _scale = scale;
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = palette.Surface;
            TabStop = false;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "AskLens 机器人图标";
            Size = new Size(NativeMethods.Scale(30, scale), NativeMethods.Scale(30, scale));
            Margin = new Padding(NativeMethods.Scale(2, scale), 0, NativeMethods.Scale(3, scale), 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(_palette.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float margin = NativeMethods.Scale(2, _scale);
            float side = Math.Min(ClientSize.Width, ClientSize.Height) - margin * 2f;
            if (side <= 1f) return;
            float left = (ClientSize.Width - side) / 2f;
            float top = (ClientSize.Height - side) / 2f;

            GraphicsState state = g.Save();
            g.TranslateTransform(left, top);
            g.ScaleTransform(side / 24f, side / 24f);

            // Helmet outline.
            using (var head = new GraphicsPath())
            {
                head.StartFigure();
                head.AddBezier(7.2f, 5.2f, 7.0f, 2.9f, 17.0f, 2.9f, 16.8f, 5.2f);
                head.AddLine(new PointF(16.8f, 5.2f), new PointF(17.7f, 13.3f));
                head.AddBezier(17.7f, 13.3f, 18.0f, 15.8f, 14.8f, 18.0f, 13.2f, 20.2f);
                head.AddLine(new PointF(13.2f, 20.2f), new PointF(10.8f, 20.2f));
                head.AddBezier(10.8f, 20.2f, 9.2f, 18.0f, 6.0f, 15.8f, 6.3f, 13.3f);
                head.CloseFigure();
                using (var pen = new Pen(_palette.TextPrimary, 1.35f))
                {
                    pen.LineJoin = LineJoin.Round;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawPath(pen, head);
                }
            }

            // Angled faceplate outline.
            using (var mask = new GraphicsPath())
            {
                mask.AddLines(new PointF[]
                {
                    new PointF(8.5f, 6.6f),
                    new PointF(15.5f, 6.6f),
                    new PointF(16.4f, 12.6f),
                    new PointF(13.5f, 17.4f),
                    new PointF(10.5f, 17.4f),
                    new PointF(7.6f, 12.6f)
                });
                mask.CloseFigure();
                using (var pen = new Pen(Color.FromArgb(175, _palette.Brand), 0.82f))
                {
                    pen.LineJoin = LineJoin.Round;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawPath(pen, mask);
                }
            }

            // Side ear pieces.
            using (var leftEar = ToolbarShapes.CreateRoundedRectangle(new RectangleF(3.6f, 9.4f, 2.0f, 5.2f), 0.9f))
            using (var rightEar = ToolbarShapes.CreateRoundedRectangle(new RectangleF(18.4f, 9.4f, 2.0f, 5.2f), 0.9f))
            using (var pen = new Pen(_palette.TextSecondary, 1.1f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawPath(pen, leftEar);
                g.DrawPath(pen, rightEar);
            }

            // Top antenna and emitter dot.
            using (var pen = new Pen(_palette.TextPrimary, 1.1f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, 12f, 3.5f, 12f, 1.6f);
            }
            using (var brush = new SolidBrush(_palette.Brand))
            {
                g.FillEllipse(brush, 11.15f, 0.25f, 1.7f, 1.7f);
            }

            // Glowing eye slits.
            using (var brush = new SolidBrush(_palette.Brand))
            {
                g.FillPolygon(brush, new PointF[]
                {
                    new PointF(8.6f, 10.1f),
                    new PointF(11.2f, 10.8f),
                    new PointF(10.7f, 12.2f),
                    new PointF(8.2f, 11.4f)
                });
                g.FillPolygon(brush, new PointF[]
                {
                    new PointF(15.4f, 10.1f),
                    new PointF(12.8f, 10.8f),
                    new PointF(13.3f, 12.2f),
                    new PointF(15.8f, 11.4f)
                });
            }

            // Faceplate ridge and mouth slot.
            using (var ridge = new Pen(Color.FromArgb(185, _palette.TextPrimary), 0.78f))
            {
                ridge.StartCap = LineCap.Round;
                ridge.EndCap = LineCap.Round;
                g.DrawLine(ridge, 12f, 8.3f, 12f, 13.8f);
            }
            using (var mouth = new Pen(_palette.Brand, 0.86f))
            {
                mouth.StartCap = LineCap.Round;
                mouth.EndCap = LineCap.Round;
                g.DrawLine(mouth, 10.5f, 15.2f, 13.5f, 15.2f);
            }

            g.Restore(state);
        }
    }
}
