# WebView2 SDK

These files are bundled so `AskLensHelper.exe` can embed WebView2 without
requiring a build-time NuGet restore. They come from
`Microsoft.Web.WebView2` **1.0.4402.50**:

- `Microsoft.Web.WebView2.Core.dll` — `lib/net462`
- `Microsoft.Web.WebView2.WinForms.dll` — `lib/net462`
- `WebView2Loader.dll` — `build/native/x64`

`LICENSE.txt` is the upstream BSD-3-Clause license from that NuGet package.
The WebView2 Runtime itself is a Microsoft Edge component installed on the
user's machine (Windows 10/11 normally ships it); this directory does not
redistribute the runtime.

At runtime these files are copied next to `AskLensHelper.exe` by
`lib/runtime-builder.js`. Without a runtime, the helper falls back to its
RichTextBox renderer.
