using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DshSelect
{
    // A local page with a selected paragraph and a separate focused button.
    // Query only this fixture's HWND. Do not take foreground or simulate input.
    internal sealed class WebSelectionChecks : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }

        [STAThread]
        private static int Main()
        {
            NativeMethods.EnableDpiAwareness();
            Application.EnableVisualStyles();
            int exit = 1;
            using (var host = new WebSelectionChecks {
                Opacity = 0, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Location = Point.Empty, Size = new Size(480, 230)
            })
            using (var view = new WebView2 { Dock = DockStyle.Fill })
            {
                host.Controls.Add(view);
                host.Shown += async (sender, args) =>
                {
                    try
                    {
                        var env = await CoreWebView2Environment.CreateAsync(null,
                            System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profile"));
                        await view.EnsureCoreWebView2Async(env);
                        var loaded = new TaskCompletionSource<bool>();
                        view.NavigationCompleted += (s, e) => loaded.TrySetResult(e.IsSuccess);
                        view.NavigateToString("<!doctype html><p id='p'>网页选区 WebView2</p><button id='b'>Focus</button>");
                        if (!await loaded.Task) throw new InvalidOperationException("navigation failed");
                        var focused = await view.ExecuteScriptAsync(
                            "b.focus(); const range=document.createRange(); range.selectNodeContents(p);" +
                            "getSelection().removeAllRanges(); getSelection().addRange(range); document.activeElement===b");
                        if (focused != "true") throw new InvalidOperationException("fixture lost button focus");
                        var root = host.Handle;
                        for (int i = 0; i < 12; i++)
                        {
                            if (await Task.Run(() => CheckSelection(root))) { exit = 0; return; }
                            await Task.Delay(60);
                        }
                        throw new InvalidOperationException("selected paragraph missing from UI Automation");
                    }
                    catch (Exception error) { Console.Error.WriteLine(error); }
                    finally { host.Close(); }
                };
                Application.Run(host);
            }
            return exit;
        }

        private static bool CheckSelection(IntPtr handle)
        {
            var host = AutomationElement.FromHandle(handle);
            var button = host.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.NameProperty, "Focus")));
            if (button == null) return false;
            var leaf = SelectionCapturer.ReadElement(button, 100);
            if (leaf == null || !string.IsNullOrEmpty(leaf.SelectedText)) return false;
            var result = SelectionCapturer.ReadSelection(button, 100, null, () => true);
            return result != null && result.Route == "document" && result.SelectedText == "网页选区 WebView2";
        }
    }
}
