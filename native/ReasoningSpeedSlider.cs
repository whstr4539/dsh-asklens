using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DshSelect
{
    /// <summary>
    /// A compact track over the model's advertised reasoning-effort tiers.
    /// The model does not expose a continuous numeric speed, so the slider
    /// deliberately snaps to every tier it actually supports.
    /// </summary>
    internal sealed class ReasoningSpeedSlider : Control
    {
        private readonly ThemePalette _palette;
        private readonly float _scale;
        private List<HelperEffort> _options = new List<HelperEffort>();
        private int _selectedIndex = -1;
        private int _hoverIndex = -1;
        private bool _dragging;

        public event EventHandler SelectedIndexChanged;

        public ReasoningSpeedSlider(ThemePalette palette, float scale)
        {
            _palette = palette;
            _scale = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            BackColor = palette.Surface;
            TabStop = true;
            AccessibleRole = AccessibleRole.Slider;
            AccessibleName = "思考速度";
            AccessibleDescription = "左右键或拖动调整思考强度。档位越靠左越快，越靠右思考越深。";
            MinimumSize = new Size(Px(160), Px(30));
            Height = Px(32);
            Margin = new Padding(Px(2), 0, Px(2), 0);
            Enabled = false;
        }

        private int Px(int value) { return NativeMethods.Scale(value, _scale); }
        private int Px(float value) { return NativeMethods.Scale((int)Math.Round(value), _scale); }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set { SetSelectedIndex(value, true); }
        }

        public string SelectedEffortId
        {
            get
            {
                if (_selectedIndex < 0 || _selectedIndex >= _options.Count) return "";
                return _options[_selectedIndex].Id ?? "";
            }
        }

        public HelperEffort SelectedEffort
        {
            get
            {
                if (_selectedIndex < 0 || _selectedIndex >= _options.Count) return null;
                return _options[_selectedIndex];
            }
        }

        public void SetOptions(IList<HelperEffort> options, string selectedId)
        {
            _options = new List<HelperEffort>();
            if (options != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    HelperEffort effort = options[i];
                    if (effort != null && !string.IsNullOrWhiteSpace(effort.Id)) _options.Add(effort);
                }
            }
            Enabled = _options.Count > 1;
            int selected = 0;
            if (!string.IsNullOrEmpty(selectedId))
            {
                for (int i = 0; i < _options.Count; i++)
                {
                    if (string.Equals(_options[i].Id, selectedId, StringComparison.OrdinalIgnoreCase))
                    {
                        selected = i;
                        break;
                    }
                }
            }
            _selectedIndex = _options.Count == 0 ? -1 : selected;
            _hoverIndex = -1;
            Invalidate();
        }

        private void SetSelectedIndex(int value, bool notify)
        {
            if (_options.Count == 0) value = -1;
            else if (value < 0) value = 0;
            else if (value >= _options.Count) value = _options.Count - 1;
            if (value == _selectedIndex) return;
            _selectedIndex = value;
            Invalidate();
            if (notify)
            {
                EventHandler handler = SelectedIndexChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        private int IndexAt(int x)
        {
            int count = _options.Count;
            if (count <= 1) return 0;
            int x0 = Px(11);
            int x1 = Math.Max(x0 + 1, Width - Px(11));
            double fraction = (double)(x - x0) / (double)(x1 - x0);
            if (fraction < 0) fraction = 0;
            if (fraction > 1) fraction = 1;
            return (int)Math.Round(fraction * (count - 1), MidpointRounding.AwayFromZero);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left || _options.Count == 0) return;
            Focus();
            _dragging = true;
            Capture = true;
            SetSelectedIndex(IndexAt(e.X), true);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Enabled || _options.Count == 0) return;
            if (_dragging)
            {
                SetSelectedIndex(IndexAt(e.X), true);
                return;
            }
            int hover = IndexAt(e.X);
            if (hover != _hoverIndex)
            {
                _hoverIndex = hover;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) _dragging = false;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex >= 0)
            {
                _hoverIndex = -1;
                Invalidate();
            }
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Left || key == Keys.Right || key == Keys.Home || key == Keys.End) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled || _options.Count == 0) return;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down)
            {
                SetSelectedIndex(_selectedIndex - 1, true);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up)
            {
                SetSelectedIndex(_selectedIndex + 1, true);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Home)
            {
                SetSelectedIndex(0, true);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.End)
            {
                SetSelectedIndex(_options.Count - 1, true);
                e.Handled = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int count = _options.Count;
            if (count == 0) return;

            int x0 = Px(11);
            int x1 = Math.Max(x0 + 1, Width - Px(11));
            int y = Height / 2;
            int selected = _selectedIndex < 0 ? 0 : _selectedIndex;
            int selectedX = count == 1 ? x0 : x0 + (int)Math.Round((double)(x1 - x0) * selected / (count - 1));
            Color track = Enabled ? _palette.Border : _palette.SurfaceSubtle;
            Color accent = Enabled ? _palette.Brand : _palette.TextMuted;

            using (var trackPen = new Pen(track, Px(4)))
            {
                trackPen.StartCap = LineCap.Round;
                trackPen.EndCap = LineCap.Round;
                g.DrawLine(trackPen, x0, y, x1, y);
            }
            if (selected > 0 && x1 > x0)
            {
                using (var fillPen = new Pen(accent, Px(4)))
                {
                    fillPen.StartCap = LineCap.Round;
                    fillPen.EndCap = LineCap.Round;
                    g.DrawLine(fillPen, x0, y, selectedX, y);
                }
            }

            for (int i = 0; i < count; i++)
            {
                int x = count == 1 ? x0 : x0 + (int)Math.Round((double)(x1 - x0) * i / (count - 1));
                bool active = i == selected;
                float radius = active ? 6.0f : (i == _hoverIndex ? 5.0f : 4.2f);
                float r = Px(radius);
                RectangleF bubble = new RectangleF(x - r, y - r, r * 2, r * 2);
                using (var fill = new SolidBrush(active ? accent : _palette.Surface))
                {
                    g.FillEllipse(fill, bubble);
                }
                using (var outline = new Pen(active ? accent : (i == _hoverIndex ? _palette.TextMuted : _palette.Border), Px(active && Enabled ? 2 : 1)))
                {
                    g.DrawEllipse(outline, bubble);
                }
                if (active && Enabled)
                {
                    float inner = Px(1.8f);
                    RectangleF dot = new RectangleF(x - inner, y - inner, inner * 2, inner * 2);
                    using (var dotBrush = new SolidBrush(_palette.Surface)) g.FillEllipse(dotBrush, dot);
                }
            }

            if (Focused && ShowFocusCues)
            {
                Rectangle focus = new Rectangle(Px(2), Px(2), Math.Max(0, Width - Px(5)), Math.Max(0, Height - Px(5)));
                ControlPaint.DrawFocusRectangle(g, focus);
            }
        }
    }
}
