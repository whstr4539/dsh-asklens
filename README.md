<p align="center">
  <img src="icon.svg" width="96" height="96" alt="AskLens 机器人图标">
</p>

<h1 align="center">AskLens</h1>

<p align="center">
  <strong>在 Windows 任意应用中划词或截图，直接问 AI、翻译，并保存为 DeepSeek Harness 会话。</strong>
</p>

<p align="center">
  <img alt="License MIT" src="https://img.shields.io/badge/license-MIT-blue.svg">
  <img alt="Windows 10/11" src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4?logo=windows&logoColor=white">
  <img alt="DeepSeek Harness 0.2.x" src="https://img.shields.io/badge/DeepSeek%20Harness-0.2.x-4D6BFE">
  <img alt="Node.js 20+" src="https://img.shields.io/badge/Node.js-20%2B-339933?logo=node.js&logoColor=white">
</p>

<p align="center">
  <img src="docs/toolbar.png" alt="AskLens 工具条" width="520">
</p>

AskLens（包名 `dsh-asklens`）是一个 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness)（DSH）的 Windows 原生插件。选中文字，或把截图复制到剪贴板后，鼠标附近会出现一个小工具条：**问AI**、**翻译**、**设置**。

回答在独立的小窗口里流式显示，并按 Markdown 渲染。问AI 窗口底部始终有“继续提问”输入框；完整的问答可以保存为正式 DSH 会话，放进工作区或“未分组”。

代码仓库：[whstr4539/dsh-asklens](https://github.com/whstr4539/dsh-asklens)

## 目录

- [功能](#功能)
- [安装](#安装)
- [使用](#使用)
- [模型与推理等级](#模型与推理等级)
- [保存会话](#保存会话)
- [设计与数据](#设计与数据)
- [开发与测试](#开发与测试)
- [已知限制](#已知限制)
- [致谢与许可](#致谢与许可)

## 功能

- **系统级划词**：在记事本、浏览器、Office、WPS、Electron 应用等任意 Windows 应用里选中文字，选区旁弹出工具条。
- **截图后自动弹出**：使用 `Win+Shift+S`、Windows 截图工具或微信/QQ 截图，只要截图进入剪贴板，工具条就会在鼠标旁出现。
- **两个固定动作**：
  - `问AI`：选中的是问题就直接回答；是文本就解释核心含义、要点和背景。
  - `翻译`：把选中的文字按设置中的目标语言翻译。
- **截图问AI**：识别截图中的文字、界面、人物、物品、图表或代码并解释；追问时继续携带截图。
- **截图翻译**：先完整提取图片中的文字（OCR），再翻译成设置中的目标语言。
- **多轮追问**：问AI 窗口底部常驻输入框；按 `Enter` 发送，`Shift+Enter` 换行。窗口只保留一个当前会话，新操作会替换旧窗口。
- **Markdown、公式和表格渲染**：回答由内嵌 WebView2 渲染，支持标题、强调、行内代码、代码块、列表、引用和链接，也支持 Markdown 表格、行内/独立 LaTeX 公式、矩阵以及 `\ce{}` 化学式。宽表格和长公式可以横向滚动，不会撑破窗口或被截断。复制和保存仍然使用原始 Markdown 文本。
- **窗口尺寸自适应**：回答窗默认以更大的宽高打开，可拖动缩放、双击标题栏或点最大化按钮；遇到宽表格会自动扩展窗口，最多到当前屏幕可视范围。窗口仍可手动缩小，表格和公式会在内容区内滚动。
- **思考速度自由调整**：每个回答窗都有一个“思考速度”滑块，直接覆盖当前模型声明的全部档位（例如 `off / low / high / max`）；拖动后从下一次请求开始生效，同一窗口的追问会沿用。齿轮设置和 DSH 设置页继续管理全局默认、模型和“自动最快”；窗口里的“默认”按钮清除本次覆盖。
- **模型与推理等级可设置**：默认跟随 DSH 当前默认模型和推理等级，也可以指定 DSH 中任意已配置模型，以及模型支持的推理档位。
- **保存为 DSH 会话**：保存到已注册工作区或“未分组”；截图会作为图片附件一并保存。
- **原生小窗**：工具条和设置窗都是 WinForms 原生窗口；回答内容使用进程内的 WebView2 控件渲染，不打开外部浏览器。系统没有 WebView2 Runtime 时自动回退到原生 RichTextBox（公式和表格会退化为文本）。
- **主题适配**：适配 Windows 深色/浅色主题；工具条使用圆角胶囊和机器人头线稿图标，按钮带悬停反馈。

![问AI 窗口：表格、LaTeX 公式、思考速度滑块和底部追问输入框](docs/answer.png)

![设置窗：模型、推理等级和翻译语言](docs/settings.png)

## 安装

### 从 npm / 社区市场

可以直接通过 DSH CLI 安装：

```powershell
dsh plugin --profile web add dsh-asklens@latest
```

也可以打开 DSH Desktop 的 **插件 → 添加插件 → 安装第三方插件**。DSH Desktop 的 `desktop` profile 由 Electron 管理，不要直接对 `desktop` 执行 CLI 的 `add`。

DSH Desktop 的社区市场（Community Market）支持从用户添加的索引源安装。需要在 **插件 → 发现** 中添加 1024Store、dshfind 等索引源，然后搜索“AskLens”或 `dsh-asklens`。如果当前版本看不到“发现”页，可以到「实验性插件」里启用「自定义插件市场」。

### 从源码安装

当前的源码安装方式：

1. 打开 DSH Desktop，进入 **插件 → 添加插件 → 安装第三方插件**；
2. 输入本目录的绝对路径，例如 `D:\plugins\dsh-asklens`；
3. 安装后启用 **dsh-asklens**（或在插件页确认启用）；
4. 重启 DSH。

非桌面 profile 可以用 CLI：

```powershell
dsh plugin --profile web add link:D:/plugins/dsh-asklens
```

首次启动时，原生助手会根据 `native/` 下的 C# 源码编译到：

```text
%DSH_HOME%\dsh-asklens\AskLensHelper.exe
```

也可以提前生成：

```powershell
npm run build:native
```

如果系统缺少 .NET Framework 4.x 的 `csc.exe`，请先安装 .NET Framework 4.x Developer Pack。构建不需要 Visual Studio，也不依赖额外 NuGet 包。

## 使用

1. 在任意应用中选中一段文字，工具条会在选区旁弹出；
2. 点击 **问AI** 或 **翻译**；
3. 需要截图时，用 `Win+Shift+S` 或截图工具截取，确保截图进入剪贴板；工具条会在鼠标旁弹出；
4. 问AI 窗口打开后，底部输入框可以继续追问；
5. 需要保存时，点击窗口右上角的 **保存**，选择工作区或“未分组”。

### 截图

- **问AI**：把截图发给支持图片输入的模型，识别图中内容并解释；
- **翻译**：先提取图中文字，再按当前目标语言翻译；
- 追问会继续携带原截图；
- 保存截图会话时，截图会作为图片附件写入第一轮用户消息。

截图功能依赖截图工具把图片复制到剪贴板（Windows 默认截图工具和常见聊天软件截图默认如此）。只保存为文件、没有进入剪贴板的截图不会触发工具条；复制其他图片到剪贴板也会触发。

### 行为说明

- 一次只保留一个当前回答窗口；开始新的划词或截图会关闭旧窗口，需要保留的对话请先保存。
- 关闭窗口不会自动保存，未保存的临时对话会随窗口关闭被丢弃。
- 翻译窗口没有追问输入框，只有“问AI”支持继续提问。
- 浮窗目前以 `截图（宽 × 高）` 标记截图输入，不内嵌截图缩略图；原图会保存在保存后的 DSH 会话里。

## 模型与推理等级

插件默认跟随 DSH 的默认模型和默认推理等级。以作者当前配置为例：

| 项目 | 当前 DSH 默认 |
| --- | --- |
| 模型 | `deepseek-account / deepseek-flash` |
| 推理等级 | `high` |

在工具条齿轮设置或 **DSH 设置 → AskLens** 中可以选择：

- **模型**：跟随 DSH 默认，或从 DSH 当前已配置的模型列表中选择一个；
- **推理等级**：
  - 跟随 DSH 默认；
  - 自动（最快）：选择当前模型支持的最快档位；
  - 具体档位：由模型自己声明，例如 `deepseek-flash` 提供 `off / low / high / max`，界面上显示为“关闭 / 低 / 高 / 最高”。

两个入口的模型设置会同步；界面里的模型列表来自 DSH 的 provider 配置。

### 思考速度滑块

回答窗口底部、“继续提问”输入框上方有一条“思考速度”滑块：

- 滑块上的每一个刻度都对应当前模型真实声明的推理档位，不会伪造模型不支持的连续数值。档位按从快到深排列，例如 `deepseek-flash` 是 `off → low → high → max`。
- 拖动滑块只会覆盖**当前这个回答窗口**，不会改变 DSH 的默认等级或齿轮里的全局设置；下一次请求开始生效，正在生成的回答不会被中断。
- 滑块右侧的“默认”按钮清除本次覆盖，重新跟随齿轮 / DSH 设置里的模型与推理策略。
- 如果当前请求因截图切换到另一个支持图片的模型，滑块会换成那个模型实际支持的档位，并显示实际使用的档位。
- 齿轮设置和 DSH 设置页仍保留“跟随 DSH 默认”“自动（最快）”和具体档位，用来管理新窗口的默认策略。

补充行为：

- 问AI 的文本请求默认跟随 DSH 默认，不再固定压到最快档；
- 同一个问AI窗口内，追问沿用该会话开始时的模型，新开的窗口才应用新的模型设置；
- 当前模型不支持图片时，截图会自动改用支持图片输入的模型；
- 如果某个模型没有声明推理档位，它仍然可以正常问答；滑块会隐藏，设置里只显示可用的默认/自动选项；
- “推理速度”在模型侧由推理强度决定，因此可调范围以模型声明的档位为准，而不是任意连续速度。

## 保存会话

- 保存内容是 1–32 轮完整问答（问题 + 回答），不包含思考过程、草稿或失败的回答；
- 保存对话框列出全部 DSH 工作区，以及“未分组（不归入工作区）”；
- 工作区保存会调用对应工作区的 `attachSession`；
- 未分组保存会创建真实 DSH 会话，但不挂入任何工作区；
- 保存成功后会通知 DSH 会话列表刷新，新会话不需要重启就能出现；
- 同一个窗口重复点击保存不会重复写入；
- 截图会话会把截图作为第一轮用户消息的图片附件写入会话；
- 关闭窗口不会自动保存。

![保存到工作区或未分组](docs/save-dialog.png)

## 设计与数据

### 架构

```text
DSH 宿主进程
  lib/index.js（Cordis Host 插件）
    ├─ 管理原生助手子进程：stdin/stdout JSONL 协议
    ├─ 通过 ctx.llm 读取模型目录、推理档位并调用文本/图片模型
    ├─ 通过 attachments 保存截图，并通过 sessionPersistence 保存会话
    ├─ 通过 workspaceRegistry 关联工作区
    ├─ 通过 api-session/added 通知会话列表刷新
    └─ 为 DSH 设置页提供 HTTP API

原生助手 AskLensHelper.exe
    ├─ 全局鼠标/键盘钩子与选区读取（UI Automation，剪贴板兜底）
    ├─ 剪贴板截图监听
    ├─ WinForms 工具条、设置窗、回答窗口、保存对话框
    ├─ 回答窗：内嵌 WebView2 + markdown-it + KaTeX 离线渲染；无 WebView2 时回退 RichTextBox（RTF）
    ├─ 思考速度滑块、宽表格自动扩窗、窗口最大化
    └─ 通过 JSONL 与 Host 通信

DSH Web 客户端
    └─ 设置 → AskLens（模型、推理等级、翻译语言、监听状态）
```

### 数据与隐私

- 设置文件：`%DSH_HOME%\dsh-asklens\settings.json`，保存翻译目标语言、模型和推理等级；
- 原生助手：`%DSH_HOME%\dsh-asklens\AskLensHelper.exe`；
- 回答渲染资源：`%DSH_HOME%\dsh-asklens\renderer`（本地 HTML/CSS/JS 与 KaTeX 字体，路径由随包的 `native/renderer` 复制）；Markdown 和公式不会发到 CDN 或第三方服务；
- WebView2 用户数据：`%LOCALAPPDATA%\AskLens\WebView2`（只用于内嵌渲染控件，不读取浏览器资料）；
- 截图临时目录：`%DSH_HOME%\dsh-asklens\screenshots`，宿主启动时清理 7 天前的 PNG；
- 未分组会话目录：`%DSH_HOME%\dsh-asklens\ungrouped-sessions`；
- 插件不保存模型 API Key，也没有自己的问答历史数据库；
- 插件不包含遥测或额外分析服务；
- WebView2 页面启用 CSP，禁用远程脚本；原始 HTML 会被转义，只有 http/https/mailto 链接会交给系统浏览器打开；
- 模型请求使用 DSH 的模型服务，因此会受你配置的 provider 和 DSH 的隐私策略约束；
- 只有点击“保存”时才会创建 DSH 会话；临时问答只保留在当前浮窗。

## 开发与测试

### 目录结构

```text
lib/              宿主插件、客户端设置页、提示词、会话保存、原生构建
native/           C# WinForms 原生助手
test/             宿主、客户端、DSH 运行时、原生界面测试
docs/             截图和发布指南
locale/           DSH 插件市场显示元数据（中/英文）
icon.svg          插件图标
cordis.patch.yml  DSH bundle patch
```

### 运行测试

```powershell
# 在仓库根目录
npm test                  # Node + 原生测试
npm run build:native      # 编译原生助手到 %DSH_HOME%\dsh-asklens\AskLensHelper.exe
```

真实的 DSH 运行时测试需要指定本地 DSH 包目录：

```powershell
$env:DSH_TEST_PACKAGE_ROOT = "$HOME\.dsh\profiles\node_modules\@deepseek-ai\dsh"
node --test test\dsh-runtime.test.mjs
```

当前开发环境的完整测试结果：**31 项测试，30 项通过，1 项条件跳过**（原生剪贴板隔离窗口站无法创建）。跳过项不影响插件功能。

测试覆盖：

- 宿主：设置保存、协议、流式问答、截图/图片附件、模型与推理路由、图片模型回退、会话保存；
- DSH 运行时：真实 Cordis 服务、真实附件服务、v4 会话创建；
- 客户端：设置页模型/推理/翻译交互；
- 原生：工具条机器人头、图片工具条、问AI/翻译窗口、设置窗、C# 配置解析；
- 渲染与 WebView2：表格、行内/独立公式、矩阵、化学式、代码块内公式、转义与链接安全、宽表格自动扩窗、每窗思考速度覆盖。

## 已知限制

- 仅支持 Windows 10/11 x64；
- 源应用必须能让 UI Automation 读到选区；无法读取时会尝试剪贴板兜底，但密码框、受保护应用或提权窗口可能失败；
- 截图只检测进入剪贴板的图片，没有内置截图快捷键；只保存为文件的截图不会触发；
- 截图识别依赖支持图片输入的模型；没有可用识图模型时会给出错误；
- 推理等级由模型声明；部分模型可能不提供细粒度档位；
- 回答窗口不支持嵌入截图缩略图；截图会保存在保存后的 DSH 会话里；
- 回答用 WebView2 内嵌渲染；无 WebView2 Runtime 时回退 RichTextBox，此时公式和表格会以可读的原始 Markdown 文本显示。WebView2 Runtime 通常随 Windows 10/11 的 Microsoft Edge 一起安装；
- 公式、表格由随包的 markdown-it 与 KaTeX 离线渲染；回答中的 Markdown 图片不会自动加载，只显示为可点击链接或替代文本，避免渲染页面发起外部图片请求；
- 思考速度滑块的档位数量取决于模型；`deepseek-flash` 提供 `off / low / high / max` 四个档位，不能设置为模型未声明的连续速度；
- 仅“问AI”窗口支持继续提问，翻译窗口没有输入框；
- 同一个回答窗口只保留一次划词或截图结果。

## 致谢与许可

- AskLens 基于 [sunclxxx/dsh-select](https://github.com/sunclxxx/dsh-select) 1.3.0（MIT）的底层选区读取能力；工具条、宿主协议、回答窗口、设置页和会话保存均重新实现。
- 当前维护者：[whstr4539](https://github.com/whstr4539)。
- 机器人头图标为 AskLens 的原创 SVG 线稿，灵感来自钢铁侠头盔的轮廓和眼缝；它是通用机器人图标，与 Marvel 或 DeepSeek 均无关联或背书。
- AskLens 是社区第三方插件，不是 DeepSeek 官方项目。
- 回答渲染使用 [markdown-it](https://github.com/markdown-it/markdown-it) 和 [KaTeX](https://katex.org/)（均为 MIT）；随包的许可证在 `native/renderer/vendor/`。
- 内嵌渲染使用 Microsoft [WebView2](https://learn.microsoft.com/microsoft-edge/webview2/) SDK 1.0.4402.50；SDK 的许可证在 `native/webview2/LICENSE.txt`。
- 许可证：[MIT](LICENSE)。原项目版权归 sunclxxx 所有；AskLens 重写部分版权归 whstr4539 所有。
