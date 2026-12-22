using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DshSelect
{
    /// <summary>
    /// The answer surface. A WebView2 renders Markdown, tables and KaTeX
    /// locally; the older RichTextBox renderer remains as a fallback when the
    /// WebView2 runtime is unavailable. The raw transcript is never rewritten.
    /// </summary>
    internal sealed class AnswerView : UserControl
    {
        private static Task<CoreWebView2Environment> _sharedEnvironmentTask;
        private static readonly object EnvironmentLock = new object();

        private readonly ThemePalette _palette;
        private readonly float _scale;
        private readonly int _bodyFontPixels;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        private readonly RichTextBox _fallback;
        private readonly WebView2 _browser;
        private readonly string _rendererDir;
        private readonly bool _webViewDisabled;

        private TranscriptDocument _document;
        private bool _fallbackActive = true;
        private bool _browserRequested;
        private bool _webReady;
        private bool _webFailed;
        private bool _disposed;
        private int _revision;

        public event Action<int> ContentWidthMeasured;

        public AnswerView(ThemePalette palette, float scale, int bodyFontPixels)
        {
            _palette = palette;
            _scale = scale;
            _bodyFontPixels = bodyFontPixels;
            _rendererDir = ResolveRendererDir();
            string disabled = Environment.GetEnvironmentVariable("DSH_ASK_LENS_DISABLE_WEBVIEW");
            _webViewDisabled = disabled == "1" ||
                string.Equals(disabled, "true", StringComparison.OrdinalIgnoreCase);

            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            BackColor = _palette.Surface;
            TabStop = false;

            _fallback = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = _palette.Surface,
                ForeColor = _palette.TextPrimary,
                Font = new Font("Microsoft YaHei UI", 13f * _scale, FontStyle.Regular, GraphicsUnit.Pixel),
                ReadOnly = true,
                DetectUrls = false,
                HideSelection = false,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                WordWrap = true,
                TabStop = false,
                Margin = Padding.Empty
            };
            _fallback.HandleCreated += (s, e) => NativeMethods.ApplyTextTheme(_fallback, _palette);
            Controls.Add(_fallback);

            _browser = new WebView2
            {
                Dock = DockStyle.Fill,
                Visible = false,
                Margin = Padding.Empty
            };
            try { _browser.DefaultBackgroundColor = _palette.Surface; } catch { }
            Controls.Add(_browser);
        }

        private int Px(int value) { return NativeMethods.Scale(value, _scale); }

        private static string ResolveRendererDir()
        {
            string overrideDir = Environment.GetEnvironmentVariable("DSH_ASK_LENS_RENDERER_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir)) return Path.GetFullPath(overrideDir);
            string exe = Application.ExecutablePath;
            return Path.Combine(string.IsNullOrEmpty(exe) ? AppDomain.CurrentDomain.BaseDirectory : Path.GetDirectoryName(exe), "renderer");
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!_browserRequested && !_webViewDisabled)
            {
                _browserRequested = true;
                BeginInvoke(new MethodInvoker(InitializeBrowser));
            }
        }

        private static string UserDataFolder()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) local = Path.GetTempPath();
            return Path.Combine(local, "AskLens", "WebView2");
        }

        private static async Task<CoreWebView2Environment> GetEnvironmentAsync()
        {
            Task<CoreWebView2Environment> task;
            lock (EnvironmentLock)
            {
                if (_sharedEnvironmentTask == null)
                {
                    string browserVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
                    if (string.IsNullOrEmpty(browserVersion)) throw new InvalidOperationException("WebView2 Runtime is not installed.");
                    string folder = UserDataFolder();
                    Directory.CreateDirectory(folder);
                    _sharedEnvironmentTask = CoreWebView2Environment.CreateAsync(null, folder);
                }
                task = _sharedEnvironmentTask;
            }
            try
            {
                return await task;
            }
            catch
            {
                lock (EnvironmentLock)
                {
                    if (object.ReferenceEquals(_sharedEnvironmentTask, task)) _sharedEnvironmentTask = null;
                }
                throw;
            }
        }

        private async void InitializeBrowser()
        {
            if (_disposed || _webFailed) return;
            if (_webViewDisabled || !File.Exists(Path.Combine(_rendererDir, "answer.html")))
            {
                UseFallback();
                return;
            }
            try
            {
                CoreWebView2Environment environment = await GetEnvironmentAsync();
                if (_disposed) return;
                await _browser.EnsureCoreWebView2Async(environment);
                if (_disposed) return;
                CoreWebView2 core = _browser.CoreWebView2;
                if (core == null) throw new InvalidOperationException("WebView2 initialization did not return a controller.");
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsZoomControlEnabled = true;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.WebMessageReceived += OnWebMessageReceived;
                core.NavigationStarting += OnNavigationStarting;
                core.NewWindowRequested += OnNewWindowRequested;
                core.NavigationCompleted += OnNavigationCompleted;
                core.SetVirtualHostNameToFolderMapping(
                    "asklens.local",
                    _rendererDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                core.Navigate("https://asklens.local/answer.html");
            }
            catch
            {
                UseFallback();
            }
        }

        private void UseFallback()
        {
            if (_disposed) return;
            _webFailed = true;
            _webReady = false;
            _fallbackActive = true;
            try { _browser.Visible = false; } catch { }
            try { _fallback.Visible = true; _fallback.BringToFront(); } catch { }
            ApplyFallback();
        }

        private void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_disposed) return;
            if (!e.IsSuccess)
            {
                UseFallback();
                return;
            }
            _webReady = true;
            _fallbackActive = false;
            try
            {
                _fallback.Visible = false;
                _browser.Visible = true;
                _browser.BringToFront();
            }
            catch { }
            SendDocument();
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            string uri = e.Uri ?? "";
            if (uri.StartsWith("https://asklens.local/", StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            OpenExternal(uri);
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        }

        private static void OpenExternal(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri)) return;
            if (!(uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                  uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                  uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))) return;
            try
            {
                var info = new System.Diagnostics.ProcessStartInfo(uri);
                info.UseShellExecute = true;
                System.Diagnostics.Process.Start(info);
            }
            catch { }
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var message = _json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                if (message == null || HelperConfig.Field(message, "type") != "metrics") return;
                int width = ReadInt(message, "contentWidth");
                if (width > 0)
                {
                    Action<int> handler = ContentWidthMeasured;
                    if (handler != null) handler(width);
                }
            }
            catch { }
        }

        private static int ReadInt(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return 0;
            try
            {
                if (value is int) return (int)value;
                if (value is long) return (int)(long)value;
                if (value is decimal) return (int)(decimal)value;
                if (value is double) return (int)Math.Ceiling((double)value);
                int parsed;
                return int.TryParse(Convert.ToString(value), out parsed) ? parsed : 0;
            }
            catch { return 0; }
        }

        public void SetDocument(TranscriptDocument document)
        {
            if (_disposed) return;
            _document = document;
            _revision++;
            if (_fallbackActive) ApplyFallback();
            if (_webReady) SendDocument();
        }

        private void ApplyFallback()
        {
            if (_disposed || !_fallbackActive || _fallback == null || _fallback.IsDisposed) return;
            string rtf = _document == null ? "" : _document.ToRtf(_palette, _bodyFontPixels);
            _fallback.SuspendLayout();
            try
            {
                _fallback.Rtf = rtf;
                if (_fallback.TextLength > 0)
                {
                    _fallback.SelectionStart = _fallback.TextLength;
                    _fallback.SelectionLength = 0;
                    _fallback.ScrollToCaret();
                }
            }
            finally { _fallback.ResumeLayout(); }
        }

        private void SendDocument()
        {
            if (_disposed || !_webReady || _document == null) return;
            try
            {
                CoreWebView2 core = _browser.CoreWebView2;
                if (core == null) throw new InvalidOperationException("WebView2 controller is not ready.");
                string json = _document.ToPayloadJson(_json, _palette, _revision);
                core.PostWebMessageAsJson(json);
            }
            catch
            {
                UseFallback();
            }
        }

        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            if (disposing)
            {
                try { if (_browser != null) _browser.Dispose(); } catch { }
                try { if (_fallback != null) _fallback.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        // ---- test hooks ------------------------------------------------------
        internal RichTextBox FallbackBoxForTest { get { return _fallback; } }
        internal WebView2 BrowserForTest { get { return _browser; } }
        internal TranscriptDocument LatestDocumentForTest { get { return _document; } }
        internal bool IsUsingFallbackForTest { get { return _fallbackActive || _webFailed || _webViewDisabled; } }
        internal bool IsWebReadyForTest { get { return _webReady; } }
        internal bool IsWebFailedForTest { get { return _webFailed; } }
        internal bool IsWebViewDisabledForTest { get { return _webViewDisabled; } }

        internal Task<string> ExecuteScriptForTest(string script)
        {
            if (!_webReady || _browser.CoreWebView2 == null)
                throw new InvalidOperationException("WebView2 is not ready.");
            return _browser.CoreWebView2.ExecuteScriptAsync(script);
        }
    }
}
