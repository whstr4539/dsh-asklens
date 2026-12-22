using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace DshSelect
{
    /// <summary>
    /// One conversation window. "问AI" always keeps a follow-up input at the
    /// bottom; "翻译" is a simple one-shot answer window.
    /// </summary>
    internal sealed class AnswerWindow : Form
    {
        private const string AskAction = "ask";
        private const string TranslateAction = "translate";
        private const int MaxTurns = 32;
        private const int MaxQuestionLength = 4000;

        private sealed class Turn
        {
            public string Question;
            public string Answer;
            public string Provider;
            public string Model;
        }

        private readonly HelperConfig _config;
        private readonly ThemePalette _palette;
        private readonly float _scale;
        private readonly string _action;
        private readonly string _selectedText;
        private readonly string _imagePath;
        private readonly bool _truncated;
        private readonly bool _isAsk;
        private readonly bool _isImage;
        private readonly int _imageWidth;
        private readonly int _imageHeight;
        private readonly Action<Dictionary<string, object>> _send;
        private readonly Action<AnswerWindow> _closed;

        private readonly Label _status;
        private readonly Button _copy;
        private readonly Button _save;
        private readonly Button _stop;
        private readonly Button _sendButton;
        private readonly AnswerView _transcript;
        private readonly TextBox _input;
        private readonly FlowLayoutPanel _actions;
        private readonly TableLayoutPanel _composer;
        private readonly TableLayoutPanel _speedRow;
        private readonly ReasoningSpeedSlider _effortSlider;
        private readonly Label _effortValue;
        private readonly Button _defaultEffortButton;
        private readonly System.Windows.Forms.Timer _renderTimer;
        private readonly Font _bodyFont;
        private readonly Font _smallFont;
        private readonly int _bodyFontPixels;

        private readonly List<Turn> _turns = new List<Turn>();
        private readonly StringBuilder _currentAnswer = new StringBuilder();

        private string _runRequestId = "";
        private string _workspaceRequestId = "";
        private string _saveRequestId = "";
        private string _saveId = "";
        private string _savedId = "";
        private string _saveTargetLabel = "";
        private string _pendingQuestion = "";
        private string _lastError = "";
        private string _statusText = "";
        private bool _pendingFollowup;
        private bool _streaming;
        private bool _saving;
        private bool _wiped;
        private bool _userResized;
        private bool _updatingSpeed;
        private string _effortOverride = "";
        private string _requestEffort = "";
        private string _routeProvider = "";
        private string _routeModel = "";
        private string _routeEffortForDisplay = "";

        public AnswerWindow(
            HelperConfig config,
            string action,
            string selectedText,
            bool truncated,
            Point anchor,
            bool preferAbove,
            Action<Dictionary<string, object>> send,
            Action<AnswerWindow> closed,
            string imagePath = null,
            int imageWidth = 0,
            int imageHeight = 0)
        {
            _config = config;
            _action = action == TranslateAction ? TranslateAction : AskAction;
            _isAsk = _action == AskAction;
            _selectedText = selectedText ?? "";
            _imagePath = imagePath ?? "";
            _isImage = _imagePath.Length > 0;
            _imageWidth = imageWidth;
            _imageHeight = imageHeight;
            _truncated = truncated;
            _send = send;
            _closed = closed;
            _palette = new ThemePalette(config.ResolveDarkMode());
            _scale = NativeMethods.GetDpiScale(IntPtr.Zero);

            Text = (_isAsk ? "问AI" : "翻译") + (_isImage ? " · 截图" : "");
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            ShowIcon = false;
            TopMost = true;
            MinimizeBox = false;
            MaximizeBox = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = _palette.Surface;
            ForeColor = _palette.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 12.5f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            Padding = new Padding(0);

            _bodyFont = new Font("Microsoft YaHei UI", 13f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _smallFont = new Font("Microsoft YaHei UI", 12f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _bodyFontPixels = Math.Max(9, (int)Math.Round(_bodyFont.Size / _scale));

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                BackColor = _palette.Surface,
                Padding = new Padding(Px(8), Px(8), Px(8), Px(8)),
                Margin = Padding.Empty
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(40)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var top = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = _palette.Surface,
                Margin = Padding.Empty
            };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _status = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = _palette.TextMuted,
                Font = _smallFont,
                Margin = new Padding(0, 0, Px(8), 0),
                Text = ""
            };

            _actions = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = _palette.Surface,
                Margin = Padding.Empty,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            _stop = MakeButton("停止", _smallFont);
            _save = MakeButton("保存", _smallFont);
            _copy = MakeButton("复制", _smallFont);
            _actions.Controls.Add(_stop);
            _actions.Controls.Add(_save);
            _actions.Controls.Add(_copy);

            top.Controls.Add(_status, 0, 0);
            top.Controls.Add(_actions, 1, 0);

            _transcript = new AnswerView(_palette, _scale, _bodyFontPixels)
            {
                Margin = new Padding(0, Px(4), 0, Px(4))
            };
            _transcript.ContentWidthMeasured += OnContentWidthMeasured;

            _speedRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = _palette.Surface,
                Margin = new Padding(0, Px(2), 0, Px(2)),
                Padding = Padding.Empty
            };
            _speedRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _speedRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _speedRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _speedRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var speedCaption = new Label
            {
                Text = "思考速度",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = _palette.TextMuted,
                Font = _smallFont,
                Margin = new Padding(0, Px(6), Px(8), 0)
            };
            _effortSlider = new ReasoningSpeedSlider(_palette, _scale)
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Height = Px(32),
                MinimumSize = new Size(Px(130), Px(30))
            };
            _effortSlider.SelectedIndexChanged += EffortSliderOnChanged;
            _effortValue = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = _palette.TextSecondary,
                Font = _smallFont,
                Margin = new Padding(Px(8), Px(6), Px(4), 0),
                MinimumSize = new Size(Px(92), 0)
            };
            _defaultEffortButton = MakeButton("默认", _smallFont);
            _defaultEffortButton.AutoSize = false;
            _defaultEffortButton.Size = new Size(Px(48), Px(28));
            _defaultEffortButton.MinimumSize = new Size(Px(48), Px(28));
            _defaultEffortButton.Margin = new Padding(Px(4), Px(2), 0, 0);
            _defaultEffortButton.AccessibleName = "恢复默认思考速度";
            _defaultEffortButton.AccessibleDescription = "清除本次对话的速度覆盖，恢复跟随 DSH 默认设置。";
            _defaultEffortButton.Click += (s, e) =>
            {
                _effortOverride = "";
                _routeEffortForDisplay = "";
                UpdateSpeedControl();
            };
            _speedRow.Controls.Add(speedCaption, 0, 0);
            _speedRow.Controls.Add(_effortSlider, 1, 0);
            _speedRow.Controls.Add(_effortValue, 2, 0);
            _speedRow.Controls.Add(_defaultEffortButton, 3, 0);

            _composer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = _palette.Surface,
                Margin = Padding.Empty
            };
            _composer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _composer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _composer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _input = new TextBox
            {
                Multiline = true,
                AcceptsReturn = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = _palette.SurfaceSubtle,
                ForeColor = _palette.TextPrimary,
                Font = _bodyFont,
                MaxLength = MaxQuestionLength,
                Height = Px(58),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, Px(8), 0),
                AccessibleName = "继续提问"
            };
            _input.HandleCreated += (s, e) => NativeMethods.ApplyTextTheme(_input, _palette);
            _input.TextChanged += (s, e) => UpdateControls();
            _input.KeyDown += InputOnKeyDown;

            var inputLabel = new Label
            {
                Text = "继续提问",
                AutoSize = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = _palette.TextMuted,
                Font = _smallFont,
                Margin = new Padding(0, 0, Px(8), 0)
            };

            _sendButton = MakeButton("发送", _smallFont);
            _sendButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _sendButton.MinimumSize = new Size(Px(64), Px(30));

            _composer.Controls.Add(inputLabel, 0, 0);
            _composer.Controls.Add(_input, 1, 0);
            _composer.Controls.Add(_sendButton, 2, 0);
            _composer.Visible = _isAsk;
            HandleCreated += (s, e) => NativeMethods.ApplyWindowChrome(Handle, _palette);

            root.Controls.Add(top, 0, 0);
            root.Controls.Add(_transcript, 0, 1);
            root.Controls.Add(_speedRow, 0, 2);
            root.Controls.Add(_composer, 0, 3);
            Controls.Add(root);

            _copy.Click += (s, e) => CopyAnswer();
            _save.Click += (s, e) => RequestSave();
            _stop.Click += (s, e) => StopGeneration();
            _sendButton.Click += (s, e) => SendFollowup();

            _renderTimer = new System.Windows.Forms.Timer { Interval = 55 };
            _renderTimer.Tick += (s, e) =>
            {
                _renderTimer.Stop();
                if (!_wiped) RenderTranscript();
            };

            FormClosing += OnFormClosing;
            ResizeBegin += (s, e) => { _userResized = true; };
            FormClosed += (s, e) =>
            {
                _wiped = true;
                if (_closed != null) _closed(this);
                if (_renderTimer != null)
                {
                    try { _renderTimer.Stop(); _renderTimer.Dispose(); } catch { }
                }
            };
            Shown += (s, e) =>
            {
                if (_isAsk && !_wiped) _input.Focus();
            };

            SetInitialBounds(anchor, preferAbove);
            UpdateSpeedControl();
            UpdateControls();
        }

        private int Px(int value) { return NativeMethods.Scale(value, _scale); }

        private Button MakeButton(string text, Font font)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(Px(50), Px(28)),
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                BackColor = _palette.Surface,
                ForeColor = _palette.TextPrimary,
                Font = font,
                Padding = new Padding(Px(7), Px(2), Px(7), Px(2)),
                Margin = new Padding(Px(2), 0, Px(2), 0),
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = _palette.HoverBg;
            button.FlatAppearance.MouseDownBackColor = _palette.AccentSoft;
            return button;
        }

        private HelperModel FindModel(string provider, string model)
        {
            if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(model)) return null;
            for (int i = 0; i < _config.Models.Count; i++)
            {
                HelperModel item = _config.Models[i];
                if (string.Equals(item.Provider, provider, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(item.Model, model, StringComparison.OrdinalIgnoreCase))
                    return item;
            }
            return null;
        }

        private HelperModel ResolveSpeedModel()
        {
            HelperModel model = FindModel(_routeProvider, _routeModel);
            if (model != null) return model;
            model = FindModel(_config.ModelProvider, _config.Model);
            if (model != null) return model;
            model = FindModel(_config.DefaultModelProvider, _config.DefaultModel);
            if (model != null) return model;
            for (int i = 0; i < _config.Models.Count; i++)
            {
                if (_config.Models[i].Efforts.Count > 0) return _config.Models[i];
            }
            return _config.Models.Count > 0 ? _config.Models[0] : null;
        }

        private static HelperEffort FindEffort(HelperModel model, string id)
        {
            if (model == null || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < model.Efforts.Count; i++)
            {
                if (string.Equals(model.Efforts[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return model.Efforts[i];
            }
            return null;
        }

        private static int EffortSpeedRank(string id)
        {
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                case "off": return 0;
                case "none": return 1;
                case "disabled": return 2;
                case "minimal": return 3;
                case "min": return 4;
                case "low": return 5;
                case "medium":
                case "med": return 6;
                case "normal": return 7;
                case "high": return 8;
                case "xhigh": return 9;
                case "max": return 10;
                default: return 100;
            }
        }

        private static HelperEffort FastestEffort(HelperModel model)
        {
            if (model == null || model.Efforts.Count == 0) return null;
            HelperEffort fastest = model.Efforts[0];
            int bestRank = EffortSpeedRank(fastest.Id);
            for (int i = 1; i < model.Efforts.Count; i++)
            {
                int rank = EffortSpeedRank(model.Efforts[i].Id);
                if (rank < bestRank)
                {
                    fastest = model.Efforts[i];
                    bestRank = rank;
                }
            }
            return fastest;
        }

        private string ConfiguredEffortId(HelperModel model)
        {
            if (model == null || model.Efforts.Count == 0) return "";
            string configured = (_config.ReasoningEffort ?? "").Trim().ToLowerInvariant();
            if (configured == "auto")
            {
                HelperEffort fastest = FastestEffort(model);
                return fastest == null ? "" : fastest.Id;
            }
            if (configured.Length > 0 && configured != "inherit")
            {
                HelperEffort explicitEffort = FindEffort(model, configured);
                if (explicitEffort != null) return explicitEffort.Id;
            }
            HelperEffort inherited = FindEffort(model, _config.DefaultReasoningEffort);
            if (inherited != null) return inherited.Id;
            HelperEffort fallback = FindEffort(model, model.DefaultEffort);
            if (fallback != null) return fallback.Id;
            HelperEffort first = FastestEffort(model);
            return first == null ? "" : first.Id;
        }

        private static string EffortDisplayLabel(HelperEffort effort)
        {
            if (effort == null) return "";
            switch ((effort.Id ?? "").Trim().ToLowerInvariant())
            {
                case "off":
                case "none":
                case "disabled": return "最快（不思考）";
                case "minimal":
                case "min": return "极快";
                case "low": return "较快";
                case "medium":
                case "med": return "中速";
                case "normal": return "标准";
                case "high": return "均衡";
                case "xhigh": return "更深";
                case "max": return "最深（较慢）";
                default: return string.IsNullOrWhiteSpace(effort.Name) ? effort.Id : effort.Name;
            }
        }

        private void UpdateSpeedControl()
        {
            if (_wiped || _effortSlider == null || _effortSlider.IsDisposed) return;
            bool previous = _updatingSpeed;
            _updatingSpeed = true;
            try
            {
                HelperModel model = ResolveSpeedModel();
                if (!string.IsNullOrEmpty(_effortOverride) && FindEffort(model, _effortOverride) == null)
                    _effortOverride = "";
                IList<HelperEffort> options = model == null ? new List<HelperEffort>() : model.Efforts;
                string selected = "";
                if (!string.IsNullOrEmpty(_effortOverride) && FindEffort(model, _effortOverride) != null)
                    selected = _effortOverride;
                else if (!string.IsNullOrEmpty(_routeEffortForDisplay) &&
                         FindEffort(model, _routeEffortForDisplay) != null)
                    selected = _routeEffortForDisplay;
                else
                    selected = ConfiguredEffortId(model);

                int selectedIndex = -1;
                for (int i = 0; i < options.Count; i++)
                {
                    if (string.Equals(options[i].Id, selected, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIndex = i;
                        break;
                    }
                }
                if (selectedIndex < 0 && options.Count > 0) selectedIndex = 0;
                _effortSlider.SetOptions(options, selected);
                _effortSlider.SelectedIndex = selectedIndex;
                _speedRow.Visible = model != null && options.Count > 0;
                HelperEffort display = _effortSlider.SelectedEffort;
                _effortValue.Text = string.IsNullOrEmpty(selected)
                    ? "不可调"
                    : EffortDisplayLabel(display);
                _defaultEffortButton.Enabled = _effortOverride.Length > 0;
            }
            finally
            {
                _updatingSpeed = previous;
            }
        }

        private void EffortSliderOnChanged(object sender, EventArgs e)
        {
            if (_updatingSpeed || _wiped) return;
            string id = _effortSlider.SelectedEffortId;
            if (string.IsNullOrEmpty(id)) return;
            _effortOverride = id;
            _routeEffortForDisplay = "";
            _effortValue.Text = EffortDisplayLabel(_effortSlider.SelectedEffort);
            _defaultEffortButton.Enabled = true;
            if (_streaming)
            {
                _statusText = "思考速度已调整，下一轮生效";
                UpdateControls();
            }
        }

        internal void OnConfigUpdated()
        {
            if (_wiped) return;
            _routeEffortForDisplay = "";
            UpdateSpeedControl();
        }

        private void ApplyRouteMessage(Dictionary<string, object> msg)
        {
            string provider = HelperConfig.Field(msg, "provider");
            string model = HelperConfig.Field(msg, "model");
            string effort = HelperConfig.Field(msg, "reasoningEffort");
            if (!string.IsNullOrEmpty(provider)) _routeProvider = provider;
            if (!string.IsNullOrEmpty(model)) _routeModel = model;
            if (!string.IsNullOrEmpty(effort))
            {
                _routeEffortForDisplay = effort;
                if (!string.IsNullOrEmpty(_requestEffort) &&
                    !string.Equals(_requestEffort, effort, StringComparison.OrdinalIgnoreCase))
                    _effortOverride = effort;
            }
            UpdateSpeedControl();
        }

        private void OnContentWidthMeasured(int contentWidth)
        {
            if (_wiped || _userResized || contentWidth <= 0) return;
            Rectangle area = Screen.FromControl(this).WorkingArea;
            int maxWidth = Math.Min(Px(1240), Math.Max(Px(520), area.Width - Px(32)));
            if (Width >= maxWidth) return;
            int wanted = Px(contentWidth) + Px(16);
            if (wanted <= _transcript.Width) return;
            int oldWidth = Width;
            int nextWidth = Math.Min(maxWidth, oldWidth + (wanted - _transcript.Width));
            if (nextWidth <= oldWidth) return;
            int left = Left - (nextWidth - oldWidth) / 2;
            left = Math.Max(area.Left + Px(8), Math.Min(left, area.Right - nextWidth - Px(8)));
            Bounds = new Rectangle(left, Top, nextWidth, Height);
        }

        private void SetInitialBounds(Point anchor, bool preferAbove)
        {
            var area = Screen.FromPoint(anchor).WorkingArea;
            int maxWidth = Math.Max(Px(320), area.Width - Px(24));
            int maxHeight = Math.Max(Px(320), area.Height - Px(32));
            int width = Math.Min(Px(860), maxWidth);
            int height = Math.Min(Px(_isAsk ? 680 : 620), maxHeight);
            Size = new Size(width, height);
            MinimumSize = new Size(Math.Min(Px(520), maxWidth), Math.Min(Px(420), maxHeight));

            int x = anchor.X - width / 2;
            int gap = Px(12);
            int y = preferAbove ? anchor.Y - height - gap : anchor.Y + gap;
            if (preferAbove && y < area.Top + Px(8)) y = anchor.Y + gap;
            if (!preferAbove && y + height > area.Bottom - Px(8)) y = anchor.Y - height - gap;
            if (y + height > area.Bottom - Px(8)) y = area.Bottom - height - Px(8);
            if (y < area.Top + Px(8)) y = area.Top + Px(8);
            x = Math.Max(area.Left + Px(8), Math.Min(x, area.Right - width - Px(8)));
            Location = new Point(x, y);
        }

        public void Begin()
        {
            if (_wiped) return;
            StartNewRequest(null);
        }

        private void InputOnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                SendFollowup();
            }
        }

        private void SendFollowup()
        {
            if (!_isAsk || _streaming || _saving || _turns.Count == 0 || _turns.Count >= MaxTurns) return;
            string question = _input.Text.Trim();
            if (question.Length == 0) return;
            _input.Clear();
            StartNewRequest(question);
        }

        private void StartNewRequest(string followupQuestion)
        {
            if (_wiped) return;
            _runRequestId = Guid.NewGuid().ToString("N");
            _streaming = true;
            _pendingFollowup = followupQuestion != null;
            _pendingQuestion = followupQuestion ?? "";
            _lastError = "";
            _currentAnswer.Length = 0;
            _statusText = "正在生成…";
            _renderTimer.Stop();
            UpdateControls();
            RenderTranscript();

            var payload = new Dictionary<string, object>
            {
                { "type", "run" },
                { "requestId", _runRequestId },
                { "action", _action },
                { "text", _selectedText }
            };
            _requestEffort = _effortOverride;
            if (!string.IsNullOrEmpty(_requestEffort)) payload["reasoningEffort"] = _requestEffort;
            if (_isImage) payload["imagePath"] = _imagePath;
            if (_pendingFollowup)
            {
                payload["followup"] = followupQuestion;
                payload["turns"] = TurnsPayload();
                if (_turns.Count > 0)
                {
                    Turn last = _turns[_turns.Count - 1];
                    if (!string.IsNullOrEmpty(last.Provider) && !string.IsNullOrEmpty(last.Model))
                    {
                        payload["provider"] = last.Provider;
                        payload["model"] = last.Model;
                    }
                }
            }
            _send(payload);
        }

        public void HandleHostMessage(Dictionary<string, object> msg)
        {
            if (_wiped || msg == null) return;
            string type = HelperConfig.Field(msg, "type");
            string requestId = HelperConfig.Field(msg, "requestId");

            if (type == "route")
            {
                if (!string.IsNullOrEmpty(requestId) && requestId == _runRequestId) ApplyRouteMessage(msg);
                return;
            }

            if (type == "delta" || type == "done" || type == "error")
            {
                if (string.IsNullOrEmpty(requestId) || requestId != _runRequestId) return;
                if (type == "delta")
                {
                    string text = RawField(msg, "text");
                    if (text.Length == 0) return;
                    _currentAnswer.Append(text);
                    if (!_renderTimer.Enabled) _renderTimer.Start();
                    UpdateControls();
                    return;
                }
                if (type == "done")
                {
                    CompleteTurn(msg);
                    return;
                }
                FailRequest(HelperConfig.Field(msg, "message") ?? "生成失败");
                return;
            }

            if (type == "workspaces" && requestId == _workspaceRequestId)
            {
                _workspaceRequestId = "";
                ShowSaveDialog(msg);
                return;
            }
            if (type == "saved" && requestId == _saveRequestId)
            {
                FinishSave(msg);
            }
        }

        private static string RawField(Dictionary<string, object> msg, string key)
        {
            object value;
            return msg != null && msg.TryGetValue(key, out value) && value is string ? (string)value : "";
        }

        private void AppendDeltaForTest(string text)
        {
            if (_wiped) return;
            _currentAnswer.Append(text ?? "");
            RenderTranscript();
        }

        private void CompleteTurn(Dictionary<string, object> msg)
        {
            string answer = _currentAnswer.ToString();
            if (string.IsNullOrWhiteSpace(answer))
            {
                FailRequest("模型没有返回正文，请稍后重试。");
                return;
            }
            string provider = HelperConfig.Field(msg, "provider");
            string model = HelperConfig.Field(msg, "model");
            if (string.IsNullOrEmpty(provider)) provider = "dsh";
            if (string.IsNullOrEmpty(model)) model = "default";

            _turns.Add(new Turn
            {
                Question = _pendingFollowup ? _pendingQuestion : _selectedText,
                Answer = answer,
                Provider = provider,
                Model = model
            });

            _streaming = false;
            _runRequestId = "";
            _pendingFollowup = false;
            _pendingQuestion = "";
            _currentAnswer.Length = 0;
            _renderTimer.Stop();
            _saveId = Guid.NewGuid().ToString("N");
            _savedId = "";
            _saveTargetLabel = "";
            _lastError = "";
            _statusText = _turns.Count >= MaxTurns ? "已达 32 轮，请保存对话后重新划词。" : "已完成";
            UpdateControls();
            RenderTranscript();
        }

        private void FailRequest(string message)
        {
            _streaming = false;
            _runRequestId = "";
            _pendingFollowup = false;
            _pendingQuestion = "";
            _currentAnswer.Length = 0;
            _renderTimer.Stop();
            _lastError = string.IsNullOrWhiteSpace(message) ? "生成失败" : message;
            _statusText = "生成失败";
            UpdateControls();
            RenderTranscript();
        }

        private void StopGeneration()
        {
            if (!_streaming) return;
            string id = _runRequestId;
            _streaming = false;
            _runRequestId = "";
            _pendingFollowup = false;
            _pendingQuestion = "";
            _currentAnswer.Length = 0;
            _renderTimer.Stop();
            if (!string.IsNullOrEmpty(id)) _send(new Dictionary<string, object> { { "type", "cancel" }, { "requestId", id } });
            _lastError = "";
            _statusText = "已停止";
            UpdateControls();
            RenderTranscript();
        }

        private void CopyAnswer()
        {
            string text = "";
            if (_streaming && _currentAnswer.Length > 0) text = _currentAnswer.ToString();
            else if (_turns.Count > 0) text = _turns[_turns.Count - 1].Answer;
            if (string.IsNullOrEmpty(text))
            {
                _statusText = "暂无内容可复制";
                UpdateControls();
                return;
            }
            _statusText = ClipboardHelper.SetEphemeralText(Handle, text) ? "已复制" : "复制失败";
            UpdateControls();
        }

        private void RequestSave()
        {
            if (_saving || _streaming || _turns.Count == 0 || _savedId.Length > 0) return;
            if (string.IsNullOrEmpty(_saveId)) _saveId = Guid.NewGuid().ToString("N");
            _saving = true;
            _workspaceRequestId = Guid.NewGuid().ToString("N");
            _statusText = "正在读取保存位置…";
            UpdateControls();
            _send(new Dictionary<string, object>
            {
                { "type", "workspaces" },
                { "requestId", _workspaceRequestId }
            });
        }

        private void ShowSaveDialog(Dictionary<string, object> msg)
        {
            var workspaces = ParseWorkspaces(msg);
            if (workspaces.Count == 0)
            {
                _saving = false;
                _lastError = "没有可用的保存位置，请确认 DSH 会话服务已就绪。";
                _statusText = "";
                UpdateControls();
                RenderTranscript();
                return;
            }

            string fallbackTitle = DefaultTitle();
            using (var dialog = new SaveDialog(workspaces, fallbackTitle, _palette, _scale))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    _saving = false;
                    _statusText = "";
                    UpdateControls();
                    return;
                }
                _saveRequestId = Guid.NewGuid().ToString("N");
                _saveTargetLabel = dialog.TargetLabel;
                _statusText = "正在保存…";
                UpdateControls();
                var payload = new Dictionary<string, object>
                {
                    { "type", "saveConversation" },
                    { "confirmed", true },
                    { "requestId", _saveRequestId },
                    { "saveId", _saveId },
                    { "workspaceId", dialog.TargetId },
                    { "title", dialog.SaveTitle },
                    { "turns", TurnsPayload() }
                };
                if (_isImage) payload["imagePath"] = _imagePath;
                _send(payload);
            }
        }

        private void FinishSave(Dictionary<string, object> msg)
        {
            _saving = false;
            string id = HelperConfig.Field(msg, "id");
            if (!string.IsNullOrEmpty(id))
            {
                _savedId = id;
                _lastError = "";
                _statusText = "已保存到：" + _saveTargetLabel;
            }
            else
            {
                string error = HelperConfig.Field(msg, "error");
                _lastError = string.IsNullOrWhiteSpace(error) ? "保存失败" : error;
                _statusText = "保存失败";
            }
            UpdateControls();
            RenderTranscript();
        }

        private List<Dictionary<string, object>> ParseWorkspaces(Dictionary<string, object> msg)
        {
            var result = new List<Dictionary<string, object>>();
            object value;
            if (msg == null || !msg.TryGetValue("workspaces", out value) || value == null) return result;
            var rows = value as IEnumerable;
            if (rows == null) return result;
            foreach (var row in rows)
            {
                var map = row as Dictionary<string, object>;
                if (map != null) result.Add(map);
            }
            return result;
        }

        private object[] TurnsPayload()
        {
            var rows = new object[_turns.Count];
            for (int i = 0; i < _turns.Count; i++)
            {
                Turn turn = _turns[i];
                rows[i] = new Dictionary<string, object>
                {
                    { "question", turn.Question },
                    { "answer", turn.Answer },
                    { "provider", turn.Provider },
                    { "model", turn.Model }
                };
            }
            return rows;
        }

        private string DefaultTitle()
        {
            return (_isImage ? "截图" : "划词") + " · " + (_isAsk ? "问AI" : "翻译") + "  " + DateTime.Now.ToString("MM-dd HH:mm");
        }

        private void UpdateControls()
        {
            if (_wiped) return;
            _copy.Enabled = _turns.Count > 0 || _currentAnswer.Length > 0;
            _save.Enabled = !_streaming && !_saving && _turns.Count > 0 && _savedId.Length == 0;
            _save.Text = _savedId.Length > 0 ? "已保存" : "保存";
            _stop.Visible = _streaming;
            _status.Text = _statusText;
            _status.ForeColor = _lastError.Length > 0 ? _palette.TextPrimary : _palette.TextMuted;
            _sendButton.Enabled = !_streaming && !_saving && _turns.Count > 0 &&
                _turns.Count < MaxTurns && _input.TextLength > 0;
            _input.MaxLength = MaxQuestionLength;
        }

        private void RenderTranscript()
        {
            if (_wiped || _transcript == null || _transcript.IsDisposed) return;
            var document = new TranscriptDocument();
            if (_isImage)
            {
                document.AddLabel("截图");
                document.AddPlain(_imageWidth > 0 && _imageHeight > 0
                    ? "截图（" + _imageWidth + " × " + _imageHeight + "）"
                    : "已选择截图");
            }
            else
            {
                document.AddLabel("原文" + (_truncated ? "（已截断）" : ""));
                document.AddPlain(_selectedText);
            }

            for (int i = 0; i < _turns.Count; i++)
            {
                Turn turn = _turns[i];
                if (turn == null) continue;
                if (i > 0)
                {
                    document.AddLabel("你");
                    document.AddPlain(turn.Question);
                }
                document.AddLabel(_isAsk ? "AI" : "译文");
                document.AddMarkdown(turn.Answer);
            }

            if (_streaming)
            {
                if (_pendingFollowup)
                {
                    document.AddLabel("你");
                    document.AddPlain(_pendingQuestion);
                }
                document.AddLabel(_isAsk ? "AI" : "译文");
                document.AddMarkdown(_currentAnswer.ToString());
            }

            if (!string.IsNullOrEmpty(_lastError))
            {
                document.AddLabel("错误");
                document.AddError(_lastError);
            }
            _transcript.SetDocument(document);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            _wiped = true;
            if (_streaming && !string.IsNullOrEmpty(_runRequestId))
            {
                string id = _runRequestId;
                _runRequestId = "";
                _send(new Dictionary<string, object> { { "type", "cancel" }, { "requestId", id } });
            }
            _streaming = false;
        }

        // ---- test hooks ------------------------------------------------------

        internal int TurnCount { get { return _turns.Count; } }
        internal bool IsStreaming { get { return _streaming; } }
        internal string CurrentRequestId { get { return _runRequestId; } }
        internal TextBox InputBox { get { return _input; } }
        internal AnswerView TranscriptView { get { return _transcript; } }
        internal RichTextBox TranscriptBox { get { return _transcript.FallbackBoxForTest; } }
        internal ReasoningSpeedSlider EffortSliderForTest { get { return _effortSlider; } }
        internal Button DefaultEffortButtonForTest { get { return _defaultEffortButton; } }
        internal Button SendButton { get { return _sendButton; } }
        internal Button SaveButton { get { return _save; } }
        internal void AppendDeltaForTests(string text) { AppendDeltaForTest(text); }
        internal void AskForTests(string question)
        {
            _input.Text = question;
            SendFollowup();
        }

        private sealed class SaveDialog : Form
        {
            private readonly ComboBox _target;
            private readonly TextBox _title;
            private readonly Button _ok;
            private readonly List<Dictionary<string, object>> _workspaces;

            public string TargetId = "";
            public string TargetLabel = "";
            public string SaveTitle = "";

            public SaveDialog(
                List<Dictionary<string, object>> workspaces,
                string defaultTitle,
                ThemePalette palette,
                float scale)
            {
                _workspaces = workspaces;
                Text = "保存到对话";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                ShowIcon = false;
                MinimizeBox = false;
                MaximizeBox = false;
                TopMost = true;
                AutoScaleMode = AutoScaleMode.None;
                BackColor = palette.Surface;
                ForeColor = palette.TextPrimary;
                Font = new Font("Microsoft YaHei UI", 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                ClientSize = new Size(NativeMethods.Scale(420, scale), NativeMethods.Scale(186, scale));
                Padding = new Padding(NativeMethods.Scale(14, scale));
                HandleCreated += (s, e) => NativeMethods.ApplyWindowChrome(Handle, palette);

                var layout = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 1,
                    RowCount = 5,
                    BackColor = palette.Surface,
                    Margin = Padding.Empty
                };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

                var titleLabel = new Label
                {
                    Text = "对话标题",
                    AutoSize = true,
                    ForeColor = palette.TextSecondary,
                    Margin = new Padding(0, 0, 0, NativeMethods.Scale(4, scale))
                };
                _title = new TextBox
                {
                    Text = defaultTitle,
                    Dock = DockStyle.Fill,
                    BorderStyle = BorderStyle.FixedSingle,
                    BackColor = palette.SurfaceSubtle,
                    ForeColor = palette.TextPrimary,
                    MaxLength = 80,
                    Margin = new Padding(0, 0, 0, NativeMethods.Scale(10, scale))
                };
                _title.HandleCreated += (s, e) => NativeMethods.ApplyTextTheme(_title, palette);

                var targetLabel = new Label
                {
                    Text = "保存位置",
                    AutoSize = true,
                    ForeColor = palette.TextSecondary,
                    Margin = new Padding(0, 0, 0, NativeMethods.Scale(4, scale))
                };
                _target = new ComboBox
                {
                    Dock = DockStyle.Fill,
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = palette.SurfaceSubtle,
                    ForeColor = palette.TextPrimary,
                    Margin = new Padding(0, 0, 0, NativeMethods.Scale(12, scale))
                };
                for (int i = 0; i < workspaces.Count; i++)
                {
                    string title = HelperConfig.Field(workspaces[i], "title");
                    string path = HelperConfig.Field(workspaces[i], "path");
                    string label = string.IsNullOrWhiteSpace(path) ? title : title + "  ·  " + path;
                    if (string.IsNullOrWhiteSpace(label)) label = "工作区 " + (i + 1);
                    _target.Items.Add(label);
                }
                _target.SelectedIndex = workspaces.Count == 1 ? 0 : -1;

                var buttons = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    FlowDirection = FlowDirection.RightToLeft,
                    WrapContents = false,
                    AutoSize = true,
                    BackColor = palette.Surface,
                    Margin = Padding.Empty
                };
                _ok = MakeDialogButton("保存", palette, scale);
                var cancel = MakeDialogButton("取消", palette, scale);
                _ok.Enabled = _target.SelectedIndex >= 0;
                _ok.Click += (s, e) =>
                {
                    if (_target.SelectedIndex < 0) return;
                    TargetId = HelperConfig.Field(_workspaces[_target.SelectedIndex], "id");
                    TargetLabel = _target.SelectedItem == null ? "" : _target.SelectedItem.ToString();
                    SaveTitle = string.IsNullOrWhiteSpace(_title.Text) ? defaultTitle : _title.Text.Trim();
                    DialogResult = DialogResult.OK;
                };
                cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
                _target.SelectedIndexChanged += (s, e) => { _ok.Enabled = _target.SelectedIndex >= 0; };
                buttons.Controls.Add(_ok);
                buttons.Controls.Add(cancel);
                AcceptButton = _ok;
                CancelButton = cancel;

                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
                layout.Controls.Add(titleLabel, 0, 0);
                layout.Controls.Add(_title, 0, 1);
                layout.Controls.Add(targetLabel, 0, 2);
                layout.Controls.Add(_target, 0, 3);
                layout.Controls.Add(buttons, 0, 4);
                Controls.Add(layout);
            }

            private static Button MakeDialogButton(string text, ThemePalette palette, float scale)
            {
                var button = new Button
                {
                    Text = text,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    MinimumSize = new Size(NativeMethods.Scale(66, scale), NativeMethods.Scale(30, scale)),
                    FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false,
                    BackColor = palette.Surface,
                    ForeColor = palette.TextPrimary,
                    Font = new Font("Microsoft YaHei UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel),
                    Margin = new Padding(NativeMethods.Scale(4, scale), 0, 0, 0),
                    Padding = new Padding(NativeMethods.Scale(8, scale), NativeMethods.Scale(2, scale),
                        NativeMethods.Scale(8, scale), NativeMethods.Scale(2, scale))
                };
                button.FlatAppearance.BorderSize = 0;
                button.FlatAppearance.MouseOverBackColor = palette.HoverBg;
                button.FlatAppearance.MouseDownBackColor = palette.AccentSoft;
                return button;
            }
        }
    }
}
