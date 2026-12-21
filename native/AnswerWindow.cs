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
        private readonly RichTextBox _transcript;
        private readonly TextBox _input;
        private readonly FlowLayoutPanel _actions;
        private readonly TableLayoutPanel _composer;
        private readonly System.Windows.Forms.Timer _renderTimer;
        private readonly Font _bodyFont;
        private readonly Font _smallFont;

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
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = _palette.Surface;
            ForeColor = _palette.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 12.5f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            Padding = new Padding(0);

            _bodyFont = new Font("Microsoft YaHei UI", 13f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _smallFont = new Font("Microsoft YaHei UI", 12f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = _palette.Surface,
                Padding = new Padding(Px(8), Px(8), Px(8), Px(8)),
                Margin = Padding.Empty
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(40)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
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

            _transcript = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = _palette.Surface,
                ForeColor = _palette.TextPrimary,
                Font = _bodyFont,
                ReadOnly = true,
                DetectUrls = false,
                HideSelection = false,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                WordWrap = true,
                TabStop = false,
                Margin = new Padding(0, Px(4), 0, Px(4))
            };
            _transcript.HandleCreated += (s, e) => NativeMethods.ApplyTextTheme(_transcript, _palette);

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
            root.Controls.Add(_composer, 0, 2);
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

        private void SetInitialBounds(Point anchor, bool preferAbove)
        {
            var area = Screen.FromPoint(anchor).WorkingArea;
            int width = Math.Min(Px(420), Math.Max(Px(340), area.Width - Px(16)));
            int height = Math.Min(Px(_isAsk ? 360 : 300), Math.Max(Px(240), area.Height - Px(16)));
            Size = new Size(width, height);
            MinimumSize = new Size(Px(340), Px(240));

            int x = anchor.X - width / 2;
            int y = preferAbove ? anchor.Y - height - Px(12) : anchor.Y + Px(12);
            if (!preferAbove && y + height > area.Bottom - Px(8)) y = anchor.Y - height - Px(12);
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
            // RTF sizes are points and RichEdit applies the current DPI itself.
            // Our GDI font is sized in physical pixels, so pass its logical size.
            int bodyPixels = Math.Max(9, (int)Math.Round(_bodyFont.Size / _scale));
            var document = new MarkdownRtf(_palette, bodyPixels);
            if (_isImage)
            {
                document.AppendLabel("截图");
                document.AppendPlain(_imageWidth > 0 && _imageHeight > 0
                    ? "截图（" + _imageWidth + " × " + _imageHeight + "）"
                    : "已选择截图");
            }
            else
            {
                document.AppendLabel("原文" + (_truncated ? "（已截断）" : ""));
                document.AppendPlain(_selectedText);
            }

            for (int i = 0; i < _turns.Count; i++)
            {
                Turn turn = _turns[i];
                if (turn == null) continue;
                if (i > 0)
                {
                    document.AppendLabel("你");
                    document.AppendPlain(turn.Question);
                }
                document.AppendLabel(_isAsk ? "AI" : "译文");
                document.AppendMarkdown(turn.Answer);
            }

            if (_streaming)
            {
                if (_pendingFollowup)
                {
                    document.AppendLabel("你");
                    document.AppendPlain(_pendingQuestion);
                }
                document.AppendLabel(_isAsk ? "AI" : "译文");
                document.AppendMarkdown(_currentAnswer.ToString());
            }

            if (!string.IsNullOrEmpty(_lastError))
            {
                document.AppendLabel("错误");
                document.AppendError(_lastError);
            }

            _transcript.SuspendLayout();
            try
            {
                _transcript.Rtf = document.Finish();
                if (_transcript.TextLength > 0)
                {
                    _transcript.SelectionStart = _transcript.TextLength;
                    _transcript.SelectionLength = 0;
                    _transcript.ScrollToCaret();
                }
            }
            finally
            {
                _transcript.ResumeLayout();
            }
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
        internal RichTextBox TranscriptBox { get { return _transcript; } }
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
