using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshSelect
{
    internal sealed class DshSelectAppContext : ApplicationContext
    {
        private const string ImageAskQuestion = "请识别这张截图中的内容并解释。";
        private const string ImageTranslateQuestion = "请先提取这张截图中的文字，然后翻译。";

        private readonly int _parentPid;
        private readonly int _ownPid;
        private readonly HelperConfig _config = new HelperConfig();
        private readonly Form _marshalHost;
        private readonly SelectionToolbarForm _toolbar;
        private readonly object _stdoutLock = new object();
        private readonly StreamWriter _stdoutWriter;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        private readonly System.Windows.Forms.Timer _clipboardTimer;

        private AnswerWindow _answerWindow;
        private SettingsDialog _settingsDialog;
        private Process _parentProcess;

        private uint _lastClipboardSequence;
        private string _pendingImagePath = "";
        private int _pendingImageWidth;
        private int _pendingImageHeight;

        private NativeMethods.LowLevelMouseProc _mouseProc;
        private NativeMethods.LowLevelKeyboardProc _keyProc;
        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _keyHook = IntPtr.Zero;

        private volatile bool _isShuttingDown;
        private bool _hasHostConfig;
        private bool _pendingTruncated;
        private bool _pendingPreferAbove;

        private int _selectionGen;
        private int _pendingCapture;
        private bool _mouseDownTracking;
        private bool _ignoreCurrentDrag;
        private NativeMethods.POINT _downPt;
        private long _downTick;
        private IntPtr _downFgHwnd;
        private NativeMethods.RECT _downFgRect;
        private long _lastClickUpTick;
        private NativeMethods.POINT _lastClickUpPt;
        private int _clickStreak;

        public DshSelectAppContext(int parentPid)
        {
            _parentPid = parentPid;
            _ownPid = Process.GetCurrentProcess().Id;
            _stdoutWriter = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
            {
                AutoFlush = true
            };

            _marshalHost = new Form
            {
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.FixedToolWindow,
                WindowState = FormWindowState.Minimized,
                Opacity = 0
            };
            // Create the handle used for marshalling work onto the UI thread.
            IntPtr marshalHandle = _marshalHost.Handle;
            GC.KeepAlive(marshalHandle);

            _toolbar = new SelectionToolbarForm(_config, HandleActionSelected, OpenSettings);
            InstallHooks();
            StartParentWatchdog();
            StartStdinReader();

            _lastClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
            _clipboardTimer = new System.Windows.Forms.Timer { Interval = 250 };
            _clipboardTimer.Tick += (s, e) => PollClipboardImage();
            _clipboardTimer.Start();

            SendJson(new Dictionary<string, object>
            {
                { "type", "ready" },
                { "version", "2.4.0" },
                { "pid", _ownPid }
            });
        }

        private bool IsOwnWindowAt(Point screenPoint)
        {
            if (_toolbar.ContainsScreenPoint(screenPoint)) return true;
            if (_answerWindow != null && !_answerWindow.IsDisposed &&
                _answerWindow.Visible && _answerWindow.Bounds.Contains(screenPoint)) return true;
            if (_settingsDialog != null && !_settingsDialog.IsDisposed &&
                _settingsDialog.Visible && _settingsDialog.Bounds.Contains(screenPoint)) return true;
            return false;
        }

        private void PollClipboardImage()
        {
            if (_isShuttingDown) return;
            uint sequence = NativeMethods.GetClipboardSequenceNumber();
            if (sequence == _lastClipboardSequence) return;
            if (!_hasHostConfig || string.IsNullOrWhiteSpace(_config.ScreenshotDir) || _settingsDialog != null)
            {
                _lastClipboardSequence = sequence;
                return;
            }

            try
            {
                if (!Clipboard.ContainsImage())
                {
                    _lastClipboardSequence = sequence;
                    return;
                }
                using (Image image = Clipboard.GetImage())
                {
                    if (image == null)
                    {
                        _lastClipboardSequence = sequence;
                        return;
                    }
                    _lastClipboardSequence = sequence;
                    string path = SaveScreenshotImage(image);
                    if (string.IsNullOrEmpty(path)) return;
                    _pendingImagePath = path;
                    _pendingImageWidth = image.Width;
                    _pendingImageHeight = image.Height;
                    _pendingTruncated = false;
                    _pendingPreferAbove = false;
                    Interlocked.Increment(ref _selectionGen);
                    Interlocked.Exchange(ref _pendingCapture, 0);
                    string capturedPath = path;
                    RunOnUi(() =>
                    {
                        if (_isShuttingDown || _pendingImagePath != capturedPath) return;
                        _toolbar.ShowForImage(capturedPath, Cursor.Position, false);
                    });
                }
            }
            catch
            {
                // The clipboard can be briefly locked by the screenshot tool;
                // keep the old sequence so a later tick retries the same image.
            }
        }

        private string SaveScreenshotImage(Image image)
        {
            if (image == null || string.IsNullOrWhiteSpace(_config.ScreenshotDir)) return "";
            try
            {
                Directory.CreateDirectory(_config.ScreenshotDir);
                string path = Path.Combine(_config.ScreenshotDir, "shot-" + Guid.NewGuid().ToString("N") + ".png");
                using (var copy = new Bitmap(image))
                {
                    copy.Save(path, ImageFormat.Png);
                }
                return path;
            }
            catch
            {
                return "";
            }
        }

        private void RunOnUi(Action action)
        {
            if (_isShuttingDown) return;
            try
            {
                if (_marshalHost.IsHandleCreated && !_marshalHost.IsDisposed) _marshalHost.BeginInvoke(action);
            }
            catch { }
        }

        private void SendJson(Dictionary<string, object> payload)
        {
            try
            {
                string line = _json.Serialize(payload);
                lock (_stdoutLock)
                {
                    _stdoutWriter.WriteLine(line);
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------------
        // Global hooks and selection capture
        // ---------------------------------------------------------------------
        private void InstallHooks()
        {
            _mouseProc = MouseHookCallback;
            _keyProc = KeyboardHookCallback;
            using (var currentProcess = Process.GetCurrentProcess())
            using (var currentModule = currentProcess.MainModule)
            {
                IntPtr module = NativeMethods.GetModuleHandle(currentModule != null ? currentModule.ModuleName : null);
                _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, module, 0);
                if (_mouseHook == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                _keyHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyProc, module, 0);
                if (_keyHook == IntPtr.Zero)
                {
                    int code = Marshal.GetLastWin32Error();
                    UninstallHooks();
                    throw new System.ComponentModel.Win32Exception(code);
                }
            }
        }

        private void UninstallHooks()
        {
            if (_mouseHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            if (_keyHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyHook);
                _keyHook = IntPtr.Zero;
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_isShuttingDown)
            {
                int message = wParam.ToInt32();
                bool isLeft = message == NativeMethods.WM_LBUTTONDOWN || message == NativeMethods.WM_LBUTTONUP;
                bool isWheel = message == NativeMethods.WM_MOUSEWHEEL;
                bool isOtherClick = message == NativeMethods.WM_RBUTTONDOWN || message == NativeMethods.WM_MBUTTONDOWN;
                if (isWheel || isOtherClick || message == NativeMethods.WM_LBUTTONDOWN) CancelPendingCapture();

                if (isLeft || isWheel || isOtherClick)
                {
                    var pt = new NativeMethods.POINT
                    {
                        X = Marshal.ReadInt32(lParam, 0),
                        Y = Marshal.ReadInt32(lParam, 4)
                    };
                    long tick = Environment.TickCount;
                    RunOnUi(() => HandleMouseEventOnUi(message, pt, tick));
                }
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void HandleMouseEventOnUi(int message, NativeMethods.POINT pt, long tick)
        {
            if (_isShuttingDown) return;
            var screenPoint = new Point(pt.X, pt.Y);

            if (message == NativeMethods.WM_RBUTTONDOWN || message == NativeMethods.WM_MBUTTONDOWN)
            {
                Interlocked.Increment(ref _selectionGen);
                _mouseDownTracking = false;
                if (_toolbar.Visible) _toolbar.HideAndClear();
                return;
            }

            if (message == NativeMethods.WM_MOUSEWHEEL)
            {
                if (_toolbar.Visible && !_toolbar.ContainsScreenPoint(screenPoint)) _toolbar.HideAndClear();
                return;
            }

            if (message == NativeMethods.WM_LBUTTONDOWN)
            {
                Interlocked.Increment(ref _selectionGen);
                bool insideOwn = IsOwnWindowAt(screenPoint);
                if (_toolbar.Visible && !_toolbar.ContainsScreenPoint(screenPoint)) _toolbar.HideAndClear();

                if (insideOwn)
                {
                    _ignoreCurrentDrag = true;
                    _mouseDownTracking = false;
                    return;
                }

                _ignoreCurrentDrag = false;
                _mouseDownTracking = true;
                _downPt = pt;
                _downTick = tick;
                _downFgHwnd = NativeMethods.RootAt(pt);
                if (_downFgHwnd == IntPtr.Zero) _downFgHwnd = NativeMethods.GetForegroundWindow();
                if (_downFgHwnd != IntPtr.Zero)
                {
                    NativeMethods.GetWindowRect(_downFgHwnd, out _downFgRect);
                }
                return;
            }

            if (message == NativeMethods.WM_LBUTTONUP)
            {
                if (_ignoreCurrentDrag)
                {
                    _ignoreCurrentDrag = false;
                    _mouseDownTracking = false;
                    return;
                }
                if (!_mouseDownTracking) return;
                _mouseDownTracking = false;
                if (!_hasHostConfig) return;

                long elapsed = unchecked((uint)(tick - _downTick));
                int dx = pt.X - _downPt.X;
                int dy = pt.Y - _downPt.Y;
                int distanceSquared = dx * dx + dy * dy;

                if (distanceSquared >= 100 && elapsed <= 30000)
                {
                    _clickStreak = 0;
                    int generation = Interlocked.Increment(ref _selectionGen);
                    bool preferAbove = dy < -12;
                    ScheduleCapture(generation, _downPt, pt, _downFgHwnd, _downFgRect, true, preferAbove, 20);
                }
                else if (distanceSquared < 36)
                {
                    if (NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT))
                    {
                        _clickStreak = 0;
                        int generation = Interlocked.Increment(ref _selectionGen);
                        ScheduleCapture(generation, _downPt, pt, _downFgHwnd, _downFgRect, false, false, 30);
                        return;
                    }

                    long sinceLast = unchecked((uint)(tick - _lastClickUpTick));
                    int clickDx = pt.X - _lastClickUpPt.X;
                    int clickDy = pt.Y - _lastClickUpPt.Y;
                    int doubleClickMs = (int)Math.Max(250, Math.Min(700, NativeMethods.GetDoubleClickTime()));
                    if (sinceLast <= doubleClickMs && (clickDx * clickDx + clickDy * clickDy) <= 49)
                    {
                        _clickStreak++;
                        if (_clickStreak >= 2)
                        {
                            int generation = Interlocked.Increment(ref _selectionGen);
                            ScheduleCapture(generation, _downPt, pt, _downFgHwnd, _downFgRect, false, false, 90);
                        }
                    }
                    else
                    {
                        _clickStreak = 1;
                    }
                    _lastClickUpTick = tick;
                    _lastClickUpPt = pt;
                }
            }
        }

        private void CancelPendingCapture()
        {
            if (Interlocked.Exchange(ref _pendingCapture, 0) != 0) Interlocked.Increment(ref _selectionGen);
        }

        private void ScheduleCapture(
            int generation,
            NativeMethods.POINT downPt,
            NativeMethods.POINT upPt,
            IntPtr downFgHwnd,
            NativeMethods.RECT downFgRect,
            bool isDrag,
            bool preferAbove,
            int delayMs)
        {
            IntPtr owner = _marshalHost.Handle;
            Volatile.Write(ref _pendingCapture, generation);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool posted = false;
                try
                {
                    Thread.Sleep(delayMs);
                    if (_isShuttingDown || Volatile.Read(ref _selectionGen) != generation) return;

                    IntPtr foreground = NativeMethods.GetForegroundWindow();
                    if (foreground == IntPtr.Zero || foreground != downFgHwnd) return;
                    Func<bool> stillCurrent = () => !_isShuttingDown && Volatile.Read(ref _selectionGen) == generation &&
                        NativeMethods.GetForegroundWindow() == foreground;

                    uint foregroundPid;
                    NativeMethods.GetWindowThreadProcessId(foreground, out foregroundPid);
                    if ((int)foregroundPid == _ownPid) return;

                    if (isDrag)
                    {
                        NativeMethods.RECT upRect;
                        if (NativeMethods.GetWindowRect(foreground, out upRect) && !upRect.EqualsRect(downFgRect)) return;
                        if (SelectionCapturer.IsNonClientDragStart(foreground, downPt)) return;
                    }

                    bool isTerminal, isExplorer;
                    string process;
                    if (SelectionCapturer.IsIgnoredWindow(foreground, _config, out isTerminal, out isExplorer, out process))
                        return;

                    bool truncated;
                    string captured = SelectionCapturer.Capture(
                        _config, isTerminal, isExplorer, owner, foregroundPid, stillCurrent, out truncated,
                        false, downPt, null);
                    if (!stillCurrent() || string.IsNullOrEmpty(captured))
                    {
                        if (!posted) Interlocked.CompareExchange(ref _pendingCapture, 0, generation);
                        return;
                    }

                    var anchor = new Point(upPt.X, upPt.Y);
                    RunOnUi(() =>
                    {
                        Interlocked.CompareExchange(ref _pendingCapture, 0, generation);
                        if (!stillCurrent()) return;
                        _pendingTruncated = truncated;
                        _pendingPreferAbove = preferAbove;
                        _pendingImagePath = "";
                        _pendingImageWidth = 0;
                        _pendingImageHeight = 0;
                        _toolbar.ShowForSelection(captured, anchor, preferAbove);
                    });
                    posted = true;
                }
                catch { }
                finally
                {
                    if (!posted) Interlocked.CompareExchange(ref _pendingCapture, 0, generation);
                }
            });
        }

        internal static bool DismissSelectionOnKey(int virtualKey, int flags)
        {
            // The clipboard fallback sends Ctrl+C itself; never cancel on that injected key.
            return (flags & NativeMethods.LLKHF_INJECTED) == 0 &&
                virtualKey != NativeMethods.VK_CONTROL && virtualKey != NativeMethods.VK_SHIFT &&
                virtualKey != NativeMethods.VK_MENU && virtualKey != NativeMethods.VK_LWIN && virtualKey != NativeMethods.VK_RWIN &&
                (virtualKey < 0xA0 || virtualKey > 0xA5);
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_isShuttingDown)
            {
                int message = wParam.ToInt32();
                if (message == NativeMethods.WM_KEYDOWN || message == NativeMethods.WM_SYSKEYDOWN)
                {
                    bool toolbarVisible = _toolbar.Visible;
                    if (toolbarVisible || Volatile.Read(ref _pendingCapture) != 0)
                    {
                        int virtualKey = Marshal.ReadInt32(lParam, 0);
                        int flags = Marshal.ReadInt32(lParam, 8);
                        if (DismissSelectionOnKey(virtualKey, flags))
                        {
                            CancelPendingCapture();
                            if (toolbarVisible) RunOnUi(() => { _toolbar.HideAndClear(); });
                        }
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_keyHook, nCode, wParam, lParam);
        }

        // ---------------------------------------------------------------------
        // Toolbar actions and the single answer window
        // ---------------------------------------------------------------------
        private void HandleActionSelected(string action, string selectedText, string imagePath, Point anchor)
        {
            bool isImage = !string.IsNullOrEmpty(imagePath);
            if (_isShuttingDown || (!isImage && string.IsNullOrEmpty(selectedText))) return;
            _toolbar.HideAndClear();
            if (!_hasHostConfig) return;

            if (_answerWindow != null && !_answerWindow.IsDisposed)
            {
                try { _answerWindow.Close(); } catch { }
            }

            string question = selectedText;
            int imageWidth = 0;
            int imageHeight = 0;
            if (isImage)
            {
                question = action == "translate" ? ImageTranslateQuestion : ImageAskQuestion;
                imageWidth = _pendingImageWidth;
                imageHeight = _pendingImageHeight;
            }

            var window = new AnswerWindow(
                _config,
                action,
                question,
                isImage ? false : _pendingTruncated,
                anchor,
                isImage ? false : _pendingPreferAbove,
                SendJson,
                HandleAnswerWindowClosed,
                isImage ? imagePath : null,
                imageWidth,
                imageHeight);
            _pendingTruncated = false;
            _pendingImagePath = "";
            _pendingImageWidth = 0;
            _pendingImageHeight = 0;
            _answerWindow = window;
            window.Show();
            window.Activate();
            window.Begin();
        }

        private void HandleAnswerWindowClosed(AnswerWindow window)
        {
            if (_answerWindow == window) _answerWindow = null;
        }

        private void OpenSettings()
        {
            if (_isShuttingDown) return;
            _pendingImagePath = "";
            _pendingImageWidth = 0;
            _pendingImageHeight = 0;
            if (_settingsDialog != null && !_settingsDialog.IsDisposed)
            {
                _settingsDialog.Activate();
                return;
            }

            var dialog = new SettingsDialog(_config);
            _settingsDialog = dialog;
            try
            {
                DialogResult result = _answerWindow != null && !_answerWindow.IsDisposed
                    ? dialog.ShowDialog(_answerWindow)
                    : dialog.ShowDialog();
                if (result != DialogResult.OK) return;

                SendJson(new Dictionary<string, object>
                {
                    { "type", "updateSettings" },
                    { "requestId", Guid.NewGuid().ToString("N") },
                    { "translateTarget", dialog.TranslateTarget },
                    { "modelProvider", dialog.ModelProvider },
                    { "model", dialog.Model },
                    { "reasoningEffort", dialog.ReasoningEffort }
                });
            }
            finally
            {
                _settingsDialog = null;
                try { dialog.Dispose(); } catch { }
            }
        }

        // ---------------------------------------------------------------------
        // Host protocol
        // ---------------------------------------------------------------------
        private void StartStdinReader()
        {
            var thread = new Thread(() =>
            {
                var readerJson = new JavaScriptSerializer { MaxJsonLength = _json.MaxJsonLength };
                try
                {
                    using (var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
                    {
                        string line;
                        while (!_isShuttingDown && (line = reader.ReadLine()) != null)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            try
                            {
                                var message = readerJson.Deserialize<Dictionary<string, object>>(line);
                                if (message != null) RunOnUi(() => HandleHostMessageOnUi(message));
                            }
                            catch { }
                        }
                    }
                }
                catch { }
                finally
                {
                    RunOnUi(Shutdown);
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private void HandleHostMessageOnUi(Dictionary<string, object> message)
        {
            if (_isShuttingDown) return;
            string type = HelperConfig.Field(message, "type");
            if (string.IsNullOrEmpty(type)) return;

            if (type == "shutdown")
            {
                Shutdown();
                return;
            }
            if (type == "config")
            {
                _config.ApplyFromDictionary(message);
                _hasHostConfig = true;
                if (_answerWindow != null && !_answerWindow.IsDisposed) _answerWindow.OnConfigUpdated();
                return;
            }
            if (type == "settingsError")
            {
                string error = HelperConfig.Field(message, "message");
                if (string.IsNullOrWhiteSpace(error)) error = "保存设置失败。";
                Form owner = _answerWindow != null && !_answerWindow.IsDisposed ? (Form)_answerWindow : null;
                if (owner != null) MessageBox.Show(owner, error, "AskLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else MessageBox.Show(error, "AskLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (type == "delta" || type == "done" || type == "error" ||
                type == "workspaces" || type == "saved" || type == "route")
            {
                if (_answerWindow != null && !_answerWindow.IsDisposed) _answerWindow.HandleHostMessage(message);
            }
        }

        private void StartParentWatchdog()
        {
            if (_parentPid <= 0) return;
            try
            {
                _parentProcess = Process.GetProcessById(_parentPid);
                _parentProcess.EnableRaisingEvents = true;
                _parentProcess.Exited += (s, e) => RunOnUi(Shutdown);
                if (_parentProcess.HasExited) RunOnUi(Shutdown);
            }
            catch
            {
                RunOnUi(Shutdown);
            }
        }

        public void Shutdown()
        {
            if (_isShuttingDown) return;
            _isShuttingDown = true;
            try { if (_parentProcess != null) { _parentProcess.Dispose(); _parentProcess = null; } } catch { }
            try { if (_clipboardTimer != null) { _clipboardTimer.Stop(); _clipboardTimer.Dispose(); } } catch { }
            UninstallHooks();
            try { _toolbar.HideAndClear(); _toolbar.Dispose(); } catch { }
            try { if (_settingsDialog != null && !_settingsDialog.IsDisposed) _settingsDialog.Close(); } catch { }
            try { if (_answerWindow != null && !_answerWindow.IsDisposed) _answerWindow.Close(); } catch { }
            _settingsDialog = null;
            _answerWindow = null;
            try { _marshalHost.Dispose(); } catch { }
            ExitThread();
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            NativeMethods.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            int parentPid = 0;
            string instanceKey = "default";
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--parent-pid" && i + 1 < args.Length)
                    {
                        int parsed;
                        if (int.TryParse(args[i + 1], out parsed)) parentPid = parsed;
                        i++;
                    }
                    else if (args[i] == "--instance-key" && i + 1 < args.Length)
                    {
                        instanceKey = args[i + 1];
                        i++;
                    }
                }
            }

            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\DshSelectQaHelper_" + instanceKey, out createdNew))
            {
                if (!createdNew)
                {
                    Console.WriteLine("{\"type\":\"startupError\",\"reason\":\"instance\"}");
                    Environment.ExitCode = 1;
                    return;
                }
                try
                {
                    var context = new DshSelectAppContext(parentPid);
                    Application.Run(context);
                }
                catch (System.ComponentModel.Win32Exception error)
                {
                    var payload = new Dictionary<string, object>
                    {
                        { "type", "startupError" },
                        { "code", error.NativeErrorCode }
                    };
                    Console.WriteLine(new JavaScriptSerializer().Serialize(payload));
                    Environment.ExitCode = 1;
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }
    }
}
