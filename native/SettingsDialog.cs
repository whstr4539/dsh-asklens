using System;
using System.Drawing;
using System.Windows.Forms;

namespace DshSelect
{
    /// <summary>
    /// Settings reached from the toolbar gear: model, reasoning effort and the
    /// translation target. DSH still owns credentials and provider connections.
    /// </summary>
    internal sealed class SettingsDialog : Form
    {
        private sealed class TargetOption
        {
            public string Id;
            public string Label;
            public override string ToString() { return Label; }
        }

        private sealed class ModelOption
        {
            public string Provider;
            public string Model;
            public string Label;
            public HelperModel Info;
            public override string ToString() { return Label; }
        }

        private sealed class EffortOption
        {
            public string Id;
            public string Label;
            public override string ToString() { return Label; }
        }

        private readonly HelperConfig _config;
        private readonly ThemePalette _palette;
        private readonly float _scale;
        private readonly ComboBox _model;
        private readonly ComboBox _reasoning;
        private readonly ComboBox _target;
        private readonly Button _save;
        private readonly Button _cancel;
        private string _translateTarget = "zh";
        private string _modelProvider = "";
        private string _modelId = "";
        private string _reasoningEffort = "inherit";
        private bool _building;

        public SettingsDialog(HelperConfig config)
        {
            _config = config ?? new HelperConfig();
            _palette = new ThemePalette(_config.ResolveDarkMode());
            _scale = NativeMethods.GetDpiScale(IntPtr.Zero);

            Text = "AskLens 设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ShowIcon = false;
            TopMost = true;
            MinimizeBox = false;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = _palette.Surface;
            ForeColor = _palette.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 13f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            ClientSize = new Size(Px(500), Px(260));
            Padding = new Padding(Px(16));

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 9,
                BackColor = _palette.Surface,
                Margin = Padding.Empty
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _model = MakeCombo();
            _reasoning = MakeCombo();
            _target = MakeCombo();
            _building = true;

            AddModel("", "", FollowDefaultLabel(), null);
            foreach (var model in _config.Models)
            {
                AddModel(model.Provider, model.Model, ModelLabel(model), model);
            }
            SelectModel(_config.ModelProvider, _config.Model);
            BuildReasoningOptions(_config.ReasoningEffort);
            AddTarget("zh", "简体中文");
            AddTarget("auto", "智能中英互译");
            AddTarget("en", "英文");
            AddTarget("ja", "日文");
            SelectTarget(_config.TranslateTarget);
            _building = false;

            _model.SelectedIndexChanged += (s, e) =>
            {
                if (_building) return;
                RebuildReasoning();
            };

            _save = MakeButton("保存");
            _cancel = MakeButton("取消");
            _save.BackColor = _palette.TextPrimary;
            _save.ForeColor = _palette.Surface;
            _save.Font = new Font("Microsoft YaHei UI", 12.5f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _save.FlatAppearance.MouseOverBackColor = _palette.TextSecondary;
            _save.FlatAppearance.MouseDownBackColor = _palette.TextMuted;
            _save.Click += (s, e) =>
            {
                var model = _model.SelectedItem as ModelOption;
                var effort = _reasoning.SelectedItem as EffortOption;
                var target = _target.SelectedItem as TargetOption;
                if (model == null || effort == null || target == null) return;
                _modelProvider = model.Provider ?? "";
                _modelId = model.Model ?? "";
                _reasoningEffort = effort.Id ?? "inherit";
                _translateTarget = target.Id ?? "zh";
                DialogResult = DialogResult.OK;
                Close();
            };
            _cancel.Click += (s, e) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            var modelHeading = MakeSectionLabel("模型与推理");
            var modelLabel = MakeFieldLabel("模型");
            var reasoningLabel = MakeFieldLabel("推理等级");
            var modelNote = MakeNote("截图会自动使用支持图片输入的模型。");
            var translateHeading = MakeSectionLabel("翻译");
            var targetLabel = MakeFieldLabel("目标语言");
            var footerNote = MakeNote("这些设置也会同步到 DSH 设置页。");

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                AutoSize = true,
                BackColor = _palette.Surface,
                Margin = Padding.Empty
            };
            buttons.Controls.Add(_save);
            buttons.Controls.Add(_cancel);
            AcceptButton = _save;
            CancelButton = _cancel;

            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            layout.Controls.Add(modelHeading, 0, 0);
            layout.SetColumnSpan(modelHeading, 2);
            layout.Controls.Add(modelLabel, 0, 1);
            layout.Controls.Add(_model, 1, 1);
            layout.Controls.Add(reasoningLabel, 0, 2);
            layout.Controls.Add(_reasoning, 1, 2);
            layout.Controls.Add(modelNote, 0, 3);
            layout.SetColumnSpan(modelNote, 2);
            layout.Controls.Add(translateHeading, 0, 4);
            layout.SetColumnSpan(translateHeading, 2);
            layout.Controls.Add(targetLabel, 0, 5);
            layout.Controls.Add(_target, 1, 5);
            layout.Controls.Add(footerNote, 0, 6);
            layout.SetColumnSpan(footerNote, 2);
            layout.Controls.Add(buttons, 0, 8);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);

            HandleCreated += (s, e) => NativeMethods.ApplyWindowChrome(Handle, _palette);
        }

        public string TranslateTarget { get { return _translateTarget; } }
        public string ModelProvider { get { return _modelProvider; } }
        public string Model { get { return _modelId; } }
        public string ReasoningEffort { get { return _reasoningEffort; } }

        internal ComboBox TargetBoxForTest { get { return _target; } }
        internal ComboBox ModelBoxForTest { get { return _model; } }
        internal ComboBox ReasoningBoxForTest { get { return _reasoning; } }
        internal Button SaveButtonForTest { get { return _save; } }
        internal Button CancelButtonForTest { get { return _cancel; } }

        private string FollowDefaultLabel()
        {
            string name = DefaultModelDisplay();
            return string.IsNullOrEmpty(name) ? "跟随 DSH 默认" : "跟随 DSH 默认（" + name + "）";
        }

        private string DefaultModelDisplay()
        {
            string provider = string.IsNullOrEmpty(_config.DefaultProviderName)
                ? _config.DefaultModelProvider
                : _config.DefaultProviderName;
            string name = string.IsNullOrEmpty(_config.DefaultModelName)
                ? _config.DefaultModel
                : _config.DefaultModelName;
            if (string.IsNullOrEmpty(name)) return "";
            if (string.IsNullOrEmpty(provider) || string.Equals(provider, name, StringComparison.OrdinalIgnoreCase)) return name;
            return provider + " / " + name;
        }

        private static string ModelLabel(HelperModel model)
        {
            string provider = string.IsNullOrEmpty(model.ProviderName) ? model.Provider : model.ProviderName;
            string name = string.IsNullOrEmpty(model.Name) ? model.Model : model.Name;
            string label = string.IsNullOrEmpty(provider) || string.Equals(provider, name, StringComparison.OrdinalIgnoreCase)
                ? name
                : provider + " / " + name;
            if (model.SupportsImage) label += " · 支持图片";
            return label;
        }

        private void AddModel(string provider, string model, string label, HelperModel info)
        {
            _model.Items.Add(new ModelOption
            {
                Provider = provider ?? "",
                Model = model ?? "",
                Label = label,
                Info = info
            });
        }

        private void SelectModel(string provider, string model)
        {
            for (int i = 0; i < _model.Items.Count; i++)
            {
                var option = _model.Items[i] as ModelOption;
                if (option != null &&
                    string.Equals(option.Provider, provider ?? "", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(option.Model, model ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    _model.SelectedIndex = i;
                    return;
                }
            }
            _model.SelectedIndex = 0;
        }

        private void SelectTarget(string id)
        {
            for (int i = 0; i < _target.Items.Count; i++)
            {
                var option = _target.Items[i] as TargetOption;
                if (option != null && string.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    _target.SelectedIndex = i;
                    return;
                }
            }
            _target.SelectedIndex = 0;
        }

        private void AddTarget(string id, string label)
        {
            _target.Items.Add(new TargetOption { Id = id, Label = label });
        }

        private void BuildReasoningOptions(string preferredId)
        {
            var selectedModel = _model.SelectedItem as ModelOption;
            HelperModel model = selectedModel != null ? selectedModel.Info : null;
            if (model == null)
            {
                for (int i = 0; i < _config.Models.Count; i++)
                {
                    var item = _config.Models[i];
                    if (string.Equals(item.Provider, _config.DefaultModelProvider, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(item.Model, _config.DefaultModel, StringComparison.OrdinalIgnoreCase))
                    {
                        model = item;
                        break;
                    }
                }
            }

            _reasoning.Items.Clear();
            string defaultEffort = LocalizeEffort(_config.DefaultReasoningEffort, "",
                _config.DefaultReasoningEffort);
            _reasoning.Items.Add(new EffortOption
            {
                Id = "inherit",
                Label = string.IsNullOrEmpty(defaultEffort) ? "跟随 DSH 默认" : "跟随 DSH 默认（" + defaultEffort + "）"
            });
            _reasoning.Items.Add(new EffortOption { Id = "auto", Label = "自动（最快）" });
            if (model != null)
            {
                for (int i = 0; i < model.Efforts.Count; i++)
                {
                    var effort = model.Efforts[i];
                    _reasoning.Items.Add(new EffortOption
                    {
                        Id = effort.Id,
                        Label = LocalizeEffort(effort.Id, effort.Name, effort.Name)
                    });
                }
            }
            SelectReasoning(preferredId);
        }

        private void SelectReasoning(string id)
        {
            for (int i = 0; i < _reasoning.Items.Count; i++)
            {
                var option = _reasoning.Items[i] as EffortOption;
                if (option != null && string.Equals(option.Id, id ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    _reasoning.SelectedIndex = i;
                    return;
                }
            }
            _reasoning.SelectedIndex = 0;
        }

        private void RebuildReasoning()
        {
            var current = _reasoning.SelectedItem as EffortOption;
            string preferred = current != null ? current.Id : "inherit";
            _building = true;
            BuildReasoningOptions(preferred);
            _building = false;
        }

        private static string LocalizeEffort(string id, string fallback, string extraFallback)
        {
            string key = string.IsNullOrEmpty(id) ? "" : id.Trim().ToLowerInvariant();
            switch (key)
            {
                case "off": return "关闭";
                case "minimal": return "极低";
                case "low": return "低";
                case "medium":
                case "med": return "中";
                case "high": return "高";
                case "xhigh": return "极高";
                case "max": return "最高";
                default:
                    if (!string.IsNullOrEmpty(fallback)) return fallback;
                    if (!string.IsNullOrEmpty(extraFallback)) return extraFallback;
                    return id ?? "";
            }
        }

        private ComboBox MakeCombo()
        {
            return new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = _palette.SurfaceSubtle,
                ForeColor = _palette.TextPrimary
            };
        }

        private Label MakeSectionLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = _palette.TextSecondary,
                Font = new Font("Microsoft YaHei UI", 12.5f * _scale, FontStyle.Bold, GraphicsUnit.Pixel),
                Margin = new Padding(0, Px(2), 0, Px(4))
            };
        }

        private Label MakeFieldLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = _palette.TextSecondary,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, Px(2), Px(14), Px(2))
            };
        }

        private Label MakeNote(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = _palette.TextMuted,
                Font = new Font("Microsoft YaHei UI", 11.5f * _scale, FontStyle.Regular, GraphicsUnit.Pixel),
                MaximumSize = new Size(Math.Max(Px(120), ClientSize.Width - Padding.Horizontal), 0),
                Margin = new Padding(0, Px(3), 0, Px(7))
            };
        }

        private int Px(int value)
        {
            return NativeMethods.Scale(value, _scale);
        }

        private Button MakeButton(string text)
        {
            var button = new PillButton
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(Px(76), Px(32)),
                BackColor = _palette.SurfaceSubtle,
                ForeColor = _palette.TextPrimary,
                Font = new Font("Microsoft YaHei UI", 12.5f * _scale, FontStyle.Regular, GraphicsUnit.Pixel),
                Margin = new Padding(Px(6), 0, 0, 0),
                Padding = new Padding(Px(10), Px(3), Px(10), Px(3))
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = _palette.HoverBg;
            button.FlatAppearance.MouseDownBackColor = _palette.AccentSoft;
            return button;
        }
    }
}
