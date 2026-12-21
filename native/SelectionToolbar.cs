using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DshSelect
{
    /// <summary>
    /// Small, top-most toolbar with two text buttons (问AI, 翻译) and a gear
    /// that opens the plugin settings.
    /// </summary>
    internal sealed class SelectionToolbarForm : Form
    {
        private readonly Action<string, string, string, Point> _onChoose;
        private readonly Action _onSettings;
        private readonly ThemePalette _palette;
        private readonly float _scale;
        private readonly Button _ask;
        private readonly Button _translate;
        private readonly Button _settings;
        private readonly FlowLayoutPanel _row;
        private readonly RobotHeadLogo _logo;

        private string _selectedText = "";
        private string _selectedImagePath = "";
        private Point _anchor;

        public SelectionToolbarForm(HelperConfig config, Action<string, string, string, Point> onChoose)
            : this(config, onChoose, null)
        {
        }

        public SelectionToolbarForm(HelperConfig config, Action<string, string, string, Point> onChoose, Action onSettings)
        {
            _onChoose = onChoose;
            _onSettings = onSettings;
            _palette = new ThemePalette(config.ResolveDarkMode());
            _scale = NativeMethods.GetDpiScale(IntPtr.Zero);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = _palette.Border;
            Padding = new Padding(Px(1));
            Location = new Point(-32000, -32000);

            _row = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = _palette.Surface,
                Padding = new Padding(Px(5), Px(4), Px(5), Px(4)),
                Margin = Padding.Empty
            };
            Controls.Add(_row);

            _logo = new RobotHeadLogo(_palette, _scale);
            _row.Controls.Add(_logo);

            var logoDivider = new Panel
            {
                Size = new Size(Px(1), Px(18)),
                BackColor = _palette.Border,
                Margin = new Padding(0, Px(5), Px(6), Px(5))
            };
            _row.Controls.Add(logoDivider);

            _ask = MakeButton("问AI");
            _translate = MakeButton("翻译");
            _settings = MakeButton("⚙");
            _ask.AccessibleName = "问AI";
            _translate.AccessibleName = "翻译";
            _settings.AccessibleName = "设置";
            _settings.Font = new Font("Segoe UI Symbol", 16f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _settings.ForeColor = _palette.TextSecondary;
            _settings.MinimumSize = new Size(Px(36), Px(32));
            _settings.Padding = new Padding(Px(5), 0, Px(5), 0);
            _ask.Click += (s, e) => Choose("ask");
            _translate.Click += (s, e) => Choose("translate");
            _settings.Click += (s, e) => OpenSettings();
            _row.Controls.Add(_ask);
            _row.Controls.Add(_translate);
            var separator = new Panel
            {
                Size = new Size(Px(1), Px(18)),
                BackColor = _palette.Border,
                Margin = new Padding(Px(5), Px(5), Px(5), Px(5))
            };
            _row.Controls.Add(separator);
            _row.Controls.Add(_settings);

            Deactivate += (s, e) =>
            {
                if (Visible) HideAndClear();
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width <= 0 || Height <= 0) return;
            float radius = Math.Min(Height, Px(28)) / 2f;
            using (var path = ToolbarShapes.CreateRoundedRectangle(new RectangleF(0, 0, Width, Height), radius))
            {
                var previous = Region;
                Region = new Region(path);
                if (previous != null) previous.Dispose();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                HideAndClear();
                e.Handled = true;
            }
        }

        private int Px(int value) { return NativeMethods.Scale(value, _scale); }

        private Button MakeButton(string text)
        {
            var button = new PillButton
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(Px(56), Px(32)),
                BackColor = _palette.SurfaceSubtle,
                ForeColor = _palette.TextPrimary,
                Font = new Font("Microsoft YaHei UI", 13f * _scale, FontStyle.Bold, GraphicsUnit.Pixel),
                Padding = new Padding(Px(10), Px(3), Px(10), Px(3)),
                Margin = new Padding(Px(1), 0, Px(1), 0),
                TabStop = false,
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.MouseOverBackColor = _palette.HoverBg;
            button.FlatAppearance.MouseDownBackColor = _palette.AccentSoft;
            return button;
        }

        public void ShowForSelection(string text, Point anchor, bool preferAbove)
        {
            _selectedText = text ?? "";
            _selectedImagePath = "";
            ShowAt(anchor, preferAbove);
        }

        public void ShowForImage(string imagePath, Point anchor, bool preferAbove)
        {
            _selectedText = "";
            _selectedImagePath = imagePath ?? "";
            ShowAt(anchor, preferAbove);
        }

        private void ShowAt(Point anchor, bool preferAbove)
        {
            _anchor = anchor;
            if (Visible) Hide();

            PerformLayout();
            Show();
            int x = anchor.X - Width / 2;
            int y = preferAbove ? anchor.Y - Height - Px(14) : anchor.Y + Px(14);
            var area = Screen.FromPoint(anchor).WorkingArea;
            x = Math.Max(area.Left + Px(8), Math.Min(x, area.Right - Width - Px(8)));
            y = Math.Max(area.Top + Px(8), Math.Min(y, area.Bottom - Height - Px(8)));
            Location = new Point(x, y);
        }

        public void HideAndClear()
        {
            _selectedText = "";
            _selectedImagePath = "";
            if (Visible) Hide();
        }

        public bool ContainsScreenPoint(Point screenPoint)
        {
            return Visible && Bounds.Contains(screenPoint);
        }

        internal Button AskButtonForTest { get { return _ask; } }
        internal Button TranslateButtonForTest { get { return _translate; } }
        internal Button SettingsButtonForTest { get { return _settings; } }
        internal RobotHeadLogo LogoForTest { get { return _logo; } }
        internal void SetSelectionForTest(string text, Point anchor)
        {
            _selectedText = text ?? "";
            _selectedImagePath = "";
            _anchor = anchor;
        }

        internal void SetImageForTest(string imagePath, Point anchor)
        {
            _selectedText = "";
            _selectedImagePath = imagePath ?? "";
            _anchor = anchor;
        }

        private void Choose(string action)
        {
            if (string.IsNullOrEmpty(_selectedText) && string.IsNullOrEmpty(_selectedImagePath)) return;
            string text = _selectedText;
            string imagePath = _selectedImagePath;
            Point anchor = _anchor;
            HideAndClear();
            _onChoose(action, text, imagePath, anchor);
        }

        private void OpenSettings()
        {
            HideAndClear();
            if (_onSettings != null) _onSettings();
        }
    }
}
