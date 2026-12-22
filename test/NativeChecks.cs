using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace DshSelect
{
    internal static class NativeChecks
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessWindowStation(IntPtr station);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetThreadDesktop(IntPtr desktop);

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                NativeMethods.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                if (args.Length == 1 && args[0] == "pipe")
                {
                    IntPtr isolated = CreateDesktop("DshSelectQaPreview-" + Guid.NewGuid().ToString("N"),
                        IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
                    if (isolated == IntPtr.Zero && Marshal.GetLastWin32Error() == 5) return 77;
                    if (isolated == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());

                    Exception failure = null;
                    var thread = new Thread(() =>
                    {
                        try
                        {
                            if (!SetThreadDesktop(isolated)) throw new Win32Exception(Marshal.GetLastWin32Error());
                            using (var app = new DshSelectAppContext(0)) Application.Run(app);
                        }
                        catch (Exception error) { failure = error; }
                    });
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    while (!thread.Join(10)) Application.DoEvents();
                    if (failure != null) throw failure;
                    return 0;
                }
                if (args.Length == 1 && args[0] == "selection")
                {
                    CheckSelection();
                    return 0;
                }
                if (args.Length == 2 && args[0] == "render")
                {
                    RenderUi(args[1]);
                    return 0;
                }
                if (args.Length == 1 && args[0] == "ui")
                {
                    CheckConfigAndToolbar();
                    CheckSettingsDialog();
                    CheckAnswerWindow();
                    CheckImageWindow();
                    CheckReasoningControls();
                    return 0;
                }
                if (args.Length == 1 && args[0] == "web")
                {
                    CheckWebAnswerView();
                    return 0;
                }
                if (args.Length == 1 && args[0] == "clipboard")
                {
                    IntPtr station = CreateWindowStation(null, 1, 0x37f, IntPtr.Zero);
                    if (station == IntPtr.Zero)
                        station = CreateWindowStation("DshSelectQaTest-" + Guid.NewGuid().ToString("N"), 1, 0x37f, IntPtr.Zero);
                    if (station == IntPtr.Zero)
                    {
                        int code = Marshal.GetLastWin32Error();
                        if (code != 5 && code != 183) throw new Win32Exception(code, "CreateWindowStation");
                        return 77;
                    }
                    if (!SetProcessWindowStation(station)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetProcessWindowStation");
                    IntPtr desktop = CreateDesktop("test", IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
                    if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDesktop");
                    if (!SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetThreadDesktop");
                    using (var window = new Form()) CheckClipboard(window.Handle);
                    return 0;
                }
                throw new InvalidOperationException("usage: NativeChecks ui|web|selection|clipboard|pipe");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static IEnumerable<Control> AllControls(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var nested in AllControls(child)) yield return nested;
            }
        }

        private static void CaptureWindow(Form form, string path)
        {
            Application.DoEvents();
            form.Refresh();
            Application.DoEvents();
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr hdc = graphics.GetHdc();
                    try { NativeMethods.PrintWindow(form.Handle, hdc, 2); }
                    finally { graphics.ReleaseHdc(hdc); }
                }
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private static HelperConfig CreateSampleConfig()
        {
            var config = new HelperConfig
            {
                TranslateTarget = "zh",
                DefaultProviderName = "deepseek-account",
                DefaultModelProvider = "deepseek-account",
                DefaultModel = "deepseek-flash",
                DefaultModelName = "deepseek-flash",
                DefaultReasoningEffort = "high"
            };
            AddSampleModel(config, "deepseek-account", "deepseek-account", "deepseek-flash", "deepseek-flash",
                true, new[] { "off", "low", "high", "max" });
            AddSampleModel(config, "deepseek-account", "deepseek-account", "deepseek-v4-pro", "deepseek-v4-pro",
                false, new[] { "off", "low", "high", "max" });
            return config;
        }

        private static void AddSampleModel(
            HelperConfig config, string provider, string providerName, string model, string name,
            bool image, string[] effortIds)
        {
            var option = new HelperModel
            {
                Provider = provider,
                ProviderName = providerName,
                Model = model,
                Name = name
            };
            option.InputModalities.Add("text");
            if (image) option.InputModalities.Add("image");
            foreach (var effortId in effortIds)
            {
                option.Efforts.Add(new HelperEffort
                {
                    Id = effortId,
                    Name = effortId.Length > 0 ? char.ToUpperInvariant(effortId[0]) + effortId.Substring(1) : effortId
                });
            }
            config.Models.Add(option);
        }

        private static void RenderUi(string directory)
        {
            Directory.CreateDirectory(directory);
            var config = CreateSampleConfig();
            using (var toolbar = new SelectionToolbarForm(config, (action, text, imagePath, anchor) => { }, () => { }))
            {
                toolbar.ShowForSelection("示例文字：Go 的调度器如何工作？", new Point(300, 260), false);
                Application.DoEvents();
                System.Threading.Thread.Sleep(120);
                Application.DoEvents();
                CaptureWindow(toolbar, Path.Combine(directory, "toolbar.png"));
                toolbar.HideAndClear();
                toolbar.Close();
            }

            using (var settings = new SettingsDialog(config))
            {
                settings.StartPosition = FormStartPosition.Manual;
                settings.Location = new Point(320, 200);
                settings.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(80);
                Application.DoEvents();
                CaptureWindow(settings, Path.Combine(directory, "settings.png"));
                settings.Close();
            }

            var sent = new List<Dictionary<string, object>>();
            using (var win = new AnswerWindow(
                config, "ask", "Go 的调度器是如何工作的？", false, new Point(360, 240), false,
                sent.Add, w => { }))
            {
                win.Location = new Point(180, 150);
                win.Show();
                win.Begin();
                string requestId = win.CurrentRequestId;
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", requestId },
                    { "text", "## 调度器\n\n它用 **G、M、P** 三个角色协作：\n\n- `G`：待执行的任务\n- `M`：操作系统线程\n- `P`：调度上下文\n\n| 角色 | 职责 | 并行单位 |\n| --- | --- | --- |\n| G | 待执行的任务 | goroutine |\n| M | 操作系统线程 | OS thread |\n| P | 调度上下文 | logical processor |\n\n并行度：$T_{\\text{wall}} \\approx \\dfrac{W}{P}$\n\n```go\ngo func() { work() }()\n```" }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", requestId }, { "provider", "fixture" }, { "model", "fixture" }
                });
                win.AskForTests("用一个比喻解释一下");
                string followupId = win.CurrentRequestId;
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", followupId },
                    { "text", "把它想成餐厅：**G** 是订单，**M** 是厨师，**P** 是锅。空闲的厨师会去别人的队列里取订单，这就是工作窃取。" }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", followupId }, { "provider", "fixture" }, { "model", "fixture" }
                });
                Application.DoEvents();
                if (!win.TranscriptView.IsWebViewDisabledForTest)
                {
                    WaitForUi(() => win.TranscriptView.IsWebReadyForTest || win.TranscriptView.IsWebFailedForTest,
                        20000, "WebView2 did not become ready for the preview");
                    if (win.TranscriptView.IsWebFailedForTest) throw new InvalidOperationException("WebView2 failed while rendering the preview.");
                    WaitForUi(() => ExecuteScript(win.TranscriptView,
                        "document.querySelectorAll('#content table').length") == "1" &&
                        ExecuteScript(win.TranscriptView, "document.querySelectorAll('#content .katex').length") != "0",
                        15000, "the preview table and formula did not render");
                }
                else
                {
                    System.Threading.Thread.Sleep(80);
                    Application.DoEvents();
                }
                CaptureWindow(win, Path.Combine(directory, "answer.png"));

                win.SaveButton.PerformClick();
                var query = sent.Last();
                string queryId = (string)query["requestId"];
                var timer = new System.Windows.Forms.Timer { Interval = 50 };
                timer.Tick += (s, e) =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "保存到对话");
                    if (dialog == null) return;
                    timer.Stop();
                    CaptureWindow(dialog, Path.Combine(directory, "save-dialog.png"));
                    var cancel = AllControls(dialog).OfType<Button>().FirstOrDefault(button => button.Text == "取消");
                    if (cancel != null) cancel.PerformClick();
                };
                timer.Start();
                try
                {
                    win.HandleHostMessage(new Dictionary<string, object> {
                        { "type", "workspaces" }, { "requestId", queryId },
                        { "workspaces", new object[] {
                            new Dictionary<string, object> { { "id", "ws" }, { "title", "示例项目" }, { "path", "D:\\Projects\\Example" } },
                            new Dictionary<string, object> { { "id", "__ungrouped__" }, { "title", "未分组（不归入工作区）" }, { "path", "" } }
                        } }
                    });
                }
                finally { timer.Dispose(); }
                win.Close();
                Application.DoEvents();
            }
        }

        private static void CheckConfigAndToolbar()
        {
            var config = new HelperConfig();
            Check(config.TranslateTarget == "zh" && config.MaxChars == 8000, "default helper config");
            config.ApplyFromDictionary(new Dictionary<string, object> {
                { "translateTarget", "ja" },
                { "screenshotDir", "C:\\shots" },
                { "maxChars", 1234 },
                { "minChars", 2 },
                { "clipboardFallback", false },
                { "excludedApps", new object[] { "custom.exe" } },
                { "modelProvider", "fixture" },
                { "model", "fixture-model" },
                { "reasoningEffort", "auto" },
                { "defaultModel", new Dictionary<string, object> {
                    { "provider", "fixture" }, { "providerName", "Fixture" }, { "model", "fixture-model" },
                    { "name", "Fixture model" }, { "reasoningEffort", "high" }
                } },
                { "models", new object[] {
                    new Dictionary<string, object> {
                        { "provider", "fixture" }, { "providerName", "Fixture" },
                        { "model", "fixture-model" }, { "name", "Fixture model" },
                        { "defaultEffort", "high" },
                        { "inputModalities", new object[] { "text", "image" } },
                        { "efforts", new object[] {
                            new Dictionary<string, object> { { "id", "high" }, { "name", "High" } },
                            new Dictionary<string, object> { { "id", "off" }, { "name", "Off" } }
                        } }
                    }
                } }
            });
            Check(config.TranslateTarget == "ja" && config.ScreenshotDir == "C:\\shots" &&
                config.MaxChars == 1234 && config.MinChars == 2 &&
                !config.ClipboardFallback && config.ExcludedApps.Contains("custom.exe"), "host config applied");
            Check(config.ModelProvider == "fixture" && config.Model == "fixture-model" &&
                config.ReasoningEffort == "auto", "host model settings applied");
            Check(config.DefaultModel == "fixture-model" && config.DefaultProviderName == "Fixture" &&
                config.DefaultReasoningEffort == "high", "host default model applied");
            Check(config.Models.Count == 1 && config.Models[0].SupportsImage &&
                config.Models[0].Efforts.Count == 2 && config.Models[0].Efforts[0].Name == "High",
                "host model catalog applied");

            string json = "{\"type\":\"config\",\"translateTarget\":\"en\",\"modelProvider\":\"fixture\"," +
                "\"model\":\"fixture-model\",\"reasoningEffort\":\"inherit\"," +
                "\"defaultModel\":{\"provider\":\"fixture\",\"providerName\":\"Fixture\"," +
                "\"model\":\"fixture-model\",\"name\":\"Fixture model\",\"reasoningEffort\":\"high\"}," +
                "\"models\":[{\"provider\":\"fixture\",\"providerName\":\"Fixture\"," +
                "\"model\":\"fixture-model\",\"name\":\"Fixture model\",\"defaultEffort\":\"high\"," +
                "\"inputModalities\":[\"text\",\"image\"],\"efforts\":[{\"id\":\"high\",\"name\":\"High\"}," +
                "{\"id\":\"off\",\"name\":\"Off\"}]}]}";
            var jsonConfig = new HelperConfig();
            var parsed = new System.Web.Script.Serialization.JavaScriptSerializer()
                .Deserialize<Dictionary<string, object>>(json);
            jsonConfig.ApplyFromDictionary(parsed);
            Check(jsonConfig.TranslateTarget == "en" && jsonConfig.Models.Count == 1 &&
                jsonConfig.Models[0].SupportsImage && jsonConfig.DefaultModel == "fixture-model" &&
                jsonConfig.ReasoningEffort == "inherit",
                "host JSON model catalog applied");
            config.ApplyFromDictionary(new Dictionary<string, object> { { "translateTarget", "bogus" } });
            Check(config.TranslateTarget == "ja", "invalid target ignored");

            Check(DshSelectAppContext.DismissSelectionOnKey(NativeMethods.VK_ESCAPE, 0), "Escape cancels capture");
            Check(DshSelectAppContext.DismissSelectionOnKey(NativeMethods.VK_C, 0), "physical typing cancels capture");
            Check(!DshSelectAppContext.DismissSelectionOnKey(NativeMethods.VK_C, NativeMethods.LLKHF_INJECTED),
                "injected clipboard copy is ignored");
            Check(!DshSelectAppContext.DismissSelectionOnKey(NativeMethods.VK_CONTROL, 0),
                "modifier alone keeps the selection pending");

            bool truncated;
            var limit = new HelperConfig { MaxChars = 3 };
            Check(SelectionCapturer.NormalizeCaptured("AB🌱more", limit, out truncated) == "AB" && truncated,
                "selection limit preserves emoji");
            Check(SelectionCapturer.NormalizeCaptured("AB", limit, out truncated) == "AB" && !truncated,
                "untruncated selection");
            Check(ClipboardHelper.IsExpectedCopy(42, 42, 10, 10), "expected clipboard copy");
            Check(!ClipboardHelper.IsExpectedCopy(42, 42, 10, 11), "newer clipboard copy rejected");
            Check(!ClipboardHelper.IsExpectedCopy(42, 43, 10, 10), "other clipboard writer rejected");
            Check(!ClipboardHelper.CanRestoreFormat(2) && !ClipboardHelper.CanRestoreFormat(15),
                "bitmap and file clipboard formats are never snapshotted");

            string action = null;
            string text = null;
            string imagePath = null;
            Point anchor = Point.Empty;
            int settingsClicks = 0;
            using (var toolbar = new SelectionToolbarForm(config, (chosenAction, chosenText, chosenImage, chosenAnchor) =>
            {
                action = chosenAction;
                text = chosenText;
                imagePath = chosenImage;
                anchor = chosenAnchor;
            }, () => settingsClicks++))
            {
                Check(toolbar.AskButtonForTest.Text == "问AI", "Ask AI button label");
                Check(toolbar.TranslateButtonForTest.Text == "翻译", "Translate button label");
                Check(toolbar.SettingsButtonForTest.AccessibleName == "设置", "settings gear label");
                Check(toolbar.LogoForTest != null && toolbar.LogoForTest.AccessibleName == "AskLens 机器人图标",
                    "toolbar robot mark");
                Check(AllControls(toolbar).OfType<Button>().Count() == 3, "toolbar has two actions and one gear");
                toolbar.StartPosition = FormStartPosition.Manual;
                toolbar.Location = new Point(-4000, -4000);
                toolbar.Show();
                toolbar.SetSelectionForTest("first selection", new Point(100, 200));
                toolbar.AskButtonForTest.PerformClick();
                Check(action == "ask" && text == "first selection" && anchor == new Point(100, 200),
                    "Ask AI action selection");
                toolbar.Show();
                toolbar.SetSelectionForTest("second selection", new Point(300, 400));
                toolbar.TranslateButtonForTest.PerformClick();
                Check(action == "translate" && text == "second selection" && anchor == new Point(300, 400),
                    "Translate action selection");
                toolbar.Show();
                toolbar.SetImageForTest("C:\\shots\\test.png", new Point(500, 600));
                toolbar.AskButtonForTest.PerformClick();
                Check(action == "ask" && text == "" && imagePath == "C:\\shots\\test.png" &&
                    anchor == new Point(500, 600), "screenshot action selection");
                toolbar.Show();
                toolbar.SettingsButtonForTest.PerformClick();
                Check(settingsClicks == 1, "gear opens settings");
                toolbar.Close();
            }
        }

        private static void CheckSettingsDialog()
        {
            var config = CreateSampleConfig();
            config.Models[1].Efforts.Clear();
            config.Models[1].Efforts.Add(new HelperEffort { Id = "off", Name = "Off" });
            config.Models[1].Efforts.Add(new HelperEffort { Id = "high", Name = "High" });
            using (var dialog = new SettingsDialog(config))
            {
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(-4000, -4000);
                dialog.Show();
                Check(dialog.ModelBoxForTest.Items.Count == 3, "settings lists the default plus models");
                Check(dialog.ModelBoxForTest.SelectedIndex == 0, "settings starts on the saved model");
                Check(dialog.ReasoningBoxForTest.Items.Count == 6, "settings lists model reasoning levels");
                Check(dialog.ReasoningBoxForTest.SelectedIndex == 0, "settings starts on the saved reasoning");
                Check(dialog.TargetBoxForTest.Items.Count == 4, "settings lists four translation targets");
                Check(dialog.TargetBoxForTest.SelectedIndex == 0, "settings starts on the current target");

                dialog.ReasoningBoxForTest.SelectedIndex = 5;
                dialog.ModelBoxForTest.SelectedIndex = 2;
                Check(dialog.ReasoningBoxForTest.Items.Count == 4, "reasoning options follow the selected model");
                Check(dialog.ReasoningBoxForTest.SelectedIndex == 0,
                    "unsupported reasoning falls back to the DSH default");
                dialog.ReasoningBoxForTest.SelectedIndex = 3;
                dialog.TargetBoxForTest.SelectedIndex = 2;
                dialog.SaveButtonForTest.PerformClick();
                Check(dialog.ModelProvider == "deepseek-account" && dialog.Model == "deepseek-v4-pro" &&
                    dialog.ReasoningEffort == "high" && dialog.TranslateTarget == "en" &&
                    dialog.DialogResult == DialogResult.OK,
                    "settings save returns model, reasoning and target");
            }

            var cancelConfig = CreateSampleConfig();
            cancelConfig.TranslateTarget = "ja";
            cancelConfig.ReasoningEffort = "low";
            using (var dialog = new SettingsDialog(cancelConfig))
            {
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(-4000, -4000);
                dialog.Show();
                Check(dialog.TargetBoxForTest.SelectedIndex == 3, "settings reflects the saved target");
                Check(dialog.ReasoningBoxForTest.SelectedIndex == 3, "settings reflects the saved reasoning");
                dialog.CancelButtonForTest.PerformClick();
                Check(dialog.DialogResult == DialogResult.Cancel, "settings cancel result");
            }
        }

        private static void CheckAnswerWindow()
        {
            var sent = new List<Dictionary<string, object>>();
            int closed = 0;
            using (var win = new AnswerWindow(
                new HelperConfig(), "ask", "selected source text", false, new Point(240, 200), false,
                sent.Add, w => closed++))
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(-4000, -4000);
                win.Show();
                win.Begin();

                var initial = sent.Last();
                Check((string)initial["type"] == "run" && (string)initial["action"] == "ask" &&
                    (string)initial["text"] == "selected source text" &&
                    !initial.ContainsKey("followup") && !initial.ContainsKey("turns"),
                    "initial ask payload");

                Check(win.InputBox.Visible && win.InputBox.Parent.Visible, "ask composer is always visible");
                Check(win.InputBox.Parent.Top >= win.TranscriptView.Bottom,
                    "follow-up input is below the transcript");
                Check(win.MaximizeBox, "answer window can be maximized");
                Check(win.Width > NativeMethods.Scale(420, NativeMethods.GetDpiScale(IntPtr.Zero)),
                    "answer window opens with a table-friendly default width");
                Check(win.TurnCount == 0, "no completed turn before the first answer");
                Check(!win.SendButton.Enabled, "send disabled without a completed answer");
                var buttonTexts = AllControls(win).OfType<Button>().Select(button => button.Text).ToList();
                Check(buttonTexts.Contains("复制") && buttonTexts.Contains("保存") && buttonTexts.Contains("发送"),
                    "conversation actions are present");
                Check(!buttonTexts.Any(t => t.Contains("对照") || t.Contains("追问") || t.Contains("优化") ||
                    t.Contains("替换")), "removed comparison/replace/follow-up-button controls are absent");
                Check(!win.TranscriptBox.Text.Contains("对照"), "transcript has no compare UI");

                string firstId = win.CurrentRequestId;
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", firstId }, { "text", "**你 " }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", firstId },
                    { "text", "好** 和 `code`\n\n## 标题\n\n- 条目\n\n```js\nlet x = 1;\n```" }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", firstId }, { "provider", "fixture" }, { "model", "fixture-model" }
                });
                Check(win.TurnCount == 1 && !win.IsStreaming, "first answer completed");
                Check(win.TranscriptBox.Text.Contains("你 好"), "stream deltas preserve spaces");
                Check(!win.TranscriptBox.Text.Contains("**") && !win.TranscriptBox.Text.Contains("`code`"),
                    "markdown markers are rendered instead of shown raw");
                Check(!win.TranscriptBox.Text.Contains("##") && !win.TranscriptBox.Text.Contains("```"),
                    "markdown block markers are rendered instead of shown raw");
                Check(win.TranscriptBox.Text.Contains("标题") && win.TranscriptBox.Text.Contains("条目") &&
                    win.TranscriptBox.Text.Contains("let x = 1;") && win.TranscriptBox.Text.Contains("•"),
                    "markdown heading, list and code block are rendered");
                int boldStart = win.TranscriptBox.Text.IndexOf("你 好", StringComparison.Ordinal);
                win.TranscriptBox.Select(boldStart, 3);
                Font boldFont = win.TranscriptBox.SelectionFont;
                Check(boldFont != null && boldFont.Bold, "markdown bold is applied");
                int codeStart = win.TranscriptBox.Text.IndexOf("code", StringComparison.Ordinal);
                win.TranscriptBox.Select(codeStart, 4);
                Font codeFont = win.TranscriptBox.SelectionFont;
                Check(codeFont != null && codeFont.Name == "Consolas", "inline code uses a monospace font");
                win.TranscriptBox.Select(win.TranscriptBox.TextLength, 0);
                Check(win.SaveButton.Text == "保存", "save is available after an answer");

                win.InputBox.Text = "继续问";
                Application.DoEvents();
                Check(win.SendButton.Enabled, "send enabled after typing a follow-up");
                int beforeFollowup = sent.Count;
                win.SendButton.PerformClick();
                Check(sent.Count == beforeFollowup + 1, "follow-up click sends a request");
                var followup = sent.Last();
                Check((string)followup["type"] == "run" && (string)followup["action"] == "ask" &&
                    (string)followup["followup"] == "继续问" &&
                    ((Array)followup["turns"]).Length == 1 &&
                    (string)followup["provider"] == "fixture" && (string)followup["model"] == "fixture-model",
                    "follow-up carries the conversation and model route");
                string secondId = win.CurrentRequestId;
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", secondId }, { "text", "再答" }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", secondId }, { "provider", "fixture" }, { "model", "fixture-model" }
                });
                Check(win.TurnCount == 2 && win.TranscriptBox.Text.Contains("继续问") &&
                    win.TranscriptBox.Text.Contains("再答"), "second answer completed and rendered");

                Check(win.SaveButton.Enabled, "save enabled after completed turns");
                win.SaveButton.PerformClick();
                var workspaceQuery = sent.Last();
                Check((string)workspaceQuery["type"] == "workspaces", "save queries workspaces first");
                string queryId = (string)workspaceQuery["requestId"];

                var timer = new System.Windows.Forms.Timer { Interval = 40 };
                timer.Tick += (s, e) =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "保存到对话");
                    if (dialog == null) return;
                    timer.Stop();
                    var controls = AllControls(dialog).ToList();
                    var combo = controls.OfType<ComboBox>().Single();
                    Check(combo.Items.Count == 2, "save dialog lists workspace and ungrouped");
                    Check(combo.Items[1].ToString().Contains("未分组"), "ungrouped save target is visible");
                    combo.SelectedIndex = 1;
                    var title = controls.OfType<TextBox>().Single();
                    title.Text = "保存测试标题";
                    var ok = controls.OfType<Button>().Single(button => button.Text == "保存");
                    Check(ok.Enabled, "save becomes enabled after selecting a target");
                    ok.PerformClick();
                };
                timer.Start();
                try
                {
                    win.HandleHostMessage(new Dictionary<string, object> {
                        { "type", "workspaces" }, { "requestId", queryId },
                        { "workspaces", new object[] {
                            new Dictionary<string, object> { { "id", "ws" }, { "title", "项目" }, { "path", "sample" } },
                            new Dictionary<string, object> { { "id", "__ungrouped__" }, { "title", "未分组（不归入工作区）" }, { "path", "" } }
                        } }
                    });
                }
                finally
                {
                    timer.Dispose();
                }

                var save = sent.Last();
                Check((string)save["type"] == "saveConversation" && (string)save["workspaceId"] == "__ungrouped__" &&
                    (string)save["title"] == "保存测试标题" && ((Array)save["turns"]).Length == 2 &&
                    ((string)save["saveId"]).Length == 32, "save payload uses the chosen ungrouped target");
                string saveId = (string)save["requestId"];
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "saved" }, { "requestId", saveId }, { "id", "saved-session-id" }
                });
                Check(win.SaveButton.Text == "已保存" && !win.SaveButton.Enabled, "successful save feedback");
                win.Close();
                Application.DoEvents();
            }
            Check(closed == 1, "answer window notifies the app context when closed");

            using (var translate = new AnswerWindow(
                new HelperConfig(), "translate", "hello", false, new Point(240, 200), false, sent.Add, w => { }))
            {
                translate.StartPosition = FormStartPosition.Manual;
                translate.Location = new Point(-4000, -4000);
                translate.Show();
                translate.Begin();
                Check((string)sent.Last()["action"] == "translate", "translate action payload");
                Check(!translate.InputBox.Visible, "translate has no follow-up input");
                translate.Close();
                Application.DoEvents();
            }
        }

        private static void CheckImageWindow()
        {
            const string prompt = "请识别这张截图中的内容并解释。";
            const string imagePath = "C:\\shots\\test.png";
            var sent = new List<Dictionary<string, object>>();
            using (var win = new AnswerWindow(
                new HelperConfig(), "ask", prompt, false, new Point(240, 200), false,
                sent.Add, w => { }, imagePath, 1600, 900))
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(-4000, -4000);
                win.Show();
                win.Begin();

                Check(win.Text == "问AI · 截图", "image window title");
                var initial = sent.Last();
                Check((string)initial["type"] == "run" && (string)initial["action"] == "ask" &&
                    (string)initial["text"] == prompt && (string)initial["imagePath"] == imagePath,
                    "image run carries the screenshot path");
                Check(win.InputBox.Visible, "ask image keeps the follow-up composer");
                Check(win.TranscriptBox.Text.Contains("截图") && win.TranscriptBox.Text.Contains("1600") &&
                    win.TranscriptBox.Text.Contains("900"), "image source label shows dimensions");

                string firstId = win.CurrentRequestId;
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", firstId }, { "text", "图中是一张示例截图。" }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", firstId }, { "provider", "fixture" }, { "model", "fixture-model" }
                });
                Check(win.TurnCount == 1, "image answer completed");
                Check(win.TranscriptBox.Text.Contains("图中是一张示例截图。"), "image answer rendered");

                win.InputBox.Text = "图片里的标题是什么？";
                Application.DoEvents();
                Check(win.SendButton.Enabled, "image follow-up composer enabled");
                win.SendButton.PerformClick();
                var followup = sent.Last();
                Check((string)followup["followup"] == "图片里的标题是什么？" &&
                    (string)followup["imagePath"] == imagePath, "image follow-up keeps the screenshot");
                var turns = (Array)followup["turns"];
                var firstTurn = (Dictionary<string, object>)turns.GetValue(0);
                Check((string)firstTurn["question"] == prompt, "image first turn remembers its prompt");
                win.Close();
                Application.DoEvents();
            }

            using (var win = new AnswerWindow(
                new HelperConfig(), "translate", "请先提取这张截图中的文字，然后翻译。", false,
                new Point(240, 200), false, sent.Add, w => { }, imagePath, 1600, 900))
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(-4000, -4000);
                win.Show();
                win.Begin();
                Check(win.Text == "翻译 · 截图" && !win.InputBox.Visible, "image translation has no composer");
                Check((string)sent.Last()["imagePath"] == imagePath, "image translation carries the screenshot");
                win.Close();
                Application.DoEvents();
            }
        }

        // Query only handles created by this test. Never inspect the user's focused
        // window or change focus. UI Automation must run off the window's UI thread.
        private static SelectionCapturer.UiaResult ReadControl(Control control, int limit, Control pointed = null)
        {
            IntPtr handle = control.Handle;
            IntPtr target = pointed == null ? IntPtr.Zero : pointed.Handle;
            SelectionCapturer.UiaResult selection = null;
            Exception failure = null;
            var reader = new Thread(() =>
            {
                try
                {
                    var element = AutomationElement.FromHandle(handle);
                    selection = pointed == null
                        ? SelectionCapturer.ReadElement(element, limit)
                        : SelectionCapturer.ReadSelection(element, limit,
                            () => AutomationElement.FromHandle(target), () => true);
                }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true };
            reader.SetApartmentState(ApartmentState.MTA);
            reader.Start();
            var watch = Stopwatch.StartNew();
            while (!reader.Join(5))
            {
                Application.DoEvents();
                if (watch.ElapsedMilliseconds > 3000) throw new TimeoutException("UI Automation");
            }
            if (failure != null) throw failure;
            return selection;
        }

        private static void WaitForUi(Func<bool> condition, int timeoutMs, string message)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                if (condition()) return;
                if (DateTime.UtcNow >= deadline) throw new TimeoutException(message);
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static string ExecuteScript(AnswerView view, string script, int timeoutMs = 10000)
        {
            Task<string> task = view.ExecuteScriptForTest(script);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!task.IsCompleted)
            {
                if (DateTime.UtcNow >= deadline) throw new TimeoutException("WebView2 script timed out: " + script);
                Application.DoEvents();
                Thread.Sleep(10);
            }
            return task.GetAwaiter().GetResult();
        }

        private static void CheckWebAnswerView()
        {
            var sent = new List<Dictionary<string, object>>();
            using (var win = new AnswerWindow(
                CreateSampleConfig(), "ask", "项目进度表", false, new Point(240, 200), false,
                sent.Add, w => { }))
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(80, 80);
                win.Show();
                win.Begin();
                WaitForUi(delegate
                {
                    if (win.TranscriptView.IsWebFailedForTest)
                        throw new InvalidOperationException("WebView2 failed to initialize for the answer window.");
                    return win.TranscriptView.IsWebReadyForTest;
                }, 20000, "WebView2 page did not become ready");

                string requestId = win.CurrentRequestId;
                string markdown =
                    "### 进度表\n\n" +
                    "| 活动 | 最早开始 | 最迟开始 | 松弛时间 |\n" +
                    "| --- | --- | --- | --- |\n" +
                    "| 2.3 | $71$ | $83$ | $12$ |\n" +
                    "| 2.4 | $81$ | $93$ | $\\frac{12}{1}$ |\n" +
                    "| 2.5 | $91$ | $103$ | $12$ |\n\n" +
                    "进度公式：$$\\Delta = \\frac{a}{b}$$\n\n" +
                    "$$\n\\begin{pmatrix}1&2\\\\3&4\\end{pmatrix}\n$$\n\n" +
                    "**重点**：`let x = 1;`";
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", requestId }, { "text", markdown }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", requestId },
                    { "provider", "fixture" }, { "model", "fixture-model" }
                });

                WaitForUi(() => ExecuteScript(win.TranscriptView,
                    "document.querySelectorAll('#content table').length") == "1",
                    15000, "Markdown table did not render");
                Check(ExecuteScript(win.TranscriptView,
                    "document.querySelectorAll('#content .table-scroll').length") == "1",
                    "table has a horizontal-scroll wrapper");
                Check(int.Parse(ExecuteScript(win.TranscriptView,
                    "document.querySelectorAll('#content .katex').length")) >= 7,
                    "inline and display formulas are rendered by KaTeX");
                Check(ExecuteScript(win.TranscriptView,
                    "document.querySelectorAll('#content .katex-display').length") != "0",
                    "display math is present");
                Check(ExecuteScript(win.TranscriptView,
                    "document.querySelectorAll('#content td .katex').length") != "0",
                    "formulas inside table cells render");
                Check(ExecuteScript(win.TranscriptView,
                    "document.querySelector('#content').innerText.includes('进度表')") == "true",
                    "heading text is visible");
                Check(ExecuteScript(win.TranscriptView,
                    "!document.querySelector('#content').innerText.includes('$$')") == "true",
                    "display math is not left as raw dollar syntax");
                Check(ExecuteScript(win.TranscriptView,
                    "!document.querySelector('#content').innerText.includes('| ---')") == "true",
                    "table separator is not left as raw text");
                Check(ExecuteScript(win.TranscriptView,
                    "document.querySelectorAll('#content .block-label').length") != "0",
                    "source and answer labels are rendered");
                Check(!win.TranscriptView.IsUsingFallbackForTest,
                    "WebView2, not the RichTextBox fallback, is active");

                float scale = NativeMethods.GetDpiScale(IntPtr.Zero);
                win.Width = Math.Max(win.MinimumSize.Width, NativeMethods.Scale(600, scale));
                Application.DoEvents();
                int narrowWidth = win.Width;
                win.Begin();
                string wideId = win.CurrentRequestId;
                string wideTable =
                    "| 活动编号 | 最早开始时间 | 最迟开始时间 | 总时差 | 自由时差 | 前置活动 |\n" +
                    "| --- | --- | --- | --- | --- | --- |\n" +
                    "| A-2.4 | 81 天 | 93 天 | 12 天 | 12 天 | A-2.3、A-2.2 与 A-2.1 |\n" +
                    "| A-2.5 | 91 天 | 103 天 | 12 天 | 0 天 | A-2.4 与 A-2.3 |\n";
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", wideId }, { "text", wideTable }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", wideId },
                    { "provider", "fixture" }, { "model", "fixture-model" }
                });
                WaitForUi(() => win.Width > narrowWidth, 10000, "wide table did not auto-expand the window");
                Check(int.Parse(ExecuteScript(win.TranscriptView,
                    "document.querySelectorAll('#content table').length")) >= 2,
                    "second table rendered before auto-fit");
                win.Close();
                Application.DoEvents();
            }
        }

        private static void CheckReasoningControls()
        {
            var sent = new List<Dictionary<string, object>>();
            using (var win = new AnswerWindow(
                CreateSampleConfig(), "ask", "selected", false, new Point(240, 200), false,
                sent.Add, w => { }))
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(-4000, -4000);
                win.Show();
                Check(win.EffortSliderForTest.SelectedEffortId == "high",
                    "speed slider starts on the effective default effort");
                Check(win.EffortSliderForTest.Enabled, "speed slider is enabled when the model has tiers");
                Check(!win.DefaultEffortButtonForTest.Enabled, "default button is idle without a per-chat override");
                win.EffortSliderForTest.SelectedIndex = 0;
                Check(win.EffortSliderForTest.SelectedEffortId == "off", "slider reaches the fastest tier");
                Check(win.DefaultEffortButtonForTest.Enabled, "changing the slider enables the reset action");
                win.Begin();
                Check((string)sent.Last()["reasoningEffort"] == "off", "per-chat speed override travels with the run");
                string firstId = win.CurrentRequestId;
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "delta" }, { "requestId", firstId }, { "text", "ok" }
                });
                win.HandleHostMessage(new Dictionary<string, object> {
                    { "type", "done" }, { "requestId", firstId },
                    { "provider", "fixture" }, { "model", "fixture-model" }
                });
                win.EffortSliderForTest.SelectedIndex = 3;
                Check(win.EffortSliderForTest.SelectedEffortId == "max", "slider reaches the deepest tier");
                win.InputBox.Text = "继续";
                Application.DoEvents();
                win.SendButton.PerformClick();
                Check((string)sent.Last()["reasoningEffort"] == "max", "next turns use the newly selected speed");
                win.DefaultEffortButtonForTest.PerformClick();
                Check(win.EffortSliderForTest.SelectedEffortId == "high", "reset follows the configured default again");
                Check(!win.DefaultEffortButtonForTest.Enabled, "reset clears the per-chat override");
                win.Close();
                Application.DoEvents();
            }
        }

        private static void CheckSelection()
        {
            using (var window = new Form())
            using (var editor = new TextBox { Parent = window, Text = "ABC 选择文本 XYZ" })
            using (var button = new Button { Parent = window, Text = "No text selection here" })
            using (var password = new TextBox { Parent = window, UseSystemPasswordChar = true, Text = "fixture" })
            {
                GC.KeepAlive(window.Handle);
                GC.KeepAlive(editor.Handle);
                editor.Select(4, 4);
                var selection = ReadControl(editor, 16);
                Check(selection != null && selection.SelectedText == "选择文本", "UI Automation reads just the selection");
                Check(ReadControl(editor, 2).SelectedText == "选择", "bounded UI Automation read");
                var viaPointer = ReadControl(button, 16, editor);
                Check(viaPointer != null && viaPointer.Route == "pointer" && viaPointer.SelectedText == "选择文本",
                    "a focused button must not hide the selection at the mouse press");
                Check(ReadControl(password, 16, editor) == null && ReadControl(button, 16, password) == null,
                    "no fallback through a password field");
                editor.Select(4, 0);
                var caret = ReadControl(editor, 16);
                Check(caret != null && !caret.CanCopy && string.IsNullOrEmpty(caret.SelectedText),
                    "do not copy an unselected line");
                password.SelectAll();
                Check(ReadControl(password, 16) == null, "password field excluded");
            }
        }

        private static string CurrentText(IntPtr owner)
        {
            Check(NativeMethods.OpenClipboard(owner), "open for verification");
            try
            {
                IntPtr data = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
                IntPtr pointer = NativeMethods.GlobalLock(data);
                try { return Marshal.PtrToStringUni(pointer); }
                finally { NativeMethods.GlobalUnlock(data); }
            }
            finally { NativeMethods.CloseClipboard(); }
        }

        private static void CheckClipboard(IntPtr owner)
        {
            string original = "原剪贴板 🌱";
            Check(ClipboardHelper.SetEphemeralText(owner, original), "copy result with a valid window owner");
            Check(CurrentText(owner) == original, "Unicode result");
            uint history = NativeMethods.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            Check(NativeMethods.IsClipboardFormatAvailable(history), "clipboard history exclusion");
            var slots = new List<ClipboardHelper.ClipSlot>();
            uint sequence;
            uint pid = (uint)Process.GetCurrentProcess().Id;
            try
            {
                Check(ClipboardHelper.TrySnapshot(owner, slots, out sequence), "snapshot all text formats");
                Check(ClipboardHelper.SetEphemeralText(owner, "copied selection"), "source copy");
                uint copied = NativeMethods.GetClipboardSequenceNumber();
                Check(ClipboardHelper.SetEphemeralText(owner, "newer clipboard"), "concurrent copy");
                Check(ClipboardHelper.ReadAndRestore(owner, pid, copied, 100, slots, () => true) == "", "reject stale sequence");
                Check(CurrentText(owner) == "newer clipboard", "newer clipboard survived");
                copied = NativeMethods.GetClipboardSequenceNumber();
                Check(ClipboardHelper.ReadAndRestore(owner, pid + 1, copied, 100, slots, () => true) == "", "reject other writer");
                Check(CurrentText(owner) == "newer clipboard", "other writer survived");
                copied = NativeMethods.GetClipboardSequenceNumber();
                Check(ClipboardHelper.ReadAndRestore(owner, pid, copied, 5, slots, () => true) == "newer", "bounded capture");
                Check(CurrentText(owner) == original, "original text restored");
            }
            finally
            {
                foreach (var slot in slots) if (slot.Data != IntPtr.Zero) NativeMethods.GlobalFree(slot.Data);
            }

            uint privateFormat = NativeMethods.RegisterClipboardFormat("DshSelectQaTest-PrivateObject");
            Check(NativeMethods.OpenClipboard(owner), "open for private format");
            try
            {
                Check(NativeMethods.EmptyClipboard(), "empty private clipboard");
                IntPtr data = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, new UIntPtr(4));
                Check(NativeMethods.SetClipboardData(privateFormat, data) != IntPtr.Zero, "set private format");
            }
            finally { NativeMethods.CloseClipboard(); }
            Check(!ClipboardHelper.TrySnapshot(owner, new List<ClipboardHelper.ClipSlot>(), out sequence),
                "skip unsupported format");
            Check(NativeMethods.IsClipboardFormatAvailable(privateFormat), "private format survived");
        }
    }
}
